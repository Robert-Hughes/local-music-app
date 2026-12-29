use crate::model::{Playlist, PlaylistArt, Snapshot, Tags, Track};

pub const MAX_ITEMS: usize = 1_000_000;
pub const MAX_STRING: usize = 16 * 1024 * 1024;
pub const MAX_SNAPSHOT: usize = 128 * 1024 * 1024;

type Result<T> = std::result::Result<T, String>;

struct Decoder<'a> {
    b: &'a [u8],
}
impl<'a> Decoder<'a> {
    fn bytes(&mut self, n: usize) -> Result<&'a [u8]> {
        if n > self.b.len() {
            return Err("Truncated snapshot".into());
        }
        let (head, tail) = self.b.split_at(n);
        self.b = tail;
        Ok(head)
    }
    fn i32(&mut self) -> Result<i32> {
        Ok(i32::from_be_bytes(self.bytes(4)?.try_into().unwrap()))
    }
    fn i64(&mut self) -> Result<i64> {
        Ok(i64::from_be_bytes(self.bytes(8)?.try_into().unwrap()))
    }
    fn count(&mut self) -> Result<usize> {
        let n = self.i32()?;
        if n < 0 || n as usize > MAX_ITEMS {
            Err("Invalid snapshot count".into())
        } else {
            Ok(n as usize)
        }
    }
    fn string(&mut self) -> Result<String> {
        let n = self.i32()?;
        if n < 0 || n as usize > MAX_STRING {
            return Err("Invalid snapshot string length".into());
        }
        String::from_utf8(self.bytes(n as usize)?.to_vec())
            .map_err(|_| "Invalid UTF-8 snapshot text".into())
    }
    fn strings(&mut self) -> Result<Vec<String>> {
        let n = self.count()?;
        (0..n).map(|_| self.string()).collect()
    }
}
/// Existing Android big-endian v1/v2 cache is a stable compatibility format.
pub fn decode(bytes: &[u8], root: &str) -> Result<Snapshot> {
    if bytes.len() > MAX_SNAPSHOT {
        return Err("Oversized snapshot".into());
    }
    let mut d = Decoder { b: bytes };
    let version = d.i32()?;
    if !(1..=3).contains(&version) {
        return Err("Invalid snapshot version".into());
    }
    if d.string()? != root {
        return Err("Different library root".into());
    }
    let n = d.count()?;
    let mut tracks = Vec::new();
    for _ in 0..n {
        let path = d.string()?;
        let uri = d.string()?;
        let duration_ms = d.i64()?;
        let mut tags = Tags::new();
        for _ in 0..d.count()? {
            let key = d.string()?;
            tags.insert(key, d.strings()?);
        }
        tracks.push(Track {
            path,
            uri,
            tags,
            duration_ms,
        });
    }
    let n = d.count()?;
    let mut lists = Vec::new();
    for _ in 0..n {
        let name = d.string()?;
        let count = d.count()?;
        let mut members = Vec::new();
        for _ in 0..count {
            let index = d.i32()?;
            if index < 0 || index as usize >= tracks.len() {
                return Err("Invalid playlist reference".into());
            }
            members.push(index as usize);
        }
        let missing = d.strings()?;
        let artwork = if version >= 2 {
            match d.bytes(1)?[0] {
                0 => None,
                1 => Some(PlaylistArt {
                    path: d.string()?,
                    uri: d.string()?,
                    modified: d.i64()?,
                    size: d.i64()?,
                }),
                _ => return Err("Invalid artwork marker".into()),
            }
        } else {
            None
        };
        let mono_artwork = if version >= 3 {
            match d.bytes(1)?[0] {
                0 => None,
                1 => Some(PlaylistArt {
                    path: d.string()?,
                    uri: d.string()?,
                    modified: d.i64()?,
                    size: d.i64()?,
                }),
                _ => return Err("Invalid mono artwork marker".into()),
            }
        } else {
            None
        };
        lists.push(Playlist {
            name,
            members,
            missing,
            artwork,
            mono_artwork,
        });
    }
    let errors = d.strings()?;
    if !d.b.is_empty() {
        return Err("Unexpected snapshot data".into());
    }
    Ok(Snapshot {
        tracks,
        lists,
        errors,
    })
}
struct Encoder {
    b: Vec<u8>,
}
impl Encoder {
    fn bytes(&mut self, b: &[u8]) -> Result<()> {
        if self.b.len().saturating_add(b.len()) > MAX_SNAPSHOT {
            return Err("Oversized snapshot".into());
        }
        self.b.extend_from_slice(b);
        Ok(())
    }
    fn i32(&mut self, n: i32) -> Result<()> {
        self.bytes(&n.to_be_bytes())
    }
    fn i64(&mut self, n: i64) -> Result<()> {
        self.bytes(&n.to_be_bytes())
    }
    fn count(&mut self, n: usize) -> Result<()> {
        if n > MAX_ITEMS {
            Err("Oversized snapshot count".into())
        } else {
            self.i32(n as i32)
        }
    }
    fn string(&mut self, s: &str) -> Result<()> {
        if s.len() > MAX_STRING {
            return Err("Oversized snapshot string".into());
        }
        self.i32(s.len() as i32)?;
        self.bytes(s.as_bytes())
    }
    fn strings(&mut self, v: &[String]) -> Result<()> {
        self.count(v.len())?;
        for s in v {
            self.string(s)?;
        }
        Ok(())
    }
}
pub fn encode(root: &str, snapshot: &Snapshot) -> Result<Vec<u8>> {
    let mut e = Encoder { b: vec![] };
    let version = if snapshot
        .lists
        .iter()
        .any(|list| list.mono_artwork.is_some())
    {
        3
    } else {
        2
    };
    e.i32(version)?;
    e.string(root)?;
    e.count(snapshot.tracks.len())?;
    for track in &snapshot.tracks {
        e.string(&track.path)?;
        e.string(&track.uri)?;
        e.i64(track.duration_ms)?;
        e.count(track.tags.len())?;
        for (key, values) in &track.tags {
            e.string(key)?;
            e.strings(values)?;
        }
    }
    e.count(snapshot.lists.len())?;
    for list in &snapshot.lists {
        e.string(&list.name)?;
        e.count(list.members.len())?;
        for &index in &list.members {
            if index >= snapshot.tracks.len() {
                return Err("Invalid playlist reference".into());
            }
            e.i32(index as i32)?;
        }
        e.strings(&list.missing)?;
        if let Some(art) = &list.artwork {
            e.bytes(&[1])?;
            e.string(&art.path)?;
            e.string(&art.uri)?;
            e.i64(art.modified)?;
            e.i64(art.size)?;
        } else {
            e.bytes(&[0])?;
        }
        if version >= 3 {
            if let Some(art) = &list.mono_artwork {
                e.bytes(&[1])?;
                e.string(&art.path)?;
                e.string(&art.uri)?;
                e.i64(art.modified)?;
                e.i64(art.size)?;
            } else {
                e.bytes(&[0])?;
            }
        }
    }
    e.strings(&snapshot.errors)?;
    Ok(e.b)
}

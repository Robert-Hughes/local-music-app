use crate::model::Tags;
use std::io::{self, Read};

const MAX_BLOCK: usize = 8 * 1024 * 1024;
const MAX_COMMENTS: usize = 100_000;
const MAX_SCAN: usize = 256 * 1024 * 1024;

fn invalid(msg: &str) -> io::Error {
    io::Error::new(io::ErrorKind::InvalidData, msg)
}

/// Adapter can implement efficient skipping for file/Android streams.
pub trait MetadataInput: Read {
    fn skip_exact(&mut self, mut len: usize) -> io::Result<()> {
        let mut buf = [0u8; 8192];
        while len > 0 {
            let n = len.min(buf.len());
            self.read_exact(&mut buf[..n])?;
            len -= n;
        }
        Ok(())
    }
}
pub struct Reader<R>(pub R);
impl<R: Read> Read for Reader<R> {
    fn read(&mut self, buf: &mut [u8]) -> io::Result<usize> {
        self.0.read(buf)
    }
}
impl<R: Read> MetadataInput for Reader<R> {}

pub fn read_flac<R: MetadataInput>(r: &mut R) -> io::Result<(Tags, i64)> {
    let mut sig = [0; 4];
    r.read_exact(&mut sig)?;
    if &sig != b"fLaC" {
        return Err(invalid("Not native FLAC"));
    }
    let mut tags = Tags::new();
    let mut duration = 0;
    let mut total = 4usize;
    loop {
        let mut hdr = [0u8; 4];
        r.read_exact(&mut hdr)?;
        let last = hdr[0] & 128 != 0;
        let ty = hdr[0] & 127;
        let len = (usize::from(hdr[1]) << 16) | (usize::from(hdr[2]) << 8) | usize::from(hdr[3]);
        total = total
            .checked_add(4 + len)
            .ok_or_else(|| invalid("Metadata size overflow"))?;
        if total > MAX_SCAN {
            return Err(invalid("Oversized metadata chain"));
        }
        if ty == 0 || ty == 4 {
            if len > MAX_BLOCK {
                return Err(invalid("Oversized metadata"));
            }
            let mut b = vec![0u8; len];
            r.read_exact(&mut b)?;
            if ty == 0 && b.len() >= 18 {
                let bits = u64::from_be_bytes(b[10..18].try_into().unwrap());
                let rate = bits >> 44;
                let samples = bits & 0xF_FFFF_FFFF;
                if rate > 0 {
                    duration = (samples * 1000 / rate) as i64;
                }
            } else if ty == 4 {
                parse_comments(&b, &mut tags)?;
            }
        } else {
            r.skip_exact(len)?;
        }
        if last {
            break;
        }
    }
    Ok((tags, duration))
}

pub(crate) fn parse_comments(mut b: &[u8], tags: &mut Tags) -> io::Result<()> {
    fn take_u32(b: &mut &[u8]) -> io::Result<usize> {
        if b.len() < 4 {
            return Err(invalid("Truncated comment length"));
        }
        let n = u32::from_le_bytes(b[..4].try_into().unwrap()) as usize;
        *b = &b[4..];
        Ok(n)
    }
    fn take_text(b: &mut &[u8]) -> io::Result<String> {
        let n = take_u32(b)?;
        if n > b.len() {
            return Err(invalid("Invalid comment length"));
        }
        let s = String::from_utf8_lossy(&b[..n]).into_owned();
        *b = &b[n..];
        Ok(s)
    }
    let _vendor = take_text(&mut b)?;
    let count = take_u32(&mut b)?;
    if count > MAX_COMMENTS {
        return Err(invalid("Too many comments"));
    }
    for _ in 0..count {
        let comment = take_text(&mut b)?;
        if let Some((key, value)) = comment.split_once('=') {
            if !key.is_empty() {
                tags.entry(key.to_uppercase())
                    .or_default()
                    .push(value.to_owned());
            }
        }
    }
    Ok(())
}

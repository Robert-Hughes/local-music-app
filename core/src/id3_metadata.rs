//! Read ID3 user-defined text from a bounded MP3 tag prefix, never MPEG audio.
use crate::{flac::MetadataInput, model::Tags};
use std::io::{self, Cursor};

const MAX_ID3_BYTES: usize = 16 * 1024 * 1024;

fn invalid(msg: &str) -> io::Error {
    io::Error::new(io::ErrorKind::InvalidData, msg)
}

pub fn read_id3<R: MetadataInput>(r: &mut R) -> io::Result<Tags> {
    let mut header = [0u8; 10];
    r.read_exact(&mut header)?;
    if &header[..3] != b"ID3" {
        return Ok(Tags::new());
    }
    if header[6..10].iter().any(|b| b & 0x80 != 0) {
        return Err(invalid("Invalid ID3 tag size"));
    }
    let size = header[6..10]
        .iter()
        .fold(0usize, |n, &b| (n << 7) | usize::from(b));
    if size > MAX_ID3_BYTES {
        return Err(invalid("Oversized ID3 tag"));
    }
    let mut prefix = vec![0; 10 + size];
    prefix[..10].copy_from_slice(&header);
    r.read_exact(&mut prefix[10..])?;
    let tag = id3::Tag::read_from2(Cursor::new(prefix)).map_err(|e| invalid(&e.to_string()))?;
    let mut tags = Tags::new();
    for frame in tag.extended_texts() {
        let key = frame.description.to_uppercase();
        if !key.is_empty() {
            // Do not split on slash: JSON URLs and v2.3 values may contain it.
            tags.entry(key).or_default().extend(
                frame
                    .value
                    .split('\0')
                    .filter(|s| !s.is_empty())
                    .map(str::to_owned),
            );
        }
    }
    Ok(tags)
}

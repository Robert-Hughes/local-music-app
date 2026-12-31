//! Native Ogg Opus metadata; only the first logical Opus stream is supported.
use crate::{
    flac::{MetadataInput, parse_comments},
    model::Tags,
};
use std::io;

const MAX_PACKET: usize = 8 * 1024 * 1024;
fn invalid(msg: &str) -> io::Error {
    io::Error::new(io::ErrorKind::InvalidData, msg)
}

/// Read OpusHead and OpusTags packets, then skip compressed audio pages to
/// compute duration from the final granule (always in 48 kHz samples).
/// No decoding or media payload is retained.
pub fn read_opus<R: MetadataInput>(r: &mut R) -> io::Result<(Tags, i64)> {
    let mut stream = None;
    let mut next_sequence = 0u32;
    let mut packet = Vec::new();
    let mut header_count = 0;
    let mut preskip = 0u64;
    let mut tags = Tags::new();
    loop {
        let mut page = [0u8; 27];
        r.read_exact(&mut page)?;
        if &page[..4] != b"OggS" || page[4] != 0 || page[5] & !7 != 0 {
            return Err(invalid("Invalid Ogg page"));
        }
        let flags = page[5];
        let serial = u32::from_le_bytes(page[14..18].try_into().unwrap());
        let sequence = u32::from_le_bytes(page[18..22].try_into().unwrap());
        let granule = u64::from_le_bytes(page[6..14].try_into().unwrap());
        if let Some(expected) = stream {
            if serial != expected || sequence != next_sequence || flags & 2 != 0 {
                return Err(invalid("Unexpected Ogg logical stream or sequence"));
            }
        } else {
            if flags & 2 == 0 || flags & 1 != 0 || sequence != 0 {
                return Err(invalid("Missing Ogg beginning-of-stream page"));
            }
            stream = Some(serial);
        }
        next_sequence = sequence.wrapping_add(1);
        let mut lacing = vec![0u8; page[26] as usize];
        r.read_exact(&mut lacing)?;
        if header_count < 2 && ((flags & 1 != 0) != !packet.is_empty() || lacing.is_empty()) {
            return Err(invalid("Invalid continued Opus header"));
        }
        let mut i = 0;
        while i < lacing.len() && header_count < 2 {
            let len = lacing[i] as usize;
            let offset = packet.len();
            let end = offset
                .checked_add(len)
                .ok_or_else(|| invalid("Opus header overflow"))?;
            if end > MAX_PACKET {
                return Err(invalid("Oversized Opus header"));
            }
            packet.resize(end, 0);
            r.read_exact(&mut packet[offset..])?;
            i += 1;
            if len < 255 {
                if header_count == 0 {
                    if packet.len() < 19
                        || &packet[..8] != b"OpusHead"
                        || packet[8] > 15
                        || packet[9] == 0
                    {
                        return Err(invalid("Missing or invalid OpusHead"));
                    }
                    preskip = u16::from_le_bytes(packet[10..12].try_into().unwrap()) as u64;
                } else {
                    if !packet.starts_with(b"OpusTags") {
                        return Err(invalid("Missing OpusTags"));
                    }
                    parse_comments(&packet[8..], &mut tags)?;
                    // Embedded art stays in the file; do not cache its base64
                    // in every library snapshot. Platform artwork loaders handle it.
                    tags.remove("METADATA_BLOCK_PICTURE");
                    tags.remove("COVERART");
                }
                packet.clear();
                header_count += 1;
            }
        }
        r.skip_exact(lacing[i..].iter().map(|&n| n as usize).sum())?;
        if flags & 4 != 0 {
            if header_count != 2 || granule == u64::MAX || granule < preskip {
                return Err(invalid("Invalid Opus end-of-stream granule"));
            }
            return Ok((tags, ((granule - preskip) / 48) as i64));
        }
    }
}

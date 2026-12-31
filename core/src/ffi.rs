use crate::{ABI_VERSION, MAX_REQUEST, call, flac, id3_metadata, opus};
use serde_json::json;
use std::{
    ffi::c_void,
    io::{self, Read},
    panic::{AssertUnwindSafe, catch_unwind},
    ptr, slice,
};

/// The caller owns the returned buffer and must free it once through the matching API.
/// The data is UTF-8 JSON, not necessarily NUL terminated.
#[repr(C)]
pub struct LmBuffer {
    pub data: *mut u8,
    pub len: usize,
}

#[unsafe(no_mangle)]
pub extern "C" fn lm_core_abi_version() -> u32 {
    ABI_VERSION
}

fn buffer(data: Vec<u8>) -> LmBuffer {
    let mut b = data.into_boxed_slice();
    let len = b.len();
    let data = b.as_mut_ptr();
    std::mem::forget(b);
    LmBuffer { data, len }
}
fn error(message: String) -> Vec<u8> {
    serde_json::to_vec(&json!({"error":message}))
        .unwrap_or_else(|_| br#"{"error":"native error"}"#.to_vec())
}

unsafe fn execute(out: *mut LmBuffer, action: impl FnOnce() -> Result<Vec<u8>, String>) -> i32 {
    if out.is_null() {
        return 2;
    }
    // SAFETY caller provides writable output storage for one LmBuffer.
    unsafe {
        ptr::write(
            out,
            LmBuffer {
                data: ptr::null_mut(),
                len: 0,
            },
        );
    }
    let result = catch_unwind(AssertUnwindSafe(action));
    let (code, data) = match result {
        Ok(Ok(data)) => (0, data),
        Ok(Err(e)) => (1, error(e)),
        Err(_) => (2, error("native core panicked".into())),
    };
    // SAFETY same output pointer checked above.
    unsafe {
        ptr::write(out, buffer(data));
    }
    code
}
unsafe fn bytes<'a>(p: *const u8, len: usize) -> Result<&'a [u8], String> {
    if len == 0 {
        return Ok(&[]);
    }
    if p.is_null() || len > MAX_REQUEST {
        return Err("Invalid input buffer".into());
    }
    // SAFETY public ABI requires caller-owned readable buffer of exactly len bytes.
    Ok(unsafe { slice::from_raw_parts(p, len) })
}

/// # Safety
/// Input buffers must remain readable until return; out must point to writable LmBuffer.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lm_core_call_v1(
    op: *const u8,
    op_len: usize,
    input: *const u8,
    input_len: usize,
    out: *mut LmBuffer,
) -> i32 {
    unsafe {
        execute(out, || {
            let op = std::str::from_utf8(bytes(op, op_len)?)
                .map_err(|_| "Invalid operation UTF-8".to_owned())?;
            call(op, bytes(input, input_len)?)
        })
    }
}

type ReadCallback = unsafe extern "C" fn(*mut c_void, *mut u8, usize) -> isize;
struct CallbackReader {
    read: ReadCallback,
    context: *mut c_void,
}
impl Read for CallbackReader {
    fn read(&mut self, buf: &mut [u8]) -> io::Result<usize> {
        let n = unsafe { (self.read)(self.context, buf.as_mut_ptr(), buf.len()) };
        if n < 0 || n as usize > buf.len() {
            Err(io::Error::other("Adapter read failed"))
        } else {
            Ok(n as usize)
        }
    }
}
impl flac::MetadataInput for CallbackReader {}

/// # Safety
/// Reader must write at most the requested bytes and return the number read, zero at
/// end of stream or -1 on error. The callback/context must be valid until return.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lm_core_read_flac_v1(
    reader: Option<ReadCallback>,
    context: *mut c_void,
    out: *mut LmBuffer,
) -> i32 {
    unsafe {
        execute(out, || {
            let read = reader.ok_or_else(|| "Missing reader".to_owned())?;
            let (tags, duration) = flac::read_flac(&mut CallbackReader { read, context })
                .map_err(|e| e.to_string())?;
            serde_json::to_vec(&json!({"tags":tags,"durationMs":duration}))
                .map_err(|e| e.to_string())
        })
    }
}

/// # Safety
/// Reader/context follow the same contract as lm_core_read_flac_v1.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lm_core_read_opus_v1(
    reader: Option<ReadCallback>,
    context: *mut c_void,
    out: *mut LmBuffer,
) -> i32 {
    unsafe {
        execute(out, || {
            let read = reader.ok_or_else(|| "Missing reader".to_owned())?;
            let (tags, duration) = opus::read_opus(&mut CallbackReader { read, context })
                .map_err(|e| e.to_string())?;
            serde_json::to_vec(&json!({"tags":tags,"durationMs":duration}))
                .map_err(|e| e.to_string())
        })
    }
}

/// # Safety
/// Reader/context follow the same contract as lm_core_read_flac_v1.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lm_core_read_id3_v1(
    reader: Option<ReadCallback>,
    context: *mut c_void,
    out: *mut LmBuffer,
) -> i32 {
    unsafe {
        execute(out, || {
            let read = reader.ok_or_else(|| "Missing reader".to_owned())?;
            let tags = id3_metadata::read_id3(&mut CallbackReader { read, context })
                .map_err(|e| e.to_string())?;
            serde_json::to_vec(&json!({"tags":tags,"durationMs":0})).map_err(|e| e.to_string())
        })
    }
}

/// # Safety
/// Buffer must have been returned by this library, with original ptr/len; free once.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lm_core_free_buffer_v1(buffer: LmBuffer) {
    if buffer.data.is_null() {
        return;
    }
    // SAFETY pointer and length are precisely the leaked boxed slice above.
    unsafe {
        drop(Box::from_raw(ptr::slice_from_raw_parts_mut(
            buffer.data,
            buffer.len,
        )));
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn ffi_buffer_contract_including_errors() {
        let mut out = LmBuffer {
            data: ptr::null_mut(),
            len: 0,
        };
        let op = b"abi_version";
        let input = b"{}";
        unsafe {
            assert_eq!(
                lm_core_call_v1(op.as_ptr(), op.len(), input.as_ptr(), input.len(), &mut out),
                0
            );
            assert_eq!(slice::from_raw_parts(out.data, out.len), b"1");
            lm_core_free_buffer_v1(out);
            let mut out = LmBuffer {
                data: ptr::null_mut(),
                len: 0,
            };
            assert_eq!(
                lm_core_call_v1(op.as_ptr(), op.len(), ptr::null(), 3, &mut out),
                1
            );
            let msg = serde_json::from_slice::<serde_json::Value>(slice::from_raw_parts(
                out.data, out.len,
            ))
            .unwrap();
            assert!(msg["error"].is_string());
            lm_core_free_buffer_v1(out);
        }
        assert_eq!(lm_core_abi_version(), 1);
    }
    #[test]
    fn ffi_streaming_reader() {
        struct State {
            data: Vec<u8>,
            index: usize,
        }
        unsafe extern "C" fn reader(
            context: *mut c_void,
            destination: *mut u8,
            capacity: usize,
        ) -> isize {
            let state = unsafe { &mut *(context as *mut State) };
            let count = capacity.min(state.data.len() - state.index).min(2);
            unsafe {
                ptr::copy_nonoverlapping(state.data[state.index..].as_ptr(), destination, count);
            }
            state.index += count;
            count as isize
        }
        let mut state = State {
            data: [b"fLaC".as_slice(), &[132, 0, 0, 8, 0, 0, 0, 0, 0, 0, 0, 0]].concat(),
            index: 0,
        };
        let mut out = LmBuffer {
            data: ptr::null_mut(),
            len: 0,
        };
        unsafe {
            assert_eq!(
                lm_core_read_flac_v1(
                    Some(reader),
                    &mut state as *mut State as *mut c_void,
                    &mut out
                ),
                0
            );
            assert_eq!(
                serde_json::from_slice::<serde_json::Value>(slice::from_raw_parts(
                    out.data, out.len
                ))
                .unwrap()["durationMs"],
                0
            );
            lm_core_free_buffer_v1(out);
        }
    }
}

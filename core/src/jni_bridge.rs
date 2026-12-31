use crate::{call, flac, id3_metadata, model::Snapshot, opus, snapshot};
use jni::{
    JNIEnv,
    objects::{JByteArray, JObject, JString, JValue},
    sys::{jbyteArray, jint, jstring},
};
use serde_json::json;
use std::{
    io::{self, Read},
    panic::{AssertUnwindSafe, catch_unwind},
    ptr,
};

fn run<T>(
    env: &mut JNIEnv<'_>,
    fallback: T,
    action: impl FnOnce(&mut JNIEnv<'_>) -> Result<T, String>,
) -> T {
    match catch_unwind(AssertUnwindSafe(|| action(env))) {
        Ok(Ok(value)) => value,
        result => {
            let message = match result {
                Ok(Err(e)) => e,
                _ => "Native core panicked".into(),
            };
            if !env.exception_check().unwrap_or(true) {
                let _ = env.throw_new("java/lang/IllegalArgumentException", message);
            }
            fallback
        }
    }
}
fn string(env: &mut JNIEnv<'_>, s: &JString<'_>) -> Result<String, String> {
    env.get_string(s)
        .map(|s| s.into())
        .map_err(|e| e.to_string())
}
fn output(env: &mut JNIEnv<'_>, value: Vec<u8>) -> Result<jstring, String> {
    let text = String::from_utf8(value).map_err(|e| e.to_string())?;
    env.new_string(text)
        .map(|s| s.into_raw())
        .map_err(|e| e.to_string())
}
#[unsafe(no_mangle)]
pub extern "system" fn Java_uk_robdh_localmusic_NativeCore_nativeAbiVersion(
    _: JNIEnv<'_>,
    _: JObject<'_>,
) -> jint {
    crate::ABI_VERSION as jint
}
#[unsafe(no_mangle)]
pub extern "system" fn Java_uk_robdh_localmusic_NativeCore_nativeCall(
    mut env: JNIEnv<'_>,
    _: JObject<'_>,
    op: JString<'_>,
    request: JString<'_>,
) -> jstring {
    run(&mut env, ptr::null_mut(), |env| {
        let op = string(env, &op)?;
        let request = string(env, &request)?;
        let result = call(&op, request.as_bytes())?;
        output(env, result)
    })
}
#[unsafe(no_mangle)]
pub extern "system" fn Java_uk_robdh_localmusic_NativeCore_nativeEncodeSnapshot(
    mut env: JNIEnv<'_>,
    _: JObject<'_>,
    root: JString<'_>,
    data: JString<'_>,
) -> jbyteArray {
    run(&mut env, ptr::null_mut(), |env| {
        let root = string(env, &root)?;
        let data = string(env, &data)?;
        if data.len() > crate::MAX_REQUEST {
            return Err("Oversized snapshot request".into());
        }
        let snap: Snapshot = serde_json::from_str(&data).map_err(|e| e.to_string())?;
        let bytes = snapshot::encode(&root, &snap)?;
        env.byte_array_from_slice(&bytes)
            .map(|b| b.into_raw())
            .map_err(|e| e.to_string())
    })
}
#[unsafe(no_mangle)]
pub extern "system" fn Java_uk_robdh_localmusic_NativeCore_nativeDecodeSnapshot(
    mut env: JNIEnv<'_>,
    _: JObject<'_>,
    root: JString<'_>,
    data: JByteArray<'_>,
) -> jstring {
    run(&mut env, ptr::null_mut(), |env| {
        let root = string(env, &root)?;
        let length = env.get_array_length(&data).map_err(|e| e.to_string())? as usize;
        if length > snapshot::MAX_SNAPSHOT {
            return Err("Oversized snapshot".into());
        }
        let bytes = env.convert_byte_array(&data).map_err(|e| e.to_string())?;
        let snap = snapshot::decode(&bytes, &root)?;
        output(env, serde_json::to_vec(&snap).map_err(|e| e.to_string())?)
    })
}

struct JavaReader<'env, 'local> {
    env: &'env mut JNIEnv<'local>,
    stream: JObject<'local>,
    buffer: JByteArray<'local>,
}
fn jerr(e: jni::errors::Error) -> io::Error {
    io::Error::other(e.to_string())
}
impl Read for JavaReader<'_, '_> {
    fn read(&mut self, out: &mut [u8]) -> io::Result<usize> {
        if out.is_empty() {
            return Ok(0);
        }
        let count = out.len().min(8192);
        let n = self
            .env
            .call_method(
                &self.stream,
                "read",
                "([BII)I",
                &[
                    JValue::Object(self.buffer.as_ref()),
                    JValue::Int(0),
                    JValue::Int(count as i32),
                ],
            )
            .and_then(|v| v.i())
            .map_err(jerr)?;
        if n < 0 {
            return Ok(0);
        }
        if n as usize > count {
            return Err(io::Error::other("Invalid InputStream read"));
        }
        if n == 0 {
            // InputStream implementations may return 0 in exceptional cases;
            // try a single byte so read_exact still makes progress.
            let byte = self
                .env
                .call_method(&self.stream, "read", "()I", &[])
                .and_then(|r| r.i())
                .map_err(jerr)?;
            if byte < 0 {
                return Ok(0);
            }
            out[0] = byte as u8;
            return Ok(1);
        }
        let mut buf = vec![0i8; n as usize];
        self.env
            .get_byte_array_region(&self.buffer, 0, &mut buf)
            .map_err(jerr)?;
        for (dst, src) in out.iter_mut().zip(buf) {
            *dst = src as u8;
        }
        Ok(n as usize)
    }
}
impl flac::MetadataInput for JavaReader<'_, '_> {
    fn skip_exact(&mut self, len: usize) -> io::Result<()> {
        // Verify the final byte even when FileInputStream.skip permits seeking beyond EOF.
        if len == 0 {
            return Ok(());
        }
        let mut remaining = len - 1;
        let mut byte = [0u8; 1];
        while remaining > 0 {
            let skipped = self
                .env
                .call_method(
                    &self.stream,
                    "skip",
                    "(J)J",
                    &[JValue::Long(remaining as i64)],
                )
                .and_then(|v| v.j())
                .map_err(jerr)?;
            if skipped < 0 || skipped as usize > remaining {
                return Err(io::Error::other("Invalid InputStream skip"));
            }
            if skipped == 0 {
                self.read_exact(&mut byte)?;
                remaining -= 1;
            } else {
                remaining -= skipped as usize;
            }
        }
        self.read_exact(&mut byte)
    }
}
#[unsafe(no_mangle)]
pub extern "system" fn Java_uk_robdh_localmusic_NativeCore_nativeReadFlac<'local>(
    mut env: JNIEnv<'local>,
    _: JObject<'local>,
    stream: JObject<'local>,
) -> jstring {
    // Keep Java local references tied to this native call and release them on return.
    let result = catch_unwind(AssertUnwindSafe(|| -> Result<Vec<u8>, String> {
        let buffer = env.new_byte_array(8192).map_err(|e| e.to_string())?;
        let mut reader = JavaReader {
            env: &mut env,
            stream,
            buffer,
        };
        let (tags, duration) = flac::read_flac(&mut reader).map_err(|e| e.to_string())?;
        serde_json::to_vec(&json!({"tags":tags,"durationMs":duration})).map_err(|e| e.to_string())
    }));
    run(&mut env, ptr::null_mut(), |env| match result {
        Ok(Ok(result)) => output(env, result),
        Ok(Err(e)) => Err(e),
        Err(_) => Err("Native FLAC reader panicked".into()),
    })
}

#[unsafe(no_mangle)]
pub extern "system" fn Java_uk_robdh_localmusic_NativeCore_nativeReadOpus<'local>(
    mut env: JNIEnv<'local>,
    _: JObject<'local>,
    stream: JObject<'local>,
) -> jstring {
    // Keep Java local references tied to this native call and release them on return.
    let result = catch_unwind(AssertUnwindSafe(|| -> Result<Vec<u8>, String> {
        let buffer = env.new_byte_array(8192).map_err(|e| e.to_string())?;
        let mut reader = JavaReader {
            env: &mut env,
            stream,
            buffer,
        };
        let (tags, duration) = opus::read_opus(&mut reader).map_err(|e| e.to_string())?;
        serde_json::to_vec(&json!({"tags":tags,"durationMs":duration})).map_err(|e| e.to_string())
    }));
    run(&mut env, ptr::null_mut(), |env| match result {
        Ok(Ok(result)) => output(env, result),
        Ok(Err(e)) => Err(e),
        Err(_) => Err("Native Opus reader panicked".into()),
    })
}

#[unsafe(no_mangle)]
pub extern "system" fn Java_uk_robdh_localmusic_NativeCore_nativeReadId3<'local>(
    mut env: JNIEnv<'local>,
    _: JObject<'local>,
    stream: JObject<'local>,
) -> jstring {
    let result = catch_unwind(AssertUnwindSafe(|| -> Result<Vec<u8>, String> {
        let buffer = env.new_byte_array(8192).map_err(|e| e.to_string())?;
        let mut reader = JavaReader {
            env: &mut env,
            stream,
            buffer,
        };
        let tags = id3_metadata::read_id3(&mut reader).map_err(|e| e.to_string())?;
        serde_json::to_vec(&json!({"tags":tags,"durationMs":0})).map_err(|e| e.to_string())
    }));
    run(&mut env, ptr::null_mut(), |env| match result {
        Ok(Ok(result)) => output(env, result),
        Ok(Err(e)) => Err(e),
        Err(_) => Err("Native ID3 reader panicked".into()),
    })
}

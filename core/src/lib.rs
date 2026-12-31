#![deny(unsafe_op_in_unsafe_fn)]
mod ffi;
pub mod flac;
pub mod id3_metadata;
mod jni_bridge;
pub mod library;
pub mod model;
pub mod opus;
pub mod playback;
pub mod search_index;
pub mod snapshot;

use base64::{Engine, engine::general_purpose::STANDARD};
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};

pub const ABI_VERSION: u32 = 1;
pub const MAX_REQUEST: usize = 256 * 1024 * 1024;
pub type CoreResult<T> = Result<T, String>;

fn field<T: for<'de> Deserialize<'de>>(v: &Value, key: &str) -> CoreResult<T> {
    T::deserialize(v.get(key).unwrap_or(&Value::Null)).map_err(|e| format!("{key}: {e}"))
}
fn val<T: Serialize>(v: T) -> CoreResult<Value> {
    serde_json::to_value(v).map_err(|e| e.to_string())
}
pub fn call(op: &str, payload: &[u8]) -> CoreResult<Vec<u8>> {
    if payload.len() > MAX_REQUEST {
        return Err("Oversized request".into());
    }
    let input: Value =
        serde_json::from_slice(payload).map_err(|e| format!("Malformed request: {e}"))?;
    let output = dispatch(op, &input)?;
    serde_json::to_vec(&output).map_err(|e| e.to_string())
}

/// JSON operations are shared by JNI, C ABI and host tests. Binary stream endpoints
/// below avoid having to materialize an audio file or encode a cache as base64 on Android.
pub fn dispatch(op: &str, v: &Value) -> CoreResult<Value> {
    match op {
        "abi_version" => val(ABI_VERSION),
        "hash_id" => val(library::hash_id(&field::<String>(v, "text")?)),
        "stable_track_id" => val(library::stable_track_id(&field::<String>(v, "path")?)),
        "normalize_path" => val(library::normalized(&field::<String>(v, "path")?)),
        "playlist" => val(library::playlist(
            &field::<String>(v, "name")?,
            &field::<String>(v, "location")?,
            &field::<String>(v, "content")?,
            &field::<Vec<model::Track>>(v, "tracks")?,
        )),
        "playlist_paths" => {
            let tracks = field::<Vec<String>>(v, "paths")?
                .into_iter()
                .map(|path| model::Track {
                    path,
                    uri: String::new(),
                    tags: Default::default(),
                    duration_ms: 0,
                })
                .collect::<Vec<_>>();
            val(library::playlist(
                &field::<String>(v, "name")?,
                &field::<String>(v, "location")?,
                &field::<String>(v, "content")?,
                &tracks,
            ))
        }
        "playlist_names" => val(library::playlist_names(&field::<Vec<String>>(v, "names")?)),
        "order_lists" => val(library::ordered_list_indices(&field::<Vec<String>>(
            v, "names",
        )?)),
        "generated" => {
            let existing = field::<Option<Vec<String>>>(v, "existingNames")?.unwrap_or_default();
            val(
                library::generated(&field::<Vec<model::Track>>(v, "tracks")?)
                    .into_iter()
                    .filter(|list| {
                        !existing
                            .iter()
                            .any(|name| name.eq_ignore_ascii_case(&list.name))
                    })
                    .collect::<Vec<_>>(),
            )
        }
        "order_tracks" => val(library::order_tracks(&field::<Vec<model::Track>>(
            v, "tracks",
        )?)),
        "voice_select" => val(library::voice_select(
            &field::<Vec<model::Track>>(v, "tracks")?,
            &field::<Vec<model::Playlist>>(v, "lists")?,
            &field::<String>(v, "query")?,
        )),
        "image_indices" => val(field::<Vec<String>>(v, "paths")?
            .iter()
            .enumerate()
            .filter(|(_, path)| library::is_image(path))
            .map(|(i, _)| i)
            .collect::<Vec<_>>()),
        "is_image" => val(library::is_image(&field::<String>(v, "path")?)),
        "playlist_art" => val(library::playlist_art(
            &field::<String>(v, "path")?,
            &field::<Vec<model::PlaylistArt>>(v, "candidates")?,
        )),
        "playlist_mono_art" => val(library::playlist_mono_art(
            &field::<String>(v, "path")?,
            &field::<Vec<model::PlaylistArt>>(v, "candidates")?,
        )),
        "artwork_revision" => val(library::artwork_revision(&field::<model::PlaylistArt>(
            v, "art",
        )?)),
        "artwork_directories" => val(library::artwork_directories(
            &field::<String>(v, "root")?,
            &field::<String>(v, "track")?,
        )),
        "relative_artwork_directories" => {
            val(library::relative_artwork_directories(&field::<String>(
                v, "track",
            )?))
        }
        "direct_child" => val(library::direct_child(
            &field::<String>(v, "directory")?,
            &field::<String>(v, "child")?,
        )),
        "artwork_rank" => val(library::artwork_rank(&field::<String>(v, "name")?)),
        "car_matches" => val(library::car_matches(
            &field::<model::Track>(v, "track")?,
            &field::<String>(v, "query")?,
        )),
        "car_search" => val(library::car_search(
            &field::<Vec<model::Track>>(v, "tracks")?,
            &field::<String>(v, "query")?,
        )),
        "matching_lists" => val(library::matching_lists(
            &field::<Vec<String>>(v, "names")?,
            &field::<String>(v, "query")?,
        )),
        "phone_filter" => val(library::phone_filter(
            &field::<Vec<model::Track>>(v, "tracks")?,
            &field::<String>(v, "query")?,
            field(v, "rating")?,
            field(v, "christmas")?,
        )),
        "search_index_create" => val(search_index::create(&field::<Vec<model::Track>>(
            v, "tracks",
        )?)?),
        "search_index_query" => val(search_index::search(
            field(v, "handle")?,
            &field::<String>(v, "mode")?,
            &field::<String>(v, "query")?,
            field::<Option<bool>>(v, "rating")?.unwrap_or(false),
            field::<Option<bool>>(v, "christmas")?.unwrap_or(false),
        )?),
        "search_index_release" => val(search_index::release(field(v, "handle")?)?),
        "fast_scroll_index" => val(library::fast_scroll_index(
            field(v, "size")?,
            field(v, "fraction")?,
        )),
        "scroll_position" => val(library::scroll_position(
            field(v, "index")?,
            field(v, "size")?,
        )),
        "valid_order" => val(playback::valid_order(
            field::<Option<Vec<i32>>>(v, "order")?.as_deref(),
            field(v, "count")?,
        )),
        "shuffle_order" => val(playback::shuffle_order(
            field(v, "count")?,
            field(v, "seed")?,
            field(v, "startIndex")?,
        )),
        "traverse" => val(playback::traverse(
            &field::<Vec<i32>>(v, "order")?,
            field(v, "current")?,
            field(v, "direction")?,
            field(v, "repeatMode")?,
            field(v, "manual")?,
        )),
        "previous_action" => val(playback::previous_action(
            field(v, "current")?,
            field(v, "previous")?,
            field(v, "positionMs")?,
            field(v, "maxRewindMs")?,
            field(v, "forcePrevious")?,
        )),
        "previous_navigation" => val(playback::previous_navigation(
            &field::<Vec<i32>>(v, "order")?,
            field(v, "current")?,
            field(v, "repeatMode")?,
            field(v, "positionMs")?,
            field(v, "maxRewindMs")?,
            field(v, "forcePrevious")?,
        )),
        "queue_initial" => val(playback::queue_initial(
            &field::<Vec<i32>>(v, "order")?,
            field(v, "current")?,
            field(v, "size")?,
        )),
        "queue_page" => val(playback::queue_page(
            &field::<Vec<i32>>(v, "order")?,
            field(v, "start")?,
            field(v, "size")?,
        )),
        "direct_count" => val(playback::direct_count(field(v, "size")?)),
        "sections" => val(playback::sections(field(v, "size")?)),
        "cal_browse" => val(playback::cal_browse(
            field(v, "size")?,
            field(v, "limit")?,
            field(v, "pageSize")?,
        )),
        "infer_title" => val(playback::infer_title(
            &field::<Vec<String>>(v, "library")?,
            &field::<Vec<playback::NamedQueue>>(v, "lists")?,
            &field::<Vec<String>>(v, "ids")?,
        )),
        "checkpoint_normalize" => val(playback::normalize_checkpoint(field(v, "saved")?)),
        "checkpoint_resolve" => val(playback::resolve(
            &field(v, "saved")?,
            &field::<Vec<model::Track>>(v, "tracks")?,
            field::<Option<String>>(v, "root")?.as_deref(),
        )),
        "portable_queue" => val(playback::portable_queue(
            &field::<Vec<String>>(v, "ids")?,
            &field::<Vec<model::Track>>(v, "tracks")?,
        )),
        "restore_gate" => val(field::<Option<playback::RestoreGate>>(v, "state")?
            .unwrap_or_default()
            .apply(field(v, "event")?)),
        "skip_undo" => val(playback::skip_apply(field(v, "state")?, field(v, "event")?)),
        "snapshot_encode" => val(STANDARD.encode(snapshot::encode(
            &field::<String>(v, "root")?,
            &field(v, "snapshot")?,
        )?)),
        "snapshot_decode" => {
            let bytes = STANDARD
                .decode(field::<String>(v, "data")?)
                .map_err(|e| format!("Invalid base64: {e}"))?;
            val(snapshot::decode(&bytes, &field::<String>(v, "root")?)?)
        }
        "flac_decode" => {
            let bytes = STANDARD
                .decode(field::<String>(v, "data")?)
                .map_err(|e| format!("Invalid base64: {e}"))?;
            let mut reader = flac::Reader(bytes.as_slice());
            let (tags, duration) = flac::read_flac(&mut reader).map_err(|e| e.to_string())?;
            Ok(json!({"tags":tags,"durationMs":duration}))
        }
        _ => Err(format!("Unknown operation: {op}")),
    }
}

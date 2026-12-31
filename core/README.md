# Shared Local Music Rust core

`local_music_core` is a library for deterministic local music metadata, collection,
artwork, search, playback-restore and queue policies. It has no networking and no
filesystem discovery or playback implementation. Platform adapters own filesystem/SAF
permissions, platform metadata (and duration where needed), art decoding, media engine,
storage locations and UI. The Rust library never opens a user file by an arbitrary path.

## C ABI v1 (Windows C#/other hosts)

See [include/local_music_core.h](include/local_music_core.h). The exported symbols
are `lm_core_abi_version`, `lm_core_call_v1`, `lm_core_read_flac_v1`, `lm_core_read_opus_v1`,
`lm_core_read_id3_v1`, and `lm_core_free_buffer_v1`. No Rust-owned struct layout is exposed other than
the two-field C buffer. Check ABI version = **1** before calling. On 64-bit .NET,
marshal `size_t` as `nuint`, pointers as `IntPtr`; use Cdecl. Pass UTF-8 byte
buffers with explicit lengths, including for operation names; returned bytes are
UTF-8 JSON without a NUL terminator. Copy them before returning the exact pointer
and size to `lm_core_free_buffer_v1`; release on success and failure in a finally
block. Status 0 is success; 1 denotes invalid input/operation (output contains
`{"error":"..."}`); 2 denotes internal failure. The native boundary catches panics.
Calls are thread-safe. Most operations are stateless or use caller-owned gate/undo states; reusable search indexes use explicit in-process handles.
No callback/context is retained after a call.

For FLAC, a platform adapter can stream a seekable or nonseekable file into
`lm_core_read_flac_v1` via a Cdecl read callback
`nint Read(IntPtr context, IntPtr destination, nuint capacity)`.
Return the number of bytes written, 0 at EOF or -1 on error. Keep the delegate,
file and GCHandle/context rooted until return. Never allow a managed exception to
cross the native boundary. Return value is `{"tags":{"TITLE":["..."]},"durationMs":12345}`.
Only metadata is parsed, never audio. Unknown metadata blocks are skipped. The new Opus reader uses the same callback and JSON contract: Ogg OpusHead/OpusTags are read across laced pages, embedded picture comments omitted from snapshots, and the duration is computed from the end-of-stream granule minus pre-skip. Compressed audio pages are skipped. One logical Opus stream per recording is supported. MP3 uses the same callback contract for ID3 user-defined text (TXXX) via the pinned MIT-licensed id3 crate. Reads only the bounded leading ID3 tag (16 MiB maximum), not MPEG audio; artwork is excluded. Descriptions become uppercase tag keys and values retain null-separated text. Platform adapters retain native title, artist, album, genre and duration, merge missing custom keys and tolerate malformed optional tags. MP3 metadata cache version 1 ensures previously scanned files are reread.

### JSON contract

All field names are camelCase, indexes are zero-based, durations are signed
milliseconds. Tracks are `{"path":"Artist/Album/Track.flac","uri":"opaque adapter locator","tags":{"TITLE":["Track"],"ARTIST":["Artist"],"RATING":["3"]},"durationMs":12345}`.
`path` is root-relative with forward slash separators; `uri` is opaque (e.g. a
SAF URI or desktop absolute path) and only the adapter opens it. Tags use upper-case
keys and arrays preserve multiple values. Playlist records are
`{"name":"Main","members":[2,0,2],"missing":["missing.flac"],"artwork":null}`;
member references index the supplied track array. Sidecar records
`{"path":"Main.png","uri":"opaque image locator","modified":100,"size":123}`.
A snapshot is `{"tracks":[...],"lists":[...],"errors":[]}`.

| Operation | JSON request | Result |
|---|---|---|
| `abi_version` | `{}` | integer 1 |
| `hash_id` | `{"text":"..."}` | lower-case SHA-256 hex |
| `stable_track_id` | `{"path":"Artist/Track.flac"}` | portable SHA-256 key, or null if invalid |
| `normalize_path` | `{"path":"a/../b"}` | normalized path or null for root escape |
| `playlist` | `{"name":"Main","location":"Main.m3u","content":"...","tracks":[...]}` | playlist |
| `playlist_paths` | same, with `paths:["..."]` instead of tracks | playlist |
| `generated` | `{"tracks":[...]}` | Main, Christmas and All playlist records |
| `playlist_names` | `{"names":[...]}` | stable built-ins + custom names |
| `order_lists` | `{"names":[...]}` | original indexes in Main, All, Christmas, alphabetical order |
| `is_image` | `{"path":"Main.png"}` | boolean |
| `playlist_art` | `{"path":"Main.m3u","candidates":[...]}` | candidate index or null |
| `playlist_mono_art` | `{"path":"Main.m3u","candidates":[...]}` | same-directory Main.mono.png candidate index or null |
| `artwork_revision` | `{"art":{...}}` | revision string |
| `relative_artwork_directories` | `{"track":"a/b/CD1/song.flac"}` | nearest root-relative folder(s), then album parent for disc folders |
| `artwork_directories` | `{"root":"primary:Music","track":"primary:Music/a/song.flac"}` | validated Android document directory IDs |
| `direct_child` | `{"directory":"...","child":"..."}` | boolean |
| `artwork_rank` | `{"name":"cover.jpg"}` | preference index or null |
| `phone_filter` | `{"tracks":[...],"query":"...","rating":false,"christmas":false}` | ordered indexes; full-tag/path substring search |
| `car_search` | `{"tracks":[...],"query":"..."}` | ordered indexes; accent-insensitive word search |
| `car_matches` | `{"track":{...},"query":"..."}` | boolean |
| `matching_lists` | `{"names":[...],"query":"..."}` | matching original indexes |
| `fast_scroll_index` | `{"size":100,"fraction":0.5}` | index, -1 when empty |
| `scroll_position` | `{"index":5,"size":100}` | display label e.g. "6/100" |
| `direct_count`, `sections` | `{"size":981}` | legacy browse prefix and inclusive ranges |
| `cal_browse` | `{"size":981,"limit":100,"pageSize":40}` | `{"direct":20,"groups":[[20,59],...]}` |
| `queue_initial` | `{"order":[2,0,1],"current":0,"size":40}` | page start |
| `queue_page` | `{"order":[2,0,1],"start":0,"size":40}` | ordered page indexes |
| `valid_order` | `{"order":[2,0,1],"count":3}` | validated permutation or null |
| `infer_title` | `{"library":["locator1"],"lists":[{"name":"Main","ids":["locator1"]}],"ids":["locator1"]}` | unique exact match or null |
| `portable_queue` | `{"ids":["locator1"],"tracks":[...]}` | stable-ID sequence including duplicates, or null if unavailable/ambiguous |
| `checkpoint_normalize` | `{"saved":{...}}` | normalized checkpoint or null |
| `checkpoint_resolve` | `{"saved":{...},"tracks":[...],"root":"root identity"}` | restored plan or null |
| `restore_gate` | `{"state":null,"event":{"action":"status"}}` | state, token, optional result/issuedToken, checkpoint flags |
| `skip_undo` | `{"state":null,"event":{"action":"next","from":0,"to":1,"positionMs":42000}}` | state, positionMs (null until actual previous) |
| `snapshot_encode` | `{"root":"opaque root identity","snapshot":{...}}` | base64 of v2 snapshot (v3 when mono artwork present) |
| `snapshot_decode` | `{"root":"opaque root identity","data":"base64"}` | snapshot; accepts v1, v2 or v3 |
| `flac_decode` | `{"data":"base64 metadata bytes"}` | tags and duration; use streaming for real files |

A checkpoint is `{"queue":["locator1","locator2"],"index":0,"positionMs":42000,"title":"Main","shuffled":true,"repeatMode":2,"shuffleOrder":[0,1],"stableQueue":null,"libraryRoot":null}`.
`stableQueue` optionally stores portable path IDs; relocation from stale locators
is permitted only when `libraryRoot` matches the supplied root. Track paths
are normalized, case-preserving identities; therefore similarly named files
remain distinct. A portable migration between platforms requires an explicit
adapter root mapping and rebinding locators to the destination library. It must
not treat relative paths or IDs as authority to open files outside that root.
Restore plans use `{"members":[...],"index":0,"positionMs":42000,"shuffleOrder":[...]}`
and never request autoplay themselves.

Gate next requests serialize the returned `state`; events: `beginExplicitResume`,
`canRestore` (token, playerEmpty), `finishRestore` (token, explicit),
`beginSelection`, `isSelection` (token), `finishSelection` (token, applied),
`transportChanged`, `close`, `status`. Keep player mutation/application in the
player's single-thread event loop. Only a successful current token may apply an
async completion, and the gate's `canCheckpoint` protects the prior state.
For skip undo preserve returned `state`; events: `next` (from, to, positionMs),
`previous` (current, previous, navigates), and `invalidate`. A rewind has
navigates=false; natural transitions/queue replacements invalidate.

### Reusable search and deterministic shuffle

For a large library, send track metadata just once with `search_index_create`
(query input `{"tracks":[...]}`, returns a numeric in-process handle). Subsequent
`search_index_query` calls use `{"handle":1,"mode":"phone","query":"...","rating":false,"christmas":false}`
or mode `car` and return the same original indexes as the stateless filter/search.
Release with `search_index_release` and `{"handle":1}`. The registry is bounded
to 16 indexes; handles cannot outlive the process or be persisted. Concurrent
queries on an acquired index are safe. Recreate the handle when its track
sequence/metadata changes. Android keeps a four-entry collection identity cache.

Shared shuffle/navigation operations:
- `shuffle_order`: `{"count":981,"seed":12345,"startIndex":null}` returns a full
  deterministic Fisher-Yates permutation. A valid non-null startIndex pins that
  song first, with all other songs in shuffled order. Start Shuffle all at the
  first returned song, and persist the permutation; do not reshuffle on resume.
- `traverse`: `{"order":[2,0,1],"current":0,"direction":1,"repeatMode":0,"manual":true}`
  returns the next index or null. Direction +1/-1 is next/previous; natural
  repeat-one keeps the current song, while manual navigation ignores repeat-one.
  Repeat-all wraps the actual permutation.
- `previous_navigation`: `{"order":[2,0,1],"current":0,"repeatMode":0,"positionMs":8000,"maxRewindMs":3000,"forcePrevious":false}`
  returns `{"index":0,"positionMs":0,"navigates":false}`; when previous actually
  navigates to a different track, combine this result with the `skip_undo`
  operation to recover any outgoing skip position. `previous_action` has the
  same semantics but accepts `previous` (index or null) instead of order/repeat
  for adapters whose media engine exposes the actual neighboring track.
- `order_tracks`: `{"tracks":[...]}` sorts track indexes by case-insensitive
  display title. `voice_select`: `{"tracks":[...],"lists":[...],"query":"Main"}`
  returns a playlist record, prioritizing exact list name, then song matches,
  then a partial list name. `generated` accepts optional `existingNames` to
  suppress generated fallbacks when matching real playlists exist.
- `image_indices`: `{"paths":[...]}` returns image file indexes for batch
  sidecar selection.

## Build

With Rust 1.98 and the locked dependencies cached:
`cargo test --manifest-path core/Cargo.toml --locked --offline`.
Project build output can be set with `--target-dir core/build/cargo` and a
process-scoped `CARGO_BUILD_BUILD_DIR` to avoid overriding system Cargo configuration.
The Android Gradle build compiles the same core for the configured ABIs using the
installed Android NDK and packages the resulting shared libraries. JNI wrappers
also expose binary cache encode/decode and streaming native FLAC and Ogg Opus input without base64.

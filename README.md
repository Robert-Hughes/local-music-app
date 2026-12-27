# Local Music App

A local-first music player with a shared Rust core and native platform frontends. Android uses Kotlin, AndroidX Media3 and ExoPlayer. No streaming account, advertising, network permission or write access to the selected music library.

## Shared architecture (0.8)

The [Rust core](core/README.md) implements FLAC metadata parsing, portable root-relative track identities, M3U resolution, generated playlists, sidecar/folder-art selection, search indexes, snapshot compatibility, playback checkpoint resolution and race arbitration, shuffle/navigation, and skip-undo rules. It does not perform filesystem discovery, permissions, audio decoding/playback or UI work. Android keeps SAF, non-FLAC platform metadata, ExoPlayer, MediaSession and Android Auto as adapters. The same core is available through an in-process, versioned C ABI for native desktop frontends. JNI is a thin adapter, not a service or network RPC. The Android caches and prior playback preference keys remain compatible with 0.7.9.

Large collection search uses a bounded native index created once per immutable track sequence; subsequent keystrokes send only query/filter parameters. Periodic checkpoints reuse the current Media3 timeline's queue and permutation rather than serializing the library on every tick. Shuffle all uses a shared seeded permutation and starts at its first track; the Android engine traverses the exact supplied ordering.

## Features

- Browse local audio and M3U/M3U8 playlists, preserving file order.
- Optional playlist artwork: put a PNG, JPG or JPEG beside the playlist with the same base filename (e.g. Mix.m3u and Mix.png). Matching is case-insensitive within the same directory, with PNG then JPG then JPEG preferred. The phone playlist banner and Android Auto use the same sidecar; a generic playlist image is shown when absent/unreadable. Library has its own default. Refresh library after changing images; a normal startup/reconnect also revalidates them. Images remain read-only and local.
- Read FLAC Vorbis comments including repeated custom tags; distinguish missing ratings from zero.
- Generate Main (rating >= 3, excluding seasonal-only), All (rating >= 3) and Christmas (rating >= 3 and Christmas season) when corresponding playlist files are absent. Generated lists sort newest ADDED first. The separate Library view includes all indexed music, including unrated and rating-0 songs.
- Search titles, artists and tags; filter by rating or season without changing the selected list order.
- Paper & Ink interface: warm ivory, black typography, cobalt accents, embedded album artwork, compact rows, adaptive display layout, a horizontally scrolling collection home with tappable artwork to open each collection and independent Play all and Shuffle all controls, separate Library card, collection detail navigation and a draggable fast-scroll thumb with current-position/total preview.
- Background playback, seek, shuffle, repeat, queue, audio focus and Bluetooth media controls. A cold launch restores the last available queue, track, position and playback modes paused; explicit playback resumption still works from Android Auto and media controls. Checkpoints are updated on transport changes and every five seconds during playback. Next then Previous returns to the outgoing track position when Previous actually navigates back; ordinary Previous rewind behaviour is unchanged.
- Android Auto media library integration with native car controls and playback resumption. On an initial install, play a track before expecting automatic playback to resume.
- Read music from the folder chosen via Android's Storage Access Framework. The last complete library snapshot (tracks, tags and ordered playlists) is loaded from private, non-backed-up storage at startup. A background scan revalidates additions/removals/changes; the first launch without a snapshot scans as usual. The Refresh library menu forces revalidation. Artwork uses embedded images first, then case-insensitive cover/folder JPG, PNG or JPEG files from the same folder, or its album parent for numbered disc directories, when using Android external-storage SAF. Only the selected tree is queried. Metadata and artwork caches remain local; changing the chosen folder invalidates the old snapshot.

## Build and run

Requires JDK 17+, Android SDK platform 36, Build Tools 35.0.0, Android NDK r30 (30.0.16248370), Rust/Cargo 1.98 and the Rust aarch64-linux-android and x86_64-linux-android standard-library targets. Open in Android Studio, or from a terminal with ANDROID_HOME configured:

```
./gradlew :app:assembleDebug :app:testDebugUnitTest
```

On Windows use gradlew.bat. Gradle builds both native Android ABIs and a host JNI library for JVM tests, with project-local Cargo output under core/build/cargo/ and generated APK libraries under app/build/. The native dependency versions are locked; builds use Cargo offline by default. On a new machine, populate the Rust dependency cache explicitly before building, or opt in to dependency downloads with -PrustAllowDownload=true. No global Cargo settings are changed. The debug APK is in app/build/outputs/apk/debug/. Select the directory containing your local music and playlists in the app's folder chooser. It will not change those files.

A normal debug build uses the Android SDK's local debug key. To update an existing installation signed with a separate development key, set LOCALMUSIC_KEYSTORE to its local path before building. Keys should never be committed. A differently signed APK cannot update an installed app of the same application ID.

## Android Auto

Android Auto renders the car interface, not the phone layout. Enable its developer test mode when testing a sideloaded media app, as documented by [Android Developers](https://developer.android.com/training/cars/testing). Select Local Music in the car's launcher and play a track. Each playlist and Library view starts with **Play all** and **Shuffle all**. Long lists display their first 20 songs directly, then consecutive numbered ranges through 100, 200, and so on, to avoid the host's large-list browsing limits and preserve the original order; selecting a song still queues the entire original playlist at its selected position. Now Playing exposes state-dependent shuffle and repeat preferences via standard Media3 commands; the host chooses transport-row or overflow placement. Active queue metadata names the source playlist or Library and is restored on resume; the tested Android Auto host shows this title on its Queue screen. Search uses the native car media search interface (title, artist, album, genre and playlist name); Android Auto decides when the keyboard and other browse controls are displayed. Voice search is also supported. The host owns its A–Z navigation control and may still display it. Android Auto's Start music automatically setting normally resumes the last-used media app rather than choosing a fixed default app.

### Templated media experience (0.7)

The optional Car App Library (CAL) frontend uses Android Auto's driving-optimized templates on Car API 8 or newer. Older hosts can still browse the same MediaLibraryService; there is only one playback engine and media session. The CAL frontend provides large horizontal collection artwork tiles that open playlists with Play all and Shuffle all actions, original-order browsing without alphabetic indexing, grouped long playlists, search (submit the full query to preserve the host keyboard), a source-title header on Now Playing and a custom queue. The queue opens near the playing song, marks the current song with a play icon and shows no more than 40 tracks at once (or fewer if the host requires it), and uses the actual ExoPlayer traversal order when shuffle is enabled. Previous/next pages do not replace or truncate the playback queue.

The host, not this app, owns final layouts and transport-control placement. CAL 1.9 alpha features, such as the updated search header, require the host to advertise Car API 9; on Android Auto enable **Unknown sources** and, if available, **Enable CAL Beta Features** in Developer settings. Version 0.7.4 was verified on the official 1280 x 720 Desktop Head Unit with Car API 9: collection actions, search submission, source title, shuffle/repeat, queue window around the current song, and folder-art fallback on both phone and car. Actual template rendering and legacy fallback must still be verified on the intended vehicle head unit; see [Build a templated media app](https://developer.android.com/training/cars/apps/media).

## Tests

Run the shared Rust tests independently using cargo test --manifest-path core/Cargo.toml --locked --offline (optionally with a project-local --target-dir). The Android JVM tests load the real host JNI library rather than replacing native policies with Kotlin mocks. They cover FLAC custom tags, generated list rules, playlist order, UTF-8 BOM, Windows-style paths, rejecting ambiguous matches, stable navigation, versioned snapshot compatibility/root mismatch/corruption handling, ordered car browse and search, exact shuffle permutation, portable checkpoints, restore races, skip undo and a synthetic large-library benchmark. Test phone and car behaviour while parked, including background controls and playback resumption. v0.3.1 was tested with the official Android Auto Desktop Head Unit: all four tabs, album artwork, track selection, playlist queue and automatic playback after reconnecting. v0.6.1 car testing verified Play all, Shuffle all, selecting a song in a later numbered section without truncating the queue, and native search. v0.6.2 updates Media3 to 1.9.2 after reproducing a valid FLAC file stalling at the same timestamp with rapid READY/BUFFERING transitions in 1.6.1. Upstream [FLAC header-detection fix](https://github.com/androidx/media/issues/558) shipped in 1.9.0; replay passed the former stall point and resumed after simulator disconnect/reconnect. Other head units and cold-start resumption still need further testing.

## Roadmap

Additional metadata formats, testing on more Android devices and future desktop support.

## Licence

MIT.
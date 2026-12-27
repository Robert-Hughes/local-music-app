# Local Music App

A local-first music player for Android. Kotlin, AndroidX Media3 and ExoPlayer. No streaming account, advertising, network permission or write access to the selected music library.

## Features

- Browse local audio and M3U/M3U8 playlists, preserving file order.
- Read FLAC Vorbis comments including repeated custom tags; distinguish missing ratings from zero.
- Generate Main (rating >= 3, excluding seasonal-only), All (rating >= 3) and Christmas (rating >= 3 and Christmas season) when corresponding playlist files are absent. Generated lists sort newest ADDED first. The separate Library view includes all indexed music, including unrated and rating-0 songs.
- Search titles, artists and tags; filter by rating or season without changing the selected list order.
- Paper & Ink interface: warm ivory, black typography, cobalt accents, embedded album artwork, compact rows, adaptive display layout, dedicated Library/Playlists navigation and a draggable fast-scroll thumb with current-position/total preview.
- Background playback, seek, shuffle, repeat, queue, audio focus and Bluetooth media controls.
- Android Auto media library integration with native car controls and playback resumption. On an initial install, play a track before expecting automatic playback to resume.
- Read music from the folder chosen via Android's Storage Access Framework. The last complete library snapshot (tracks, tags and ordered playlists) is loaded from private, non-backed-up storage at startup. A background scan revalidates additions/removals/changes; the first launch without a snapshot scans as usual. The Refresh library menu forces revalidation. Metadata and artwork caches remain local; changing the chosen folder invalidates the old snapshot.

## Build and run

Requires JDK 17+, Android SDK platform 36 and Build Tools 35.0.0. Open in Android Studio, or from a terminal with ANDROID_HOME configured:

```
./gradlew :app:assembleDebug :app:testDebugUnitTest
```

On Windows use gradlew.bat. The debug APK is in app/build/outputs/apk/debug/. Select the directory containing your local music and playlists in the app's folder chooser. It will not change those files.

A normal debug build uses the Android SDK's local debug key. To update an existing installation signed with a separate development key, set LOCALMUSIC_KEYSTORE to its local path before building. Keys should never be committed. A differently signed APK cannot update an installed app of the same application ID.

## Android Auto

Android Auto renders the car interface, not the phone layout. Enable its developer test mode when testing a sideloaded media app, as documented by [Android Developers](https://developer.android.com/training/cars/testing). Select Local Music in the car's launcher and play a track. Each playlist and Library view starts with **Play all** and **Shuffle all**. Long lists display their first 20 songs directly, then consecutive numbered ranges through 100, 200, and so on, to avoid the host's large-list browsing limits and preserve the original order; selecting a song still queues the entire original playlist at its selected position. Now Playing exposes state-dependent shuffle and repeat preferences via standard Media3 commands; the host chooses transport-row or overflow placement. Active queue metadata names the source playlist or Library and is restored on resume; the tested Android Auto host shows this title on its Queue screen. Search uses the native car media search interface (title, artist, album, genre and playlist name); Android Auto decides when the keyboard and other browse controls are displayed. Voice search is also supported. The host owns its A–Z navigation control and may still display it. Android Auto's Start music automatically setting normally resumes the last-used media app rather than choosing a fixed default app.

## Tests

Unit tests cover FLAC custom tags, generated list rules, playlist order, UTF-8 BOM, Windows-style paths, rejecting ambiguous matches, stable navigation, and versioned snapshot round-tripping, root mismatch and corruption handling, plus ordered car browse sections and case/accent-insensitive search. Test phone and car behaviour while parked, including background controls and playback resumption. v0.3.1 was tested with the official Android Auto Desktop Head Unit: all four tabs, album artwork, track selection, playlist queue and automatic playback after reconnecting. v0.6.1 car testing verified Play all, Shuffle all, selecting a song in a later numbered section without truncating the queue, and native search. v0.6.2 updates Media3 to 1.9.2 after reproducing a valid FLAC file stalling at the same timestamp with rapid READY/BUFFERING transitions in 1.6.1. Upstream [FLAC header-detection fix](https://github.com/androidx/media/issues/558) shipped in 1.9.0; replay passed the former stall point and resumed after simulator disconnect/reconnect. Other head units and cold-start resumption still need further testing.

## Roadmap

Additional metadata formats, testing on more Android devices and future desktop support.

## Licence

MIT.
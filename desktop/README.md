# Local Music for Windows

Native Windows companion to the Android player. C# and WinUI 3 provide the Windows UI and the platform playback adapter; the shared Rust core supplies playlist interpretation, tags, searching, ordering, shuffle, traversal, previous-track undo and checkpoint resolution. A C ABI and P/Invoke connect the two in the same process: local audio playback requires no web view or network service.

## Build and run

Requirements: Windows 11 x64 (Windows 10 build 19041+ should work, not yet tested), .NET 10 SDK, Rust x64 MSVC toolchain and Windows SDK/C++ build tools. The build restores project-local NuGet packages and uses the pinned Windows App SDK from the project. The application is unpackaged and self-contained; users don't need a separate Windows App SDK runtime installation. No administrator changes, developer settings or MSIX registration are needed to build or run the app.

From the repository root:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File desktop/scripts/Build.ps1
```

The execution policy override applies to that PowerShell process only. If the shared Rust release DLL is up to date, pass `-SkipCore`; if NuGet has already restored, pass `-NoRestore`. The script prints the executable path. Close a running copy before rebuilding in the same output directory.

Open Local Music, choose a local music folder and it will scan all supported audio files and local M3U/M3U8 playlists. Refresh checks changes against a cached snapshot. Use one artwork image beside a playlist with the same filename stem, e.g. `Music.m3u8` and `Music.jpg`. Library and missing artwork use original built-in icons. A matching .mono.png is indexed by the shared core for legacy Android Auto, but Windows continues displaying the full-colour image. Music folders and files are never modified by the player. Settings, scan cache and playback state live under the user's local app data; a test can override that with `--state-dir`.

Click a collection to view it, double-click a track or hit Enter to play, or use Play all / Shuffle. Selecting a track while searching queues the complete displayed result set in its existing order, from the exact selected occurrence, and labels the queue with the collection and search term. Play all / Shuffle always act on the whole collection, even while search filters the visible tracks. Changing or clearing the search does not change the already-created queue. Selecting a track preserves the current shuffle toggle (when enabled, the selected occurrence starts the shuffled traversal), matching Android; Play all and Shuffle set the mode explicitly. The queue lists actual playback order and scrolls to the current track. Standard Windows Media Player decoding (including FLAC, WAV, MP3 and AAC on supported Windows systems) is used. Native system media controls use the same controller as buttons and keyboard commands. Space toggles playback when focus isn't on an input/control. A cold restart restores the previous queue, track, playback position and modes paused, never automatically blasting audio.

The playlist and queue use the same fast-scroll rail, matching the Android list affordance: a proportional cobalt thumb, a larger drag target, and a transient `index/total` position badge beside the pointer. Drag the thumb or click anywhere on its rail to jump; conventional wheel, touch, keyboard and virtualized scrolling remain native. Each rail tracks its own viewport and hides when its list fits, including empty or short filtered results. The badge describes the proportional track position in the current list (not the selected/playing track).

Transport controls read the same seven canonical monochrome vector resources as Android, via [shared/control-icons](../shared/control-icons/README.md). WinUI renders native geometry and uses its own input, focus and colour states.

## Music videos on Windows

Add a VIDEOS Vorbis comment to a FLAC file, or a UTF-8 iTunes freeform atom (mean=com.apple.iTunes, name=VIDEOS) to an M4A/ALAC file, containing an ordered JSON array, for example:

```json
[{"kind":"music","url":"https://www.youtube.com/watch?v=JGwWNGJdvx8"},{"kind":"lyrics","url":"https://www.youtube.com/watch?v=_dK2tDK9grQ"}]
```

The chevron on the camera split button shows only the available videos for the current track in tag order. Choosing a video enables video mode, selects that exact video, and saves its kind as the preference for subsequent tracks and launches. The player tries the chosen link first, then the remaining links in array order if embedding fails. Missing kinds leave the stored preference intact. The menu numbers multiple videos of the same kind in tag order. A legacy MUSICVIDEO URL is used when there are no valid VIDEOS entries. Watch, short link, Shorts and embed URLs are supported.

Refresh the library to pick up changed tags, including those on the current queue. Queue metadata is rebound by path without modifying playback order or position. The Windows metadata adapter reads MP4 iTunes freeform fields alongside standard Windows music properties; the M4A/ALAC reader version invalidates older cached entries even if the file is unchanged. The parser skips audio payloads, ignores other namespaces and rejects out-of-bounds atoms; it never changes source files. A small cobalt camera next to the track title in the collection and queue identifies tracks with at least one valid video link; hover for the count. Click the playing artwork or adjacent upward chevron to open Now Playing, with a large album image or aspect-fit video above the unchanged transport. The small artwork stays visible and the entire transport layout remains fixed when switching views; either the artwork or downward chevron returns to the library. The camera and kind menu appear only in this view. Click the camera to switch sources, or the downward chevron to return to your library and local audio at the same timestamp. The Now Playing queue can be opened separately. Switching carries over elapsed seconds and the current play/pause state, keeping the seek bar active with the local duration until the video reports its duration. The camera and chevron form one split control. The volume slider and mute control apply to both sources and are saved between launches without changing system volume. The tested YouTube embed clamps volume below 5%, so the app explicitly mutes video below that threshold; local audio still supports 1–4%. Cuts of different lengths can drift or reach the end.

Only tagged tracks in video mode load the official YouTube IFrame player via the Edge WebView2 runtime. The player contacts YouTube and uses a browser profile under the app state directory. Standard player controls are hidden. YouTube may still show branding, ads or prompts. The local decoder stays paused while the video supplies picture, sound and duration. The local track supplies the title, artwork and queue identity. Untagged tracks and failed embeds use local audio. Minimising or shrinking the window below 360 by 510 effective pixels switches video mode off. Restart always restores local audio paused.

Keep Video/player.html beside the application in its Video subfolder when copying the build. The HTTPS host localmusic.desktop maps only that folder and matches the unpackaged app manifest identity.

## Tests

For optional live video checks, set LOCAL_MUSIC_TEST_VIDEO to an embeddable, authorised YouTube video ID with at least 20 seconds of content before running the tests. The public-domain NASA Apollo 11 first-step footage (xSdHina-fTk) is a tested example. This uses the temporary fixture, mutes the WebView, and tests playback, seeking, switching and a simulated embed error. Leave the variable unset for offline tests.

Pass the path to an FFmpeg executable as -OpusEncoder for optional synthetic Opus and MP3 scanner fixtures (including ID3v2.3 TXXX). After building, close other Local Music instances to keep the test's media session unambiguous, then run:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File desktop/scripts/Test.ps1
```

This creates isolated generated silent WAV fixtures and a playlist with a duplicate entry, validates the real native UI-backed controller, decoder, seek, search, playlist order, sidecar, shuffle, repeat, media transport controls, previous-track undo and separate-process paused restore. The test reports are saved under ignored `desktop/build/tests`. It does not read or modify personal music, playback state or settings. Native shared-core tests remain in `core/` and Android parity tests in `app/`.

## Responsibilities

- `NativeCore`: versioned ABI binding, UTF-8 JSON envelopes and Rust buffer lifetime, streamed FLAC input.
- `LibraryStore`: read-only filesystem enumeration, Windows metadata and isolated snapshot/cache; shared core processes FLAC, Opus and MP3 custom tags, playlist semantics, sorting and artwork resolution.
- `PlaybackController`: serializes UI/system media commands; delegates decisions about order, shuffle, navigation, undo and restore to the Rust core. It retains only the Windows-specific state and connects those decisions to transport.
- `PlaybackEngine`: Windows MediaPlayer/System Media Transport Controls adapter; decoding, position, seek, media session metadata and hardware/media command routing.
- `MainWindow`: native Windows controls, virtualized track and queue rows, responsive Paper & Ink layout, local filesystem folder picker, Windows artwork thumbnails and explicit subpixel coverage for built-in vector icons.

Current scope: local Windows filesystem folders; x64 builds. Media formats are subject to installed Windows codecs. Native C# WinUI rendering is separate from Android UI by design. Cross-device state synchronization, installers/signing, editing music tags, and playback on platforms other than Windows/Android are not included.

### Optional temporal scroll diagnostic

The normal ListView configuration disables the framework's default scrolling placeholders and uses an opaque, matching paper viewport. To investigate compositor flicker using an isolated test profile, start the app with the following diagnostic flags and press F8 while it has focus:

```powershell
LocalMusic.Desktop.exe --state-dir "C:\path\to\isolated\state" --library "C:\path\to\fixture" --skip-smtc --scroll-capture "C:\path\to\scroll.avi" --scroll-capture-auto
```

The optional auto flag continuously exercises both native ScrollViewer controls for an 11-second repeatable stress test; omit it to scroll manually during the recording. The app captures only its own window via Windows Graphics Capture (no audio, monitor or unrelated app capture). It writes a local MJPEG AVI and JSON of per-frame viewport grey-pixel ratios and changing frame counts. Use `--scroll-placeholder-baseline` together with the capture flags to A/B the old WinUI default placeholder/transparent viewport configuration. No recording runs by default. Store outputs in ignored build/test folders; do not commit personal music artwork or recordings.
Volume-transition diagnostics (Windows): set LOCAL_MUSIC_HANDOVER_PROBE=1 before desktop/scripts/Test.ps1 to substitute a very quiet synthetic tone for the silent test fixtures and measure the default render endpoint peak during a 90 → video → 10 → local transition. Add LOCAL_MUSIC_TEST_VIDEO with an authorized test clip to exercise the live iframe (muted at the WebView boundary while measuring the local source). Measurements require an otherwise quiet output endpoint; background audio invalidates the acoustic peak comparison. A standard test run without this opt-in probe validates the controller, actual YouTube embed, quality tooltip and source reopen independently. Set LOCAL_MUSIC_HANDOVER_TRACE=1 only when investigating a real-session transition; the optional diagnostic writes short peak-level/event snapshots to handover-trace.jsonl in the player state directory. It captures numeric render peaks and volume settings only, no audio samples, track information or microphone data. Relaunch normally to disable it. No ramp or gain interpolation on handover.

### Video-to-local gain handover (2026-12-30)

Reproduction: play local audio at a high level (97–100%), turn on a video, reduce the slider (particularly to 0%), then switch back to audio. The slider and MediaPlayer.Volume property both already reflected the lowered level, but Windows render-endpoint peaks showed a short unwanted burst. One 0% transition reached 0.916 normalized peak and decayed back to silence over roughly half a second. Per-session telemetry identified local playback as the active source during the burst; the outgoing WebView session was silent and the Windows session's master volume was unchanged. The session peak meter itself can show pre-gain signal, so the endpoint meter is needed to assess audible output. An isolated local-source test, including seeking while paused, did not reproduce the burst; the failure depended on the video/local handover.

Experiments: a temporary 600ms gap between WebView disposal and local resume prevented the burst in two 0% trials, but a fixed delay or gain ramp would merely mask the defect. Explicit pause/mute and waiting for the WebView's stopped indication also did not fix it: one transition acknowledged stop in 43ms, followed by a 0.871 peak after starting local playback. The evidence localizes the failure to reuse of the suspended native playback/render pipeline at handover; the internal Windows media-pipeline mechanism is not exposed by the API.

Fix: mark the local source dirty when gain or mute changes while video is active. When returning to audio, clear and reopen the local source with the current requested gain, wait for MediaOpened, seek to the last video position, reapply gain, and resume respecting playback intent. If no gain change was made, the existing fast seek/resume path remains. The corrected real-session test reopened in about 115ms and Rob confirmed the audible burst was gone. The combined endpoint meter recorded small residual activity from an unidentified source (maximum ~0.10, versus ~0.92 before); a subsequent synthetic-tone run found ~0.09 endpoint activity even while both test sources were silent, consistent with unrelated system audio contaminating the combined meter. Rob subsequently confirmed other audio was playing and repeated real-use testing without the audible burst. No fixed delay, interpolation, or changes to the Windows mixer.

The optional LOCAL_MUSIC_HANDOVER_TRACE diagnostic now records per-session peak/gain/mute/state for the local process and its WebView process family alongside endpoint peaks. It stores numerical samples only, not audio. Normal builds do not enable tracing.

The Now Playing VIDEO MODE label has a tooltip for current quality reported by the YouTube onPlaybackQualityChange event. Auto remains in use; the supported YouTube iframe API no longer permits forcing a quality or retrieving it directly. See https://developers.google.com/youtube/iframe_api_revision_history. When no event has arrived the tooltip explicitly reports Auto rather than implying a known resolution.

### Windows global media keys (2027-01-01)

In video mode the embedded WebView2 runtime registered a second Windows system
media session for the same track. Live GSMTC diagnostics showed
LocalMusic.Desktop.exe playing with Next/Previous enabled, but the current
session was msedgewebview2.exe playing with both commands disabled. Windows
therefore routed the keyboard media keys to the embedded browser rather than
our shared queue controller.

Both video adapters now use the same per-app WebView2 environment options,
including Microsoft's documented --disable-features=HardwareMediaKeyHandling
flag. No global keyboard hook, registry change or ordinary Edge setting
change is needed. Native SMTC remains responsible for playback and queue
commands in audio and video mode. The silent offline X-shaped fixture checks
that embedded playback does not create its own Windows media session; the
normal integration smoke checks route Play/Pause/Next/Previous via Windows
GSMTC. All 120 smoke checks and separate-process paused restoration passed,
with no externally loaded music. Physical media key behaviour in live video
mode remains to be confirmed by the user.

See https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/webview-features-flags.

### Playlist current-track marker and YouTube errors

Playlist rows use the same cobalt triangle as the queue, in the fixed number column without shifting artwork or text. The marker follows the current audio identity across views, search and metadata refresh. Within the source collection, the queue index (or matching occurrence ordinal for filtered queues) distinguishes repeated occurrences; like the queue, the marker remains while paused. Android already highlights the current track using tinted row/title styling.

Known YouTube iframe error codes (2, 5, 100, 101/150, 153) are interpreted in the video-unavailable status while retaining the numeric code; unknown codes remain diagnosable. When an owner disallows embedding, the player falls back to local audio instead of trying to bypass the restriction. See https://developers.google.com/youtube/iframe_api_reference#onError.

### X video widget investigation (2026-12-31)

The official X video-only embed is available through its oEmbed endpoint with the
video widget type. Trade Secrets (public post 2132190364513775745) returned a
`twitter-video` widget and creator metadata. X documents the widget, but no
supported equivalent of the YouTube iframe API for transport, seeking, volume or
position callbacks was found.

A separate WebView2 DOM-only prototype loaded the official widget without
starting playback or extracting media URLs. It discovered a real HTML5 video in
a child frame on the widget's own origin, with its usual play/pause methods,
currentTime and volume properties. Ordinary page JavaScript cannot access a
cross-origin frame; WebView2's documented CoreWebView2Frame.ExecuteScriptAsync
can run script in the frame.

The experimental desktop adapter now accepts canonical HTTPS X/Twitter post URLs
in the existing VIDEOS metadata, alongside YouTube links. It uses the official
video-only widget in a local WebView2 page. Only the exact widget frame origins
(platform.twitter.com or platform.x.com) may be queried, and only when they
contain exactly one HTML5 video. Standard media controls and position/duration,
volume, mute, and decoded frame height are used; no media URLs, credentials or
stream data are read. The source initially remains browser-muted while it
confirms the requested position, playback and gain, and discards stale command
responses. Unsupported widgets, blocked playback and missing/failed frames
time out and fall back to another tagged video or local audio at the retained
position. Quality is informational; the widget chooses its own stream.

Fullscreen is manual: click the X widget's Full screen control. It fills the
native WebView2 pane without resizing the app or removing the transport bar.

**Browser-scoped pointer experiment (31 December 2026):** On an offline
X-shaped cross-origin fixture, WebView2's normal DevTools pointer
press/release (no user-activation override) successfully entered native
in-pane fullscreen in a standalone WinForms host without moving the OS
cursor or changing window bounds. The same verified semantic button and
geometry in the production WinUI 3 WebView2 control behaved differently.
With a local generated silent H.264 video, the click reached the button
as trusted, browser user activation was active, fullscreen was enabled,
document focus was true, and the exact native test window was foreground;
nevertheless the fullscreen promise rejected with TypeError: not granted.
A normal physical/UI-automation click on the same button in the same
foreground WinUI window immediately entered DOM and native fullscreen.
Consequently the pointer fallback was not integrated or deployed. Do not
introduce global mouse movement, arbitrary coordinate clicks, or security
overrides to force this; the normal widget fullscreen control works and
retains the application's transport bar. The failed automatic semantic click
and its temporary diagnostics were also removed; production uses the normal
widget button only. The exact host-level
reason is not established; the failure is not missing browser activation,
wrong target, media type, or native foreground state in this fixture.

The offline smoke runner maps the widget origin to a local silent synthetic
fixture (all unrelated resource requests denied); it checks the origin guard,
native HTML media controls, adapter startup, rapid command changes and mixed
provider fallback without fetching any external media. The live X widget has
not been playback-tested. As X has no supported transport API, the adapter is
a best-effort prototype: site updates or the provider's playback restrictions
may break it, in which case ordinary local playback continues.
See https://publish.x.com/ and the Microsoft CoreWebView2Frame API reference.

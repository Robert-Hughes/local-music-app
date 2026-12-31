# Audio spectrum visualiser: feasibility notes (31 December 2026)

Status: research only; no implementation or new permission changes. Goal: optional frequency-band bars in Now Playing, driven by the actual currently audible source rather than a decorative animation.

## Platform options

| Playback path | Possible PCM access | Assessment |
| --- | --- | --- |
| Windows local audio (native MediaPlayer) | WASAPI application/process loopback | Good candidate; isolate the playback process tree, not the whole output endpoint. |
| Windows embedded YouTube/X video (WebView2) | Potentially application loopback of already rendered audio | No supported raw PCM API in either embed; renderer/audio utility process attribution and provider/platform restrictions must be tested. Do not try to extract or fetch the media stream. |
| Android local audio or future local video (Media3/ExoPlayer) | Media3 audio processor before the audio sink | Preferred for decoded PCM, does not require microphone permission. Verify whether audio offload/passthrough bypasses it and measure power use. |
| Android embedded web video (future) | Separate WebView playback/audio session | No equivalent guaranteed PCM access. Playback capture is permission/policy-dependent and a generic device capture would mix unrelated apps. Leave unsupported unless a supported, isolated route is proven. |
| Android Auto | Host-owned template | No custom visualiser surface in the current car UI; keep any visualiser to the phone or desktop. |

## Windows design

The existing app uses native MediaPlayer for local playback and separate WebView2 video providers. The handover diagnostic's per-session peak meter measures amplitude, not a frequency spectrum. Endpoint-wide capture was contaminated by unrelated playback during handover investigation.

Windows application loopback (Windows 10 build 20348+ / Windows 11) can capture a process tree's rendered samples without recording the whole device. If revisited, start with a temporary synthetic tone fixture in the player and a separate unrelated process producing another tone; confirm FFT bins follow only the player. Repeat with a user-owned synthetic video and determine whether the WebView2 renderer/audio utility process belongs to the captured tree. Do not infer isolation from the parent PID alone. If an embed/provider prohibits capture or isolation is not reliable, omit the spectrum in that mode.

## Android design

Prefer a Media3 audio processor delivering PCM samples for local playback. Android's audio-session Visualizer API can supply waveform/FFT data but exposes low-resolution 8-bit samples, requires RECORD_AUDIO permission, and a global session may include unrelated audio. It is not the preferred primary solution. Test processor format changes, seek/pause, offload, audio focus and battery cost; do not change the playback pipeline merely to support a background animation. A future embedded WebView video path would need separate validation and should not require system-wide recording or microphone capture.

## UI and implementation principles

- Compute FFT/banded magnitude (e.g. logarithmic frequency bands), smooth displayed levels, refresh around 20–30 Hz; do not confuse volume with spectral content.
- Work only with permitted, currently rendered/decoded audio in memory; discard samples immediately. No saved recordings, stream extraction, external audio fetch or media reconstruction. Use synthetic fixtures and user-owned content for development tests.
- Run only when the optional visualiser is visible and the app is playing. Stop capture/processing when paused, hidden, or switching sources; keep the existing playback and handover semantics unchanged.
- Consider Windows isolated loopback first; then Android local PCM if desired. Video support is conditional, not a promise; fall back to artwork/normal video UI when unavailable.

## References

- [Microsoft: Application loopback audio sample](https://learn.microsoft.com/en-us/samples/microsoft/windows-classic-samples/applicationloopbackaudio-sample/)
- [Microsoft: IAudioMeterInformation peak value](https://learn.microsoft.com/en-us/windows/win32/api/endpointvolume/nf-endpointvolume-iaudiometerinformation-getpeakvalue)
- [Android: Visualizer](https://developer.android.com/reference/android/media/audiofx/Visualizer)
- [AndroidX Media3 AudioProcessor](https://developer.android.com/reference/androidx/media3/common/audio/AudioProcessor)

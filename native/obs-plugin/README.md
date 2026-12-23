# Perfect Comms OBS recording

Optional Windows x64 plugin for native Windows Perfect Comms and 64-bit OBS Studio. The same DLL supports OBS 32.2.2 and 33.0.3. The integration is off by default. It provides one combined OBS audio source and separate synchronized files for incoming voices. Record your own microphone separately. Linux/Proton, macOS/Wine/CrossOver, and Android are not supported.

## Install and record

1. Install the matching desktop `PerfectComms.dll` in Among Us. Close OBS and extract `PerfectComms-OBS-win-x64.zip` to a temporary folder. Do not put the OBS plugin in BepInEx.
2. Use one of these [Windows plugin locations](https://obsproject.com/kb/legacy-plugin-developer-info), then restart OBS. Create missing folders as needed.
   - **OBS 33 or newer:** copy `plugins` into `%ProgramData%\obs-studio`. Check for `%ProgramData%\obs-studio\plugins\perfect-comms-obs\perfect-comms-obs.dll`.
   - **Portable OBS 33 or newer:** copy `plugins` into the portable OBS root, next to `bin`. Portable OBS ignores ProgramData.
   - **OBS 32, installed or portable:** copy only `plugins\perfect-comms-obs\perfect-comms-obs.dll` into the OBS installation's `obs-plugins\64bit` folder.
   - **Upgrading to OBS 33:** keep the new DLL directly under `plugins\perfect-comms-obs`. Remove any old `perfect-comms-obs.dll` in `obs-plugins\64bit` or `%ProgramData%\obs-studio\plugins\perfect-comms-obs\bin\64bit`. Keep existing sources and scenes.
3. In Perfect Comms **Voice settings > Audio**, enable **OBS recording integration**. Host or join an online lobby. Voice connects automatically. Set **Separate Voice Files** to **Per player** (default) or **Alive / dead**. Mode changes apply to the next recording.
4. In OBS Sources, add **Perfect Comms** once and reuse it through **Add Existing** across scenes. Duplicate new instances stay silent. Keep **Advanced Audio Properties > Sync Offset** at **0 ms**; offset changes are rejected.
5. Avoid capturing voice chat twice. Turn **OBS Compatibility Mode** off in Perfect Comms and remove any Application Audio Capture of **Perfect Comms Audio**; the **Perfect Comms** source replaces it. Capture game sound with an **Application Audio Capture** of **Among Us** instead of **Desktop Audio**, because Desktop Audio also contains voice chat. A typical setup has three audio sources: **Perfect Comms** (voice chat), **Among Us** (game sound), and your microphone.
6. Select Advanced output mode in OBS **Settings > Output**, enable the recording audio tracks you need, and assign sources in **Advanced Audio Properties**. For example: track 1 combined mix, track 2 game, track 3 your microphone, track 4 the combined Perfect Comms source. The separate WAVs do not consume OBS's six available tracks.
7. Choose a supported recording format below, disable automatic file splitting, and select a writable recording folder on a sparse-file-capable volume such as NTFS or ReFS. No component of the recording path may be a junction or symbolic link.
8. Use OBS Start/Stop/Pause/Resume to control both video and stems. After stopping, allow up to ten seconds for audio draining and finalization before closing OBS or leaving the lobby. Check status before relying on the files.

## Find and edit voice files

Recording `match.mkv` creates a sibling `match-voices` folder, with a numbered suffix on collision. Files are 48 kHz stereo 32-bit float WAV, converted to RF64 when needed for size. Use an editor supporting float WAV and RF64.

**Per player** creates files for permitted displayed identities that contribute audio. Safe aliases collapse with their displayed identity rather than revealing the underlying speaker. Hidden identities share `Private voices.wav`. **Alive / dead** creates `Alive voices.wav` and `Dead voices.wav` as needed, plus `Private voices.wav` when the group is protected. A silent or absent identity need not create a file.

Import all WAVs and the video at timeline **0**. Keep leading silence intact. Completed files match the accepted OBS video timeline, including quiet gaps, late joins, and removal of paused time. When using the individual files, mute/remove the combined Perfect Comms track from the video to avoid doubling voice; retain your separately recorded game and microphone tracks.

Stems follow permitted incoming voice, local deafen and Speaker Volume, player/group gains, spatial routing, and mod voice filters. This is logical audible routing, independent of the physical Windows output device. Your local mic is not included. Stems are taken before the combined limiter and before OBS source processing: the OBS fader and OBS filters change the combined source, not the separate files.

## Status and troubleshooting

Check **Audio > OBS recording status** in Perfect Comms. **Open guide** opens the [player setup guide](https://artriy.github.io/Perfect-Comms/obs#obs-recording-integration). In the OBS source's Properties, click **Refresh connection and recording status** for the latest message and output folder.

- Missing source or Legacy badge: check the installation folder for your OBS version and portable mode. Restart OBS and check the OBS log for load errors.
- Waiting for voice: host or join an online lobby. A private lobby with no other players is enough. The main menu and Freeplay do not start lobby voice.
- Connecting to OBS or Waiting for OBS: add the source and refresh Properties. You should see Connected in the game and Ready in OBS before you record.
- Access denied: run OBS and Among Us under the same Windows account without administrator privileges. If the bridge is busy, close extra OBS instances. If the handshake times out, check the plugin version and restart OBS. The plugin retries automatically.
- Echo/doubling: disable duplicate application/desktop voice capture and check monitoring. In your editor, do not mix the combined voice track with the same separate voices.
- Missing named files: check hearing rules, deafen, Speaker Volume, and player volumes. Hidden identities intentionally merge into Private voices.
- Recording error: read the displayed message. Check supported output, Sync Offset 0, disabled file splitting, disk space/permissions, sparse-file support, and junctions/symbolic links in the whole recording path. Invalid timestamps, output errors, exhausted bounded queues, and disconnects during finalization fail visibly. Voice chat continues; an errored folder may be incomplete. Correct the cause before starting a new recording.

## Output and synchronization contract

Supported output types (tested with OBS Studio 32.2.2): `ffmpeg_muxer` (standard MKV/MP4), `mp4_output` (hybrid MP4), and `mov_output` (hybrid MOV). Turn off automatic recording file splitting. Split output buffers defer multiple packet submissions, so their acceptance cannot be confirmed individually through the public API. Other output implementations are rejected visibly.

Synchronization uses OBS composition timestamps and PTS denominator ticks, including fractional FPS and encoder frame-rate divisors. Missing composition timestamps stop stems instead of guessing from DTS. The first `ffmpeg_muxer` callback accounts for exact encoder-header bytes; packet acceptance then requires its complete payload-byte increment. Hybrid MP4/MOV normalize relative PTS against the first video packet and delay clock commitment by one accepted video packet, matching the muxer's retained final sample. Audio packets never release that held video sample. Finalization on `deactivate` drops the sample the hybrid muxer does not write. Rejected stopping packets, counter mismatches, and output errors cannot silently extend stems.
Hybrid sample durations use adjacent accepted raw DTS differences, not nominal FPS, including stretched samples after dropped frames.

Confirmed neighboring video clocks also map continuous audio through dropped-video gaps when their deltas agree at 48 kHz sample precision. Explicit resume boundaries prohibit bridging paused time. Reordered B-frames can fill those gaps later without writing source samples twice.
Continuous intervals share one integer source-to-destination sample translation, retained with the clock history. Discontinuities establish a new translation; fractional anchor rounding cannot merge neighboring PCM samples.

Pause retention preserves unresolved pre-pause encoder audio across arbitrarily long pauses, while discarding later paused input. The conservative retention horizon is the pause notification plus two global video frame intervals, matching OBS's maximum future pause boundary. Resume retains that unresolved window for the existing ten-second encoder timing allowance. Queue exhaustion remains a visible error, never an unbounded allocation.

After the final accepted video interval, the writer waits up to ten seconds for a combined-audio timestamp reaching its absolute end. The helper sends combined first within each batch, after all prior-batch stems. That next-batch watermark therefore confirms receipt of earlier stems before finalization. A missing watermark or disconnect during draining is reported as incomplete recording.

WAV files use sparse silence and convert their reserved RIFF header to RF64 when needed. The recording volume must support sparse files (for example NTFS or ReFS); unsupported volumes fail visibly. The voices directory is created atomically with Windows SDK `NtCreateFile`, exclusive `FILE_CREATE`, and `OBJ_DONT_REPARSE`, rejecting reparse points throughout the path rather than checking only the final directory after creation. The directory stays open without write or delete sharing. Child files are created relative to that directory handle with `OBJ_DONT_REPARSE`, so ancestor path replacement cannot redirect them. Files use exclusive creation and sanitized names. `ntdll` is a Windows system import, not a shipped dependency.

File reads and writes use cancellation-aware overlapped I/O. Module shutdown cancels outstanding work and abandons further finalization rather than padding or flushing new data. Headers are updated after each mixed block, leaving the last committed length recoverable; shutdown is not reported as successful completion.

Regression tests in `tests/recording-tests.cpp` cover packet acceptance/rejection, fractional FPS, encoder divisors, absent composition timestamps, bounded drain failure, long-pause delayed frames, directory write exclusion, cancellation, actual sparse RF64 conversion and size fields, writer status after refused recordings, late stem-mode selection, and the bounded startup buffer, in addition to parsing, privacy buses, overlaps, and reconnect namespaces. Build and run these through the existing CMake/CTest target.

A real official OBS 32.2.2 Windows x64 frontend capture using x264 and standard MKV, with native Pion peers sending synthetic tones, produced 3,570 video frames at 30 fps (119.1 seconds). All four resulting Alice, Bob, Replacement, and Private voice WAVs measured 119.1 seconds; the 48-second OBS pause was excluded. This establishes that exercised output path, not every encoder, format, OBS version, or physical audio device.

## Build and licensing

From the repository root, with PowerShell, CMake 3.24+, Visual Studio x64 C++ tools, and a Windows SDK:

```powershell
pwsh -File scripts/build-obs-plugin.ps1 -Configuration Release
```

The script targets the SHA-256-pinned OBS 32.2.2 SDK, runs CTest unless `-SkipTests` is supplied, and checks `artifacts/PerfectComms-OBS-win-x64.zip`. `-ObsRoot` and `-ObsSource` select caller-supplied runtime and source roots instead of verified downloads. Close OBS and the game before using `-TestRuntimes`. This also downloads the pinned OBS 33.0.3 SDK and tests the extracted plugin with both versions of libobs. The script never installs the plugin.

The OBS-linked plugin is GPL-2.0-or-later under the scoped LGPL-2.1 section 3 conversion in `LICENSE-NOTICE.txt`. The rest of the Perfect Comms repository keeps its existing license.

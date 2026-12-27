---
description: "Show voice status in an OBS browser source or record separate voice files for each player."
---

# OBS and streaming

For names and voice indicators, use the [browser overlay](#voice-status-overlay). It works independently of audio capture and needs no OBS plugin.

For **audio capture**, choose one of these two options. Both are off by default and work on native Windows only.

- **[OBS Recording Integration](/obs#obs-recording-integration)**: an OBS plugin that adds a **Perfect Comms** source and saves a separate voice file per player beside every recording.
- **[OBS Compatibility Mode](/obs#obs-compatibility-mode)**: a voice-only window that OBS **Application Audio Capture** can record. No plugin needed.

## Voice status overlay

Keep the overlay URL private. It contains an access token. Remove it before sharing a scene collection or showing source properties on stream.

1. Launch Among Us on the same device as OBS. Open **Voice settings > Advanced** and turn on **Enable External Voice API**.
2. Next to **OBS browser source**, choose **Copy URL**.
3. In OBS, add a **Browser** source and paste the complete URL. Start with a width of `340` and height of `1000`.
4. Join a voice lobby. Check **Connected apps** in Advanced. A speaking player gets a green outline and a level meter. The crossed-out mic means muted. The crossed-out headphones mean deafened.

The overlay clears outside a voice session. If OBS loaded before the game started, refresh the browser source after enabling the API. After **Replace token**, copy a new URL into OBS.

Only the streamer needs the API. To show their mute or deafen icon, other players must enable **Share my mute/deafen status**. A missing icon does not prove a mic is open. For custom overlays, see the [External Voice API](/voice-status).

## OBS Recording Integration

Adds one combined **Perfect Comms** audio source to OBS and saves a separate WAV file for every player beside your recording:

```text
match.mkv
match-voices/
├─ 1-1-Maya.wav
├─ 1-2-Diego.wav
├─ 1-3-Priya.wav
└─ Private voices.wav
```

Each file holds what you heard from that player, after distance, walls and your volume settings. Your own microphone is not in the voice files; record it as its own OBS source.

Use native Windows x64 and 64-bit OBS Studio. The same plugin DLL works with OBS 32.2.2 and 33.0.3. The installation folder changed in [OBS 33](https://obsproject.com/kb/legacy-plugin-developer-info).

### Install and set up

1. Install the desktop `PerfectComms.dll` normally. Download `PerfectComms-OBS-win-x64.zip` from the same release and extract it to a temporary folder.
2. Close OBS. Choose **one** location for the plugin. Create missing folders if needed.
   - **OBS 33 or newer:** open `%ProgramData%\obs-studio` in File Explorer. Copy the extracted `plugins` folder there. The final path is `%ProgramData%\obs-studio\plugins\perfect-comms-obs\perfect-comms-obs.dll`.
   - **Portable OBS 33 or newer:** copy `plugins` into the portable OBS folder next to `bin`. Portable OBS ignores ProgramData.
   - **OBS 32, installed or portable:** copy just `perfect-comms-obs.dll` from `plugins\perfect-comms-obs` into your OBS installation's `obs-plugins\64bit` folder.
3. If upgrading to OBS 33, remove only the old `perfect-comms-obs.dll` from `obs-plugins\64bit` or `plugins\perfect-comms-obs\bin\64bit` if present. Keep the new DLL and your existing scenes. Restart OBS.
4. In **Voice settings > Audio**, enable **OBS recording integration**. Host or join an online lobby. A private lobby with just you is enough to check the connection. Under **Separate Voice Files**, choose **Per player** (default) or **Alive / dead**. Mode changes apply to the next recording.
5. In OBS **Sources**, add **Perfect Comms** once. Use **Add Existing** for other scenes. Keep its **Sync Offset** at **0 ms** in **Advanced Audio Properties**. Check for **Connected** in the game before starting a recording.
6. Turn **OBS Compatibility Mode** off and remove any Application Audio Capture of **Perfect Comms Audio**. Capture game sound with an **Application Audio Capture** of **Among Us**, not **Desktop Audio**. Typical setup: **Perfect Comms** (voice chat), **Among Us** (game sound), and your microphone.
7. Optional: in **Settings > Output** (Advanced mode), give sources their own recording tracks, for example track 1 your combined mix, 2 game, 3 microphone, 4 Perfect Comms. Assign them in **Advanced Audio Properties** and enable those tracks in Recording. These are ordinary OBS tracks, not the voice files.
8. Record to standard **MKV** or **MP4**, or **Hybrid MP4/MOV**, with automatic file splitting disabled. Custom FFmpeg output is not supported. Use a writable NTFS or ReFS location with enough free space and no junctions or symbolic links anywhere in the folder path.

### Record and edit

Use OBS **Start Recording**, **Pause/Resume**, and **Stop Recording** normally. Paused time is removed and silence is added before late joins and after a player stops speaking. After stopping, wait up to ten seconds before closing OBS or disconnecting voice.

For `match.mkv`, voice files go in `match-voices` beside it (or a numbered variant if that folder exists). Existing files are never overwritten. Files are 48 kHz stereo, 32-bit float WAV, switching to RF64 when large; your editor must support both.

- **Per player:** one file per permitted displayed identity that contributes audio. Safe aliases share their displayed identity's file. Hidden identities share **Private voices.wav**.
- **Alive / dead:** **Alive voices.wav** and **Dead voices.wav**, plus **Private voices.wav** when privacy hides a speaker's group. Absent or silent voices get no file.

To edit: import the video and every WAV at **timeline 0** without trimming leading silence. Mute or remove the combined Perfect Comms track to avoid doubled voices; keep the game and microphone tracks. Separate files avoid OBS's six-track limit.

Voice files contain the incoming audio you are allowed to hear, after player/group volume, spatial audio, voice filters, deafen, and Speaker Volume. They follow the mod's voice routing, not whether your physical speakers work, and exclude your mic and unpermitted audio. OBS faders and filters affect only the combined source.

One recording can span several matches. A player who stays connected under the same name keeps one file; leaving and rejoining or changing name starts a new file. Joining a different lobby starts new files.

### Status and recording problems

Check **Audio > OBS recording status** in the game. In the OBS source's **Properties**, click **Refresh connection and recording status** to see the latest message and recording folder. Neither side needs you to start recording to connect.

- **Perfect Comms source missing:** check the ZIP folder layout, restart 64-bit OBS, and check the OBS log for a plugin load error. The mod DLL alone does not install the plugin.
- **Legacy in OBS 33:** check the [installation folder](#install-and-set-up). The DLL goes directly inside `plugins\perfect-comms-obs`, not inside another `bin\64bit` folder.
- **Waiting for voice:** host or join an online lobby. The main menu and Freeplay do not start lobby voice.
- **Connecting to OBS** or **Waiting for OBS:** check that the Perfect Comms source exists and refresh its Properties. Run both programs on the same PC under the same Windows account.
- **Access denied:** restart both programs without **Run as administrator**. **Bridge is busy:** close the other OBS instance. **Handshake timed out:** check the plugin version and restart OBS. The plugin retries automatically.
- **Still stuck:** enable **Voice settings > Advanced > Diagnostics** before rejoining. Check the latest `BepInEx\VoiceChatDiagnostics\voicechat_*.log` and the OBS log for `[Perfect Comms]` messages. Include the exact status on both sides when reporting a problem.
- **Echo or doubled voices:** remove duplicate application/desktop capture, check source monitoring, and do not play the combined track with the voice files in your editor.
- **No named file or unexpected Private voices:** check deafen, Speaker Volume, player volumes, and the host's hearing rules. Privacy-hidden voices intentionally share one anonymous file; their identities cannot be recovered.
- **Recording error:** read the status message. Keep Sync Offset at 0, disable file splitting, use a supported output, and check free space, permissions, sparse-file support, and junctions/symbolic links. Invalid encoder timestamps, output errors, queue overflow, or a disconnect during finalization can leave incomplete files; do not treat an errored voice folder as complete. Fix the cause before recording again. Voice chat continues when recording fails.

## OBS Compatibility Mode

1. Open **Voice settings > Audio**, enable **OBS Compatibility Mode**, and join a voice lobby. A minimized **Perfect Comms Audio** window appears. Closing it only minimizes it; turning the option off removes it.
2. In OBS **Sources**, add an **Application Audio Capture** of the **Perfect Comms Audio** window. It carries voice chat only.
3. Capture game sound with a second **Application Audio Capture** of **Among Us**, and keep your microphone as its own input. Do not use **Desktop Audio** for game sound: it also contains voice chat, so every voice plays twice.

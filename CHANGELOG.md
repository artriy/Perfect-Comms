# Changelog

## Perfect Comms v4.2.0

**Perfect Comms v4.2.0 supports Android through the Starlight app.** No separate DLL download or manual installation needed.

### Android and Starlight

- Host a game or join the same voice lobby as desktop players. Proximity chat, Team Radio, and individual player volumes all work with touch controls.
- Fixed the startup crashes and connection failures that could keep Starlight players from reaching the main menu or joining voice.
- Android has its own first-time setup with optional audio tests and illustrated instructions for the mic, speaker, and radio buttons.
- Choose your microphone in setup or **Devices** when Android offers multiple inputs. Try the phone's built-in mic with a headset and check which mic Android actually uses.
- Android keeps more of each word when packets arrive in bursts or the game briefly stalls. Push to Talk reuses the mic between presses, and lowering **Mic Volume** no longer makes the noise gate cut off quiet speech.
- **Devices > Microphone test** records three seconds privately and plays it back once. Desktop keeps live monitoring and optional delayed playback.
- Starlight asks for microphone access when you test the mic or first try to speak. If you decline, you can still listen and retry later by unmuting. Cancelling a mic test while the prompt is open leaves the mic off.
- Added noise suppression, stronger noise suppression, echo cancellation, and automatic mic gain. If your phone already adjusts quiet and loud speech, you can turn off **Automatic mic gain** under **Audio**.
- **Advanced > Menu size** offers Compact, Standard, and Large without resizing the HUD. Menus fit around screen cutouts, remember each tab's scroll position while open, and distinguish vertical scrolling from sideways slider adjustments.
- The new radio icon lights up while you transmit and shows the channel you're talking on. Only a short tap changes channels. Push to Talk and Team Radio keep separate hold buttons in compact mode.

### Playing with or without voice

- **Hosts:** turn off **Host voice settings > Lobby > Require Perfect Comms** to let friends without the mod play and use game chat. New lobbies still require the mod by default. Reactor locks this setting on.
- The choice lasts between rounds. You can switch back to required once pending joins finish and everyone in the room has the mod. Changing the setting never kicks players.
- **Players:** choose **Leave voice** under **Audio** to stop both microphone capture and playback without leaving the game. **Join voice** reconnects you. Turn off **Auto-join voice** to start future games in text chat. Hosts can manage the room either way.
- Players who stick to game chat still count toward the lobby total, but they don't appear in Player Volumes or hold up voice connections. Voice conversations aren't copied into game chat.
- When the host changes, the next Perfect Comms host keeps the room's installation requirement. If a replacement host doesn't provide voice settings within 10 seconds, voice pauses and the game continues.

### Voice controls and HUD

- **HUD > Compact mode** puts mute, deafen, player volumes, voice settings, and joining or leaving voice behind one floating microphone. Drag it to move it, tap or click to open it, and tap outside to close.
- In either layout, a red crossed speaker with a gray crossed mic means deafen paused your mic. Two red icons mean you also muted your mic. Compact status text stays anchored to the launcher as the menu opens.
- **Player volumes** shows **Direct**, **Relay**, or **Connecting** beside each available voice route on desktop and Android.
- **Button opacity** adjusts idle controls from 25% to 100%. The X and Y sliders now use the full available screen area. Buttons stay put when you mute or unmute, even at the edges.
- On Android, the controls start above the joystick instead of covering the lobby's **View** and **Pet** buttons. **HUD > Move controls** lets you drag the group or tap a new position in a preview. Desktop keeps its bottom-right default.
- Mic and speaker tooltips show your current volume, state, and shortcuts without covering either button. When Team Radio is available, the mic tooltip also shows the channel and radio shortcuts.
- **Voice controls** and **Speaking bar** replace the old **Disable** switches. **On** means visible. Your saved choices carry over.
- Fixed old names and avatars lingering on the speaking bar when the game reloads the HUD.

### Menus, setup, and keyboard controls

- **Advanced > Reset personal settings > Review reset** lets you restore audio, device, shortcut, HUD, and advanced defaults. Confirm or cancel before anything changes. Reset keeps player volumes, host rules, integrations, and your current voice membership. It never unmutes or undeafens you.
- Sliders snap to the exact default when the displayed value matches it.
- The menus and compact voice button now use a white microphone logo with a cyan-to-purple waveform. Voice settings tabs pair each label with its own icon.
- Voice settings, host rules, Player Volumes, Voice Lobbies, and notifications share a darker, high-contrast design. Smaller controls leave more room for labels and descriptions. **Off** and **On** are explicit choices.
- Host settings use shorter labels and indent rules under the options they depend on. Look for **Voice Occlusion** under its new name, **Wall effect**, just below **Walls block audio**.
- Changed settings show a reset arrow. Tap or click it to restore that setting without changing the rest of your personal or host settings.
- **Player Volumes:** on desktop, use Up and Down to select a player, Left and Right to adjust volume in 5% steps, and Backspace to reset to 100%. On Android, open the mixer from **Audio > Open mixer** or the floating microphone.
- **Voice Lobbies:** listings distinguish **Mod required** from **Mod optional**. **Wrong version** now catches a different Perfect Comms release even if the voice protocol matches. On desktop, use Up and Down to choose a lobby and Enter to join.
- On Windows, the OBS controls moved from the **Streaming** group to the bottom of **Audio**, alongside the recording status.
- Tapping a moving list stops the scroll without changing the setting under your finger.

### Desktop audio

- Fixed short voice cutouts when a delayed packet arrived out of order but was still in time to play.
- Echo cancellation follows what actually comes out of your speakers, including playback delay, and readjusts when you switch outputs.
- **macOS:** fixed voice failing to start after an update or under Porting Kit. Voice no longer disconnects while you answer the microphone permission prompt.
- Updated the JSON libraries in the desktop plugin and audio helper to fix security vulnerabilities.
- **OBS 33:** copy the ZIP's `plugins` folder into `%ProgramData%\obs-studio` to install without the Legacy badge. Portable OBS and OBS 32 use [different folders](https://artriy.github.io/Perfect-Comms/obs#install-and-set-up). Existing scenes keep their Perfect Comms source.
- OBS recording status now distinguishes waiting for voice from waiting for OBS. Source Properties explain access problems, another OBS instance using the connection, and a missing response. OBS no longer takes the connection just because the plugin is installed.

### Mod integrations

API 1.3 adds `PerfectCommsApi.IsInputBlocked`. Check `PerfectCommsApi.Supports(VoiceApiCapability.InputBlocking)` before using it to skip game shortcuts while a voice menu or its closing click owns input.

The [mod compatibility guide](https://artriy.github.io/Perfect-Comms/compatibility#mod-compatibility-and-integrations) now covers role mutes, hearing effects, and private Team Radio channels in TOU-Mira and Endless Host Roles.

## Perfect Comms v4.1.13

### Fixed

- On macOS, Bluetooth headsets and other speakers could open but stay silent: you saw who was talking and heard no one. The audio helper no longer limits how much audio macOS may request per cycle, and a speaker that requests none within one second is reopened at its own sample rate with the default buffer size.
- On macOS, a speaker that stays silent after both attempts is reported as a speaker failure, so a selected device falls back to **System Default**. Previously the voice session restarted whenever someone spoke.
- The **speaker unavailable** HUD warning no longer stays on while the selected speaker is working.
- Voice chat now starts when Among Us runs through GameHub on macOS. In sandboxed Wine prefixes the audio helper unpacks into the prefix's `%LOCALAPPDATA%` instead of the game folder.
- OBS Recording Integration keeps writing the same voice files when you return to the lobby during a recording.

## Perfect Comms v4.1.12

### New

- Hosts can enable **Ghosts Hear Living During Tasks** (off by default). Living players can speak to nearby ghosts and spectators while ordinary living-to-living task voice is off. The option appears only while **Meetings/Lobby Only** or **Only Ghosts can Talk/Hear** is on, and **Ghosts Also Meeting/Lobby Only** still blocks it. Ghost hearing distance, falloff, vent privacy, and mute controls still apply. A yellow lobby notice shows when it is on, and your microphone status reads **Ghosts only** while only ghosts and spectators can hear you.
- **OBS Compatibility Mode** (Windows, off by default, **Audio > Streaming**) shows a minimized Perfect Comms Audio window, so OBS Application Audio Capture can capture voice chat separately from the game. Closing the window minimizes it; turning the option off removes it.
- **OBS Recording Integration** (Windows, off by default, **Audio > Streaming**) saves a separate voice file for each player, or one for alive and one for dead players, next to your OBS video. Install the plugin from `PerfectComms-OBS-win-x64.zip` and add the **Perfect Comms** source once; OBS Start, Stop, Pause, and Resume then control the voice files. The setting shows the bridge status with an **Open Guide** button, and the HUD warns if recording fails. [Setup guide](https://artriy.github.io/Perfect-Comms/obs#obs-recording-integration).
- Perfect Comms appears in Reactor's main-menu and in-game credits when Reactor is installed.

### Improved

- Redesigned Voice Settings: Space Grotesk text, an icon sidebar, grouped controls with inline descriptions, separate Open Mic and Push To Talk buttons, chevron option steppers, and a redrawn microphone logo. Controls use solid cyan, and shortcut hints follow your key bindings.
- Smooth mouse-wheel scrolling in Voice Settings, Host Voice Settings, Player Volumes, and Voice Lobbies. Quick wheel turns build on the current motion, and dragging a scrollbar still moves the content directly.
- First-time setup has four steps (Audio, Controls, HUD, Review) with a preview-first HUD page. You can keep your existing HUD layout, and nothing is saved until **Save & finish**.
- Host Voice Settings group related match rules into cards with inline explanations. Hidden options keep their values, and the panel scrolls for long rule lists and mod tabs.
- Player Volumes have wider names, a quiet level meter, a scrollable roster, and per-player reset buttons. Saved 0%-200% volumes are kept.
- Voice Lobbies open a scrollable list. Each lobby shows its player count, and its button says whether you can join or why not (Full, Wrong version, In game, No code, No region).
- The lobby-info editor has separate title and language fields with character counts and a fixed Save/Cancel footer.
- The Voice Settings and Host Voice Settings launchers are smaller microphone-logo tiles.
- Update notifications appear as a small bottom-right card with **View release** and **Dismiss**, and wait while another Perfect Comms panel is open.
- The microphone and speaker HUD icons are redrawn and stay smooth when scaled down.
- When Windows antivirus removes or blocks the Perfect Comms audio helper, voice now says so instead of retrying silently. The HUD shows **Antivirus blocked voice chat**, a card in the main menu or lobby walks through restoring and allowing `PerfectCommsAudio.exe` (with **Open folder**, **Retry**, and **Open guide**), and Voice Settings shows the same message with **How to fix** and **Retry** until voice starts.

### Fixed

- Speaking-bar names no longer overlap neighboring rings, and the settings preview wraps and sizes like the live HUD.
- A one-frame avatar color flicker no longer applies its color later.
- Ghost avatars finish loading hats and visors without waiting for unused skins, and multipart ghost bodies render consistently.
- Dragging a Player Volumes slider or scrollbar keeps following the mouse when the pointer leaves the list.
- Host Voice Settings stays on the selected tab when a mod adds or removes its tab while the panel is open.
- If the interface font or artwork cannot load, panels open with the game's font instead of failing.

### Compatibility

- Voice protocol 8 and host-settings schema 5: all voice participants need v4.1.12.
- Supports Windows, Linux/Proton, macOS/Wine, and Starlight Android on Among Us v19 or newer. The desktop build targets Steam Among Us `2026.9.29`.
- OBS features are available on native Windows x64 only, not on Proton, Wine, or Starlight. The OBS plugin is tested with OBS Studio 32.2.2; other OBS versions are unverified.

<details>
<summary>Technical notes</summary>

#### Ghost listening

- Ghost-only speech is sent only to authenticated ghosts and spectators, using restricted packet recipients and the existing capture cutover fences. Mod pair routes and task-voice bypasses do not extend it to living listeners. Mute, deafen, and Push To Talk take priority, and private-radio audiences are unchanged.
- Host migration revokes the opt-in until fresh host settings arrive. Unavailable or retained rosters cannot authorize ghost listeners, and settings packets from non-hosts cannot change it.

#### OBS recording

- Voice files are 48 kHz stereo float WAV (RF64 when large), aligned to the start of the video. Import every voice file at timeline zero. The combined **Perfect Comms** source, game audio, and your microphone stay separate OBS sources, and OBS source filters and the fader do not change the voice files.
- Supported outputs are standard MKV/MP4 and hybrid MP4/MOV with automatic file splitting off. The recording folder must support sparse files (NTFS or ReFS) and cannot pass through junctions or symbolic links. Unsupported setups and write failures stop the voice files with a visible status and do not end voice chat.
- Recording follows the audio you are allowed to hear, after local mute, deafen, volume, spatial, and mod filters. Concealed identities are saved as **Private voices** in both modes, and your own microphone is never exported. The **Separate Voice Files** mode applies to the next recording.
- The plugin connects to the mod over a current-user Windows named pipe, not a network port. Closing OBS returns the status to waiting; reopening it reconnects.
- Desktop sidecar protocol 18. Pion ABI 3 is unchanged.

#### Interface

- Space Grotesk ships as an embedded distance-field font (SIL Open Font License 1.1; see THIRD_PARTY_NOTICES). TextMeshPro's automatic extra bold tracking is removed.
- Pills, slider tracks, toggles, and scrollbars keep true rounded ends at every size. Long setting descriptions shrink before truncating.
- Scrolling uses a critically damped spring, so it never overshoots and feels the same at any frame rate.
- HUD icons use mipmaps and trilinear filtering.

#### Dependencies

- Starlight Android bundles SIPSorcery 10.0.17. The desktop DLL embeds System.Text.Json 10.0.14, and the native audio helper uses current Rust crates, including `parking_lot` 0.13.
- Pion WebRTC stays at v4.2.17, so desktop P2P connections behave as in v4.1.11. It is now built with Go 1.26.10, which fixes a standard-library certificate-parsing issue ([GO-2026-5037](https://pkg.go.dev/vuln/GO-2026-5037)).

</details>

## Perfect Comms v4.1.11

> [!IMPORTANT]
> Requires **Among Us v19 or newer**. Earlier versions are not supported.
> Windows players need an **x64 IL2CPP loader**; Windows x86 is no longer included.

### New

- Push To Talk and Team Radio now work while doing tasks.
- Hosts can enable **Meeting Only - Impostor Chat** for global task-phase chat between living actual impostors. Ghosts and spectators can listen; living crew and mod-added impostor voice privileges do not gain access.
- Hosts can enable **Impostors Talk Across Death** so dead actual impostors can reply in task-only impostor chat and impostor Team Radio. With it off, dead impostors can still listen. Crew ghosts and spectators stay listen-only on those channels, with normal ghost chat unchanged.
- Hosts can enable **Impostors Talk Across Death in Meetings**, directly beneath **Impostors Talk Across Death**. Both must be enabled. Living and dead actual impostors hold their radio control (default `V` on desktop or the Starlight radio button) to speak privately. Living actual impostors, all ghosts, and spectators can listen. Living crew receive neither audio nor radio indicators; crew ghosts and spectators cannot transmit.

### Improved

- Meeting caller grace now blocks other living players from speaking during the grace period. Existing ghost exemptions remain unchanged.
- Private speech and radio indicators stay within their authorized audience when channels or game phases change. Stale radio state and playback routes are cleared.
- Mod integrations keep their pair mutes, volume, and routing, including zero-volume silence.

### Fixed

- Ghosts no longer lose voice chat while haunting, even when their player object is hidden. Ghost, impostor-only, and meeting restrictions still apply.
- A meeting voice failure no longer interrupts the game transition.
- Native audio backends now use patched dependencies addressing [RUSTSEC-2026-0293](https://rustsec.org/advisories/RUSTSEC-2026-0293.html).

### Compatibility

- Supports Windows, Linux/Proton, macOS/Wine, and Starlight Android on Among Us v19 or newer. The desktop build targets Steam Among Us `2026.9.29`.
- Meeting radio works only during Meeting, independently of ordinary Team Radio and task-only impostor chat. Task and Exile rules are unchanged. Meetings otherwise retain normal speech.
- Releasing meeting radio restores ordinary speech and death separation. Mute controls and caller grace still apply. An explicit off preference survives turning the parent option off and back on.

<details>
<summary>Technical notes</summary>

#### Input and routing safeguards

- Typing, open modals, rebinding, focus loss, and physical-release quarantine still prevent unintended voice transmission.
- Audience changes discard captured speech, queued RTP, retransmission caches, and codec history before opening a wider audience. Windows capture stays muted until helper startup and the initial private audience configuration are complete.
- Only authorized clients receive radio state. Holding Team Radio does not restrict the global call in menus, lobbies, Intro, or results screens. Spectator capture and playback follow the same eligibility rules.
- Eligible private-chat listeners retain API pair-route gain and shape. Pair routes cannot grant private-channel access or bypass normal meeting death separation; host-authorized impostor meeting radio remains the explicit exception.
- Native connection behavior and Pion dependency pins are unchanged from v4.1.10.

#### Dependency advisory

- Vendored CoreAudio and PulseAudio Rust backends use `ringbuf 0.5.2` to address the memory-safety advisory linked above. Existing sample buffers and callback logging use primitive types without a panicking destructor, so those consumers do not trigger the reported fault.
- Buffer capacity, overflow behavior, sample order, and underrun silence are unchanged.

</details>

## Perfect Comms v4.1.10

Perfect Comms v4.1.10 supports the new Among Us v18 meeting player identifiers while retaining compatibility with validated pre-v18 releases.

<p align="center">
  <img src="https://raw.githubusercontent.com/artriy/Perfect-Comms/v4.1.10/assets/brand/divider.svg" alt="divider" width="900">
</p>

### Among Us v18 Compatibility

- **Meeting voice features continue to identify the correct player on both old and new Among Us releases.**
  > <sub>Among Us v18 replaced each meeting card's byte `TargetPlayerId` with an `InnerNet.PlayerId` value. Perfect Comms now resolves and caches whichever representation the running game exposes, normalizes it to the existing byte identity, and avoids a static dependency on either member. This keeps meeting speaking indicators, public-death roster updates, and identity-privacy checks available on v18 without dropping the validated pre-v18 path.</sub>

### Managed Starlight Android Build

- **Android voice now uses Starlight's approved capture surface and a managed media backend.**
  > <sub>The Starlight build records through the host `libstarlight.so` bridge, resamples supported fallback rates to 48 kHz, plays through Unity, and runs SIPSorcery WebRTC plus Concentus Opus in managed code. It ships no Android native payload, desktop DSP engine, or undeclared native dependency.</sub>

- **Starlight and desktop build against separate game and runtime contracts.**
  > <sub>The Android plugin is a dedicated `net10.0` project compiled against `AmongUs.GameLibs.Android` with `ANDROID` and `STARLIGHT`, while the existing `net6.0` desktop plugin keeps its native pc-capture and Pion media path unchanged. Exact assembly, import, resource, and dependency validation now matches the Starlight 1.6.3 host closure.</sub>

- **Cross-play verification covers both signaling and codec directions.**
  > <sub>The managed-to-Pion probe runs each offer role, sustained RTP audio in both directions, managed Concentus to desktop libopus decoding, desktop libopus to managed decoding, classic FEC, DRED-bearing packet compatibility, teardown, and peer reuse. Managed recovery also preserves fresh audio across SSRC changes, ICE restarts, queue pressure, and long packet loss.</sub>

- **Testers receive one verified managed DLL.**
  > <sub>`artifacts/PerfectCommsStarlight.dll` is the complete Starlight tester artifact. Its managed media dependencies are merged into the assembly, and the Perfect Comms license, managed dependency notices, and complete SIPSorcery terms are embedded in the DLL. No companion DLL or ZIP is required.</sub>

## Perfect Comms v4.1.9

Perfect Comms v4.1.9 restores native microphone startup from deeply nested Windows installations while preserving secure native cache isolation.

<p align="center">
  <img src="https://raw.githubusercontent.com/artriy/Perfect-Comms/v4.1.9/assets/brand/divider.svg" alt="divider" width="900">
</p>

### Reliable Windows Microphone Startup

- **Deep Windows install paths no longer prevent the native audio helper from launching.**
  > <sub>Perfect Comms now measures the complete helper path before extraction. Native Windows installs that exceed the conservative 240-character launch budget use a persistent `%LOCALAPPDATA%\PerfectComms\native` cache, while shorter installs and Wine keep their existing install-relative cache. Elevated long-path hosts with UAC enabled fail closed and must be restarted without administrator privileges rather than executing across a UAC integrity boundary. Systems with UAC disabled can use the per-user cache because no split-token boundary exists. Content-addressed bundles, process-lifetime leases, stale-bundle pruning, and hash verification still apply. Launch diagnostics now include the selected cache root, projected path lengths, and nested Windows native error codes.</sub>

## Perfect Comms v4.1.8

Perfect Comms v4.1.8 coordinates Bluetooth headset routing, keeps full-lobby voice startup from blocking Among Us networking, and removes an obsolete modded matchmaking override.

<p align="center">
  <img src="https://raw.githubusercontent.com/artriy/Perfect-Comms/v4.1.8/assets/brand/divider.svg" alt="divider" width="900">
</p>

### Coordinated Bluetooth Headset Audio

- **Windows Bluetooth headset profile changes no longer restart the audio helper.**
  > <sub>When an active microphone has one exact WASAPI hands-free speaker partner, Perfect Comms now stops the old playback stream, opens capture, then resumes the paired output after the first capture callback or a bounded timeout. Stale transitions cannot revive playback after a newer route or shutdown, and ordinary wired, USB, virtual, separate-device, macOS, and Linux routes keep their existing behavior.</sub>

- **Mute, monitoring, and speaker recovery keep one atomic audio route.**
  > <sub>Input, output, synthetic source, and stopped, warm, or transmitting capture state now cross one protocol boundary. Privacy closes before any Windows route probe, playback remains usable when an atomic update leaves its stream unchanged, and stale speaker fallback work cannot restore an older microphone policy.</sub>

### Stable Full-Lobby Voice Startup

- **Large lobbies no longer mistake slow RTC work or a short scheduling pause for a frozen audio helper.**
  > <sub>Each completed native peer operation advances a shared ten-second no-progress watchdog. The managed heartbeat counts completed unanswered PING rounds, accepts recent valid inbound control or media activity as liveness, and still stops after ten unanswered rounds. Retired Pion peers leave the live control queue immediately while their old writers finish closing in the background, so one blocked route cannot stall the remaining lobby.</sub>

- **Voice recovery no longer overlaps a retiring capture process.**
  > <sub>Both a new lobby lease and same-lobby recovery wait for the old helper cleanup to finish before launching its replacement. Control EOF closes the transmit privacy fence before stopping capture, slow Windows audio teardown receives a three-second bound, and the native eight-second process fail-safe remains outside both privacy and capture deadlines.</sub>

- **A failing audio helper no longer freezes the lobby client.**
  > <sub>Helper startup now runs outside the host coordination lock. While startup is pending, microphone commands and health queries return immediately instead of blocking the Unity update loop behind the native handshake timeout, so server heartbeats continue even when local WebRTC initialization fails.</sub>

### Standard Lobby Matchmaking

- **Perfect Comms no longer replaces Reactor's host-game request on recognized modded regions.**
  > <sub>Lobby creation now stays on the active Among Us and Reactor matchmaking path instead of sending the obsolete custom message-25 request. Perfect Comms' independent Voice Lobby publishing, browser, room-code join, and private lobby behavior remain unchanged.</sub>

## Perfect Comms v4.1.7

> [!IMPORTANT]
> **TOU-Mira compatibility:** TOU-Mira v1.7.0 and later require Perfect Comms v4.1.7 or newer. Perfect Comms v4.1.6 and earlier support TOU-Mira only through v1.6.3.

Perfect Comms v4.1.7 makes busy conversations clearer and more natural, fixes the public Voice Lobby browser, expands modded Team Radio support, and improves desktop installation and CrossOver reliability.

<p align="center">
  <img src="https://raw.githubusercontent.com/artriy/Perfect-Comms/v4.1.7/assets/brand/divider.svg" alt="divider" width="900">
</p>

### Safer Voice Controls While Typing

- **Mute and Deafen now use Right Alt and Right Control.**
  > <sub>A one-time migration replaces every previous Mute and Deafen binding with the BetterCrewLink-style defaults, including customized or unbound values. The migration does not run again after players rebind either action.</sub>

- **Players can choose exactly which voice controls remain available in chat.**
  > <sub>Allow Keybinds While Chat Is Open still enables every binding, while the new Choose Chat Keybinds editor provides a persistent checkbox for each individual control when the global option is off. Right Alt, Right Control, and mouse buttons MB4–MB7 start enabled; rebinding recalculates that binding's recommended default without overwriting later manual choices.</sub>

- **Typing and modal screens cannot leak delayed voice input.**
  > <sub>Shared chat, rebinding, Perfect Comms panels, minigames, the Friends List, focus loss, and the Voice Lobby editor now use one input policy. Blocked holds and modifier chords require a physical release before they can activate again.</sub>

### Important: Desktop Installation Change

- **Desktop releases are now safer, self-contained DLL downloads.**
  > <sub>Perfect Comms no longer bundles or overwrites BepInEx. Players using a mod or modpack keep the exact BepInEx installation it provides or requires and place `PerfectComms.dll` in the existing `BepInEx/plugins` folder, avoiding clashes with customized loaders, runtimes, patchers, and configuration.</sub>

- **Fresh installations get BepInEx directly from its official build page.**
  > <sub>Players without an existing mod installation download the matching x86 or x64 BepInEx 6 Unity IL2CPP build from the official BepInEx build service, run its first-time setup, and then add `PerfectComms.dll`. Release automation no longer downloads or republishes third-party BepInEx files.</sub>

### Clearer, More Natural Conversations

- **Busy meetings are easier to follow.**
  > <sub>Natural meeting and end-game voices receive subtle, stable stereo positions instead of occupying the same point in the center. Meeting Spatial Audio offers Off, Low, and Full modes; Low is the default, Radio remains centered, and voices remain audible in both ears.</sub>

- **One unusually loud microphone no longer affects every simultaneous speaker.**
  > <sub>Each participant now receives independent, noise-aware loudness control before user volume, proximity, panning, and effects. Loud laughter, excitement, and shouting are protected from unnecessary double attenuation, while a linked-stereo limiter safely catches rare overlapping peaks without shifting the stereo image.</sub>

- **Soft voices come through more naturally.**
  > <sub>Mic Volume now changes only the transmitted level, not whether speech is detected. The optional gentle Noise Gate defaults off to preserve whispers, breaths, and soft word endings, while the existing High and Very High WebRTC noise-suppression choices remain unchanged.</sub>

- **Brief connection problems sound less disruptive.**
  > <sub>The receiver recovers missing audio in chronological order using the best voice information available before synthetic concealment. It also begins from a fresh bounded tail after a stall, adapts latency more safely between talkspurts, and prevents overloaded receive work from starving the next playback round.</sub>

- **Play Again keeps voice uninterrupted from results to the lobby.**
  > <sub>Returning to the same confirmed room retains its authenticated voice policy instead of briefly hard-muting remote players. Real disconnects, different lobbies, and reusing the same room code after disconnect still begin a safely reset voice session.</sub>

- **Muffled and fading voices sound more intentional.**
  > <sub>Listener muffle now uses a clearer, stronger low-pass profile while remaining independent from Radio, Ghost, Wall, or natural voice processing, so it never replaces the selected route or adds wall reverb. TOU-Mira blindness, flash, and Mass Hysteria effects are task-only; sight obstruction remains independent from the optional tone change. Soft Fade reduces volume without unnecessarily changing the speaker's tone.</sub>

- **Ghosts hear nearby living players through walls.**
  > <sub>Dead listeners keep the same configured task-phase hearing radius, including vision-radius limits and falloff, while ignoring vision linecasts, wall obstruction, and closed-door occlusion. Living players keep the host's existing sight and wall rules.</sub>

- **Closed doors block nearby voice only when players are actually separated by them.**
  > <sub>Door occlusion now intersects the player-to-player path with each closed door's authored finite barrier instead of approximating the door as a circle around its center. Players standing together on one side no longer cut each other out, crossings near the real ends are handled correctly, and opening or closing a door invalidates stale occlusion results.</sub>

### Fixed Voice Lobby Browser

- **The public Voice Lobby browser works again.**
  > <sub>Perfect Comms lobbies now appear and update correctly, so players can find and join hosted rooms from the browser again.</sub>

### Expanded Mod and Team Radio Support

- **Role mods can add private Team Radio without rebuilding Perfect Comms controls or transport.**
  > <sub>Registered radio groups use the existing selector, labels, desktop and Android controls, Push To Talk capture gate, and synchronized radio state. Matching living members receive the radio route, while non-members remain muted before broader voice rules can expose the channel.</sub>

- **TOU-Mira now owns its Perfect Comms integration end to end.**
  > <sub>TOU-Mira registers its role rules, private radio memberships, persistent host settings, overlay privacy, animated colors, and listener effects through the public API. Perfect Comms no longer carries a TOU-specific role model, reflection resolver, duplicate settings tab, or compatibility fallback. Jailor buttons, permissions, lifecycle state, and RPCs remain in TOU-Mira, so removing Perfect Comms skips only the optional voice integration.</sub>

- **Registered host options survive restarts, and sight restrictions no longer imply muffled audio.**
  > <sub>Bool, enum, and stepped-number options persist in the global BepInEx configuration while lobby snapshots remain temporary host overrides. API 1.2 separates `SightObscured` from the listener muffle effect, allowing mods such as Eclipsal and Grenadier to restrict sight-based hearing without changing voice tone.</sub>

### Reliable CrossOver Audio Startup

- **CrossOver on macOS now starts voice audio without opening an interactive Terminal.**
  > <sub>The managed launcher restores the embedded helper's executable mode, removes quarantine when necessary, and starts the signed app through hidden LaunchServices. The app broker validates and supervises the real audio helper while preserving private authentication and cancellation; Linux Wine and Proton retain their existing native helper flow.</sub>

### Developer API Package

- **Mod integrations can compile against `PerfectComms.Api` without redistributing the runtime plugin.**
  > <sub>The reference-only `4.1.7.1` NuGet revision contains the `net6.0` compiler assembly and XML documentation without runtime, native, content, or build assets. Release gates compile a real package consumer and ensure `PerfectComms.dll` is not copied into its output, while tagged releases publish through short-lived NuGet.org credentials.</sub>

## Perfect Comms v4.1.6

> [!IMPORTANT]
> **TOU-Mira compatibility:** Perfect Comms v4.1.6 and earlier support TOU-Mira only through v1.6.3. TOU-Mira v1.7.0 and later require Perfect Comms v4.1.7 or newer.

Perfect Comms v4.1.6 keeps living speaking avatars intact on the results screen and lets voice HUD elements reach their selected safe-screen edges without invisible padding.

<p align="center">
  <img src="https://raw.githubusercontent.com/artriy/Perfect-Comms/v4.1.6/assets/brand/divider.svg" alt="divider" width="900">
</p>

### Reliable Results-Screen Avatars

- **Living speaking avatars keep their bodies on the results screen.**
  > <sub>When the gameplay scene releases its live player objects, the results HUD rebuilds both living and ghost body artwork from the cached outfit instead of leaving surviving players as cosmetics-only or empty rings.</sub>

### Edge-to-Edge HUD Placement

- **Voice controls and speaking-bar content now reach their selected safe-screen edge.**
  > <sub>Desktop controls no longer reserve an extra viewport margin or clamp against transparent PNG canvas space. Speaking-bar avatars, rings, and names own the edge instead of the backdrop's decorative padding, and the overlay camera follows the main camera's viewport and aspect.</sub>

## Perfect Comms v4.1.5

Perfect Comms v4.1.5 keeps P2P voice fresh through stalls and packet loss, makes ICE and signaling recovery bounded and explicit, adapts reliably to a persistently weak path, improves transport diagnostics, and makes living and ghost speaking avatars match Among Us cosmetics more faithfully.

<p align="center">
  <img src="https://raw.githubusercontent.com/artriy/Perfect-Comms/v4.1.5/assets/brand/divider.svg" alt="divider" width="900">
</p>

### More Resilient P2P Voice

- **Direct voice now stays current when a connection stalls or loses packets.**
  > <sub>Each peer retains only a bounded tail of fresh outbound speech, preserves the real RTP timeline across local capture gaps, and absorbs larger receive bursts without allowing playback delay to grow without bound. Bounded audio NACK, Opus FEC/DRED/PLC recovery, faster feedback, and congestion-aware bitrate changes improve recovery on lossy or bandwidth-limited Wi-Fi and mobile links.</sub>

- **A persistently weak route now influences quality without making one transient report penalize the lobby.**
  > <sub>In larger rooms, the shared encoder still ignores one isolated bad sample, but repeated fresh evidence qualifies a single impaired path so sustained loss or bandwidth pressure receives protection. Degradation remains prompt, while recovery requires consecutive healthy windows to prevent bitrate and packet-loss protection from oscillating.</sub>

### Stable, Bounded Connection Recovery

- **ICE recovery is explicit and stable when network paths change.**
  > <sub>Generation-fenced ICE restarts preserve current peer state, direct UDP uses a bounded socket mux, and direct ICE-TCP remains available when UDP is restricted. Automatic candidate renomination is intentionally disabled: Perfect Comms does not automatically switch a live connection between direct and relay paths, and TURN credentials and relay selection policy remain unchanged.</sub>

- **Signaling recovery stays bounded under repeated failures.**
  > <sub>Per-peer SDP, ICE-candidate, and restart work is generation-fenced, coalesced, and capped so current operations supersede stale work. Explicit acknowledgements and bounded recovery windows prevent a stalled helper or signaling backlog from accumulating obsolete work indefinitely.</sub>

- **Results-to-lobby voice no longer dips when Among Us briefly clears the lobby id.**
  > <sub>The already-authenticated EndGame session is retained across the short same-lobby GameId gap instead of publishing a one-frame deaf mixer state. Explicit disconnects, new lobby ids, and every non-EndGame missing-id state still fail closed.</sub>

- **Healthy desktop microphone capture no longer receives a needless watchdog restart after startup.**
  > <sub>The helper's generation-matched first native capture callback now proves the active capture attempt, so its continuing level cadence is counted immediately instead of being misclassified as three empty health windows.</sub>

### More Faithful Speaking Avatars

- **Ghost speakers now use the game's complete ghost body and cosmetic geometry.**
  > <sub>Publicly known deaths switch the speaking avatar to Among Us' ghost artwork at the correct scale, preserve layered hats and visors, and cache one stable post-death pose so an animated cosmetic cannot jump when a fading voice slot reappears. Hidden task-phase deaths remain private.</sub>

- **Living cosmetics preserve their intended depth and facing-specific artwork.**
  > <sub>Back cosmetic layers remain behind the body, while asymmetric hats, skins, and visors use their dedicated left-facing idle art instead of mirroring the right-facing frame. Speaking avatars remain static rather than replaying world movement animations.</sub>


### Better Voice Diagnostics

- **Transport problems are easier to separate from capture and playback stalls.**
  > <sub>Diagnostics now report selected path and protocol details, candidate-pair changes, signaling and media queue pressure, superseded or stale RTP, write timeouts and RTP send errors, local media gaps, receive loss and reordering, and latency catch-up activity.</sub>

## Perfect Comms v4.1.4

Perfect Comms v4.1.4 makes Push To Talk respond instantly and remain reliable through results-to-lobby transitions, adds Push to Mute, makes chat keybind blocking and connection status optional, expands first-time setup, and prevents stale task-role muffling during meetings.

<p align="center">
  <img src="https://raw.githubusercontent.com/artriy/Perfect-Comms/v4.1.4/assets/brand/divider.svg" alt="divider" width="900">
</p>

### Faster, More Reliable Talk Controls

- **Push To Talk no longer reopens the microphone on every press.**
  > <sub>While connected in Push To Talk mode, Perfect Comms keeps capture ready but discards microphone samples before encoding or transmission until the key is held. Pressing the key opens the native transmit gate immediately; changing devices, permissions, or a failed capture still uses the existing recovery path.</sub>

- **Push To Talk now stays held between the results screen and the lobby.**
  > <sub>Continuous EndGame-to-lobby scene changes no longer masquerade as privacy boundaries and close the transmit gate while its key is still down. Chat, settings panels, rebinding, focus loss, leaving the lobby, and joining a new voice session still require a fresh press before transmission can resume.</sub>

- **Chat keybind blocking is now optional.**
  > <sub>Perfect Comms still blocks all desktop voice shortcuts while chat is open by default. Enable Allow Keybinds In Chat in first-time setup's Choose How You Talk step or Allow Keybinds While Chat Is Open in Voice Settings > Keybinds to keep them active while typing; settings panels, rebinding, focus loss, and voice-session boundaries remain fail-closed.</sub>

- **A new Push To Mute shortcut provides momentary microphone muting.**
  > <sub>Assign the unbound Push To Mute key in first-time setup or Voice Settings. The microphone stays muted while the shortcut is held, then returns to its prior mute state when released.</sub>

### Cleaner Status and First-Time Setup

- **Routine connection progress now stays in the lobby and can be hidden.**
  > <sub>Starting, syncing, and player-count progress appears only while assembling the lobby session. With Voice Connection Status enabled, retrying-audio status remains visible during active games, meetings, and other phases; disabling it hides both routine progress and retry status, while separate unavailable-device warnings remain available.</sub>

- **First-time setup now includes every optional voice HUD visibility choice.**
  > <sub>The guided HUD step can hide the voice controls, lobby connection status, speaking bar, or meeting speaking overlay before the first save. Compact switches keep every label readable, and the live preview stays between those choices and the navigation footer. The miniature preview preserves the live HUD's row and column topology while scaling it to the setup card, so Top Middle's 15-player layout remains two balanced rows. Hiding the speaking bar also hides its layout picker and preview until the bar is shown again.</sub>

### Clear Meeting Audio

- **Eclipsal and Grenadier muffling now ends when a meeting begins.**
  > <sub>The built-in blind/flash hearing effect is limited to the task world, so a Town of Us modifier retained during a meeting, exile, intro, or lobby transition can no longer keep every incoming voice muffled. Explicit phase-aware listener filters registered by other mods remain available in meetings.</sub>

## Perfect Comms v4.1.3

Perfect Comms v4.1.3 makes voice recovery more reliable, prevents stalled connection messages from lingering, adds independent controls for optional voice HUD elements, and keeps settings consistent across multiple Among Us installations.

<p align="center">
  <img src="https://raw.githubusercontent.com/artriy/Perfect-Comms/v4.1.3/assets/brand/divider.svg" alt="divider" width="900">
</p>

### More Reliable Voice Connections

- **Repeated reconnects can no longer bury a player's live connection behind stale work.**
  > <sub>The native voice helper now keeps only the newest generation of peer, SDP, restart, and ICE-candidate work for each player, with bounded candidate storage and explicit applied-operation acknowledgements. If a current operation does not complete promptly, only that client restarts its helper; a confirmed total mesh collapse can no longer defer global recovery forever. Direct peer-to-peer and TURN relay selection are unchanged.</sub>

- **An unreachable player no longer leaves the connecting message onscreen forever.**
  > <sub>The compact voice HUD gives the current lobby up to 30 seconds to connect, then clears a stalled player-count message while voice recovery continues in the background. A changed lobby roster or a later connection regression starts a fresh bounded status window.</sub>

### More Flexible Voice HUD

- **Voice controls and the speaking bar can now be hidden independently.**
  > <sub>The voice settings now include separate switches for hiding the microphone, speaker, deafen, and mobile radio controls or hiding the all-players speaking bar. The role-critical Jailor unmute button remains available; disabling either optional HUD feature hides only its related layout and appearance options.</sub>

### Shared Settings Across Installations

- **Perfect Comms settings now follow you across Among Us installations.**
  > <sub>Perfect Comms stores one user-wide configuration in the game's persistent data folder instead of each installation's BepInEx folder. The first launch migrates the current installation's settings without deleting the old file, and simultaneous clients merge changed settings through locked, atomic writes so unrelated preferences are not overwritten.</sub>

## Perfect Comms v4.1.2

Perfect Comms v4.1.2 rebuilds desktop capture and playback for more dependable device handling and clearer voice. Microphone stalls now preserve the correct timeline, damaged playback fades or recovers at safe boundaries, and one unstable connection can no longer reduce voice quality for an otherwise healthy lobby.

<p align="center">
  <img src="https://raw.githubusercontent.com/artriy/Perfect-Comms/v4.1.2/assets/brand/divider.svg" alt="divider" width="900">
</p>

### Rebuilt Desktop Audio

- **Desktop audio now runs through Mozilla Cubeb.**
  > <sub>Perfect Comms now uses the same mature audio layer used by major desktop applications. Windows uses WASAPI with a WinMM fallback, macOS uses AudioUnit, and Linux uses PulseAudio or PipeWire with an ALSA fallback. Capture and playback remain low-latency while following each platform's native audio system more consistently.</sub>

- **Microphone and speaker selection is more reliable.**
  > <sub>Perfect Comms now tracks stable device identities, correctly distinguishes devices with duplicate names, confirms that playback has actually started before reporting it ready, and can safely fall back to the default speaker when a selected output is no longer available.</sub>

- **Audio tests use the same native path as live voice.**
  > <sub>Microphone monitoring and speaker tests now follow the selected native capture and playback routes. Device changes discard stale test audio, re-prime cleanly, and report clearer reasons when an output is unavailable, busy, denied by the system, or unable to start.</sub>

### Clearer, More Stable Voice

- **Microphone stalls no longer splice unrelated audio together.**
  > <sub>When capture briefly falls behind, Perfect Comms preserves the missing time instead of joining nonadjacent microphone samples. Short gaps become correctly timed concealed silence, while longer interruptions reset safely before live speech resumes. The same timing protection is used on desktop and Android.</sub>

- **Playback interruptions recover without harsh audio jumps.**
  > <sub>Short dropouts, decoder recovery, voice-effect changes, and stream restarts now fade or crossfade over safe boundaries instead of producing abrupt waveform discontinuities. Filter and reverb transitions also finish smoothly when a voice becomes silent.</sub>

- **A full speaker buffer now fails safely.**
  > <sub>If the output buffer fills, Perfect Comms discards the new overflowing block instead of deleting audio that was already queued. Playback receives a discontinuity marker, clears stale data, and re-primes rather than replaying delayed audio or producing static.</sub>

- **One damaged connection no longer lowers quality for everyone.**
  > <sub>Send-quality adaptation now ignores a single isolated bad route when the rest of the lobby is healthy. Multiple genuinely degraded connections still reduce bitrate and increase packet-loss protection when needed.</sub>

### Diagnostics and Validation

- **Voice diagnostics can identify the failing audio stage.**
  > <sub>Diagnostic sessions now report capture timing, dropped samples, microphone clipping, DSP status, Opus gap recovery, packet loss, jitter-buffer recovery, output overflow, callback health, and the actual native devices and backends in use.</sub>

- **Native helper packaging is more strongly verified.**
  > <sub>Release checks now validate the Cubeb backend, protocol contract, architecture, bundled runtime libraries, and companion Pion transport for Windows 32-bit and 64-bit, Linux, and Intel and Apple Silicon Macs. Stale helpers from the retired desktop audio engine are rejected before launch.</sub>

## Perfect Comms v4.1.1

Perfect Comms v4.1.1 makes voice connections easier to understand and more flexible across different networks. A new live status shows exactly what voice is waiting for, while the rebuilt cross-platform connection engine adds more relay options and stronger handling for busy lobbies.

<p align="center">
  <img src="https://raw.githubusercontent.com/artriy/Perfect-Comms/v4.1.1/assets/brand/divider.svg" alt="divider" width="900">
</p>

### Know When Voice Is Ready

- **See exactly what voice is waiting for.**
  > <sub>The compact voice HUD now shows whether audio is starting, the lobby session is syncing, how many players are connected, or Perfect Comms is retrying after an audio failure. The message disappears once voice is ready and remains stable through brief scene transitions.</sub>

### Stronger Cross-Platform Connections

- **The peer-to-peer connection engine has been rebuilt.**
  > <sub>Windows, Steam Proton and Linux, CrossOver on Intel and Apple Silicon Macs, and Android now use Pion WebRTC for voice connections. Direct peer-to-peer voice remains preferred, while existing proximity effects, controls, and audio processing remain unchanged.</sub>

- **More ways through restrictive networks.**
  > <sub>Automatic and custom relay fallback can now use TURN over UDP or TCP, including secure TLS and DTLS options. This gives voice more connection routes to try when a firewall, VPN, or network blocks ordinary UDP.</sub>

- **Busy lobbies and reconnects are better protected.**
  > <sub>The connection layer has been hardened for several players joining together, connection restarts, network-path changes, and players leaving or rejoining without needlessly disturbing healthy voice links.</sub>

### Maintenance and Validation

- **Broader connection and release checks.**
  > <sub>Automated coverage now exercises direct voice, live relay fallback, repeated connection restarts, mixed 32-bit and 64-bit helpers, platform packaging, and a complete ten-player voice mesh.</sub>

## Perfect Comms v4.1.0

Perfect Comms v4.1.0 makes the new v4 voice engine far more dependable. Steam Proton voice now starts properly, connections repair themselves when networks change, voice remains active between matches, and a new microphone playback test lets you hear how you sound before playing. This release also adds stronger optional noise cleanup, more stable HUD behavior, and completed support for compatible mods.

<p align="center">
  <img src="https://raw.githubusercontent.com/artriy/Perfect-Comms/v4.1.0/assets/brand/divider.svg" alt="divider" width="900">
</p>

### Voice That Starts, Stays Connected, and Recovers

- **Steam Proton voice startup is fixed.**
  > <sub>Fixed the Linux helper failure that left players seeing “Voice unavailable, retrying audio helper” while voice remained stuck on “Connecting.” Perfect Comms now verifies that the helper actually launched and can use an alternate safe location when either the Steam library or temporary folder blocks execution.</sub>

- **Voice follows VPN and network changes automatically.**
  > <sub>When a VPN connects, a network adapter changes, or a route stops working, Perfect Comms refreshes only the affected player connection and gathers a fresh direct-first path. Relay candidates remain available as fallback, so healthy connections stay peer-to-peer without requiring a manual relay mode.</sub>

- **The results-to-lobby audio cut is fixed.**
  > <sub>Voice connections now remain active while Among Us briefly rebuilds the player list after the results screen, preventing the short dropout that could happen when returning to the lobby.</sub>

- **Push To Talk now works on the results screen.**
  > <sub>Holding and releasing your Push To Talk key updates the microphone normally after a match ends instead of leaving it silent or stuck in its previous state.</sub>

### Hear and Improve Your Microphone

- **Hear your microphone before you play.**
  > <sub>The Devices page now includes a Hear Your Microphone test that plays the selected microphone through your current output. It follows microphone, speaker, and volume changes without changing your mute setting. Headphones are recommended to prevent feedback.</sub>

- **Optional one-second delayed playback.**
  > <sub>Turn on Delayed Playback to speak first and hear the result one second later. It is off by default, remains synchronized during longer tests, and clears old audio when the device or delay mode changes. The test stops automatically when you leave Devices or close settings.</sub>

- **Stronger noise suppression for difficult rooms.**
  > <sub>Desktop players can enable a stronger WebRTC noise-suppression level for louder fans, keyboards, and background noise. It is optional, off by default, and may make very quiet speech sound less natural.</sub>

### Smoother Voice and HUD Behavior

- **The speaking bar remains complete and current.**
  > <sub>Cached avatars, names, and silent-player slots remain visible when the results scene removes live player objects, keeping Show All Players stable. Deaths revealed during meetings also update promptly to the correct ghost appearance.</sub>

- **Native audio helpers are more dependable across desktop systems.**
  > <sub>Helper retries, reconnects, cancellation, and shutdown cleanup are more reliable, reducing stuck helper processes after failed launches. CrossOver preserves the signed macOS helper on Intel and Apple Silicon, while Windows selects the correct 32-bit or 64-bit components, including on Windows-on-ARM systems running the game through emulation.</sub>

### Mod Support and Maintenance

- **Completed Mod Integration API 1.1 support.**
  > <sub>Compatible mods can add custom voice channels, listener-specific routing and mutes, alternate listening positions, synchronized host options, and privacy-safe overlays without maintaining their own Perfect Comms fork.</sub>

- **Bundled components and release checks are up to date.**
  > <sub>The libraries behind networking, audio, Voice Lobbies, and the embedded .NET runtime have been refreshed. Expanded checks now guard the correct components and architecture for every supported platform.</sub>

- **The player and modding guides have been refreshed.**
  > <sub>Installation, controls, host settings, player help, and Mod Integration API documentation now match the v4 engine and its current options.</sub>

## Perfect Comms v4.0.0

<p align="center">
  <img src="https://raw.githubusercontent.com/artriy/Perfect-Comms/main/assets/brand/major-divider.gif" alt="Perfect Comms" width="900">
</p>

> **Experimental voice engine:** v4.0.0 introduces a new voice engine that is still experimental. If you experience issues, return to v3.2.3 while they are investigated.

Perfect Comms v4.0.0 is the biggest update in the mod’s history. Voice chat has
been rebuilt from the inside out. The difference for players is simple: easier
setup, smoother sound, stronger connections, better platform support, and far
more control over how voice looks and feels.

<p align="center">
  <img src="https://raw.githubusercontent.com/artriy/Perfect-Comms/v4.0.0/assets/brand/divider.svg" alt="divider" width="900">
</p>

### The New Voice Experience

- **Voice chat rebuilt for more systems.**
  > <sub>Perfect Comms now ships with its own voice engine for microphone capture, playback, sound processing, proximity effects, and player connections. It supports 32-bit and 64-bit Windows along with the host environments used by Wine, Proton, and CrossOver. Android receives its own dedicated voice engine. Everything is included with the mod. There is no separate voice application to install or keep open.</sub>

- **BetterCrewLink is no longer the voice backend.**
  > <sub>Perfect Comms v4 no longer sends voice through BetterCrewLink (BCL). Voice is now handled by the new Perfect Comms engine instead.</sub>

- **Connections that repair themselves.**
  > <sub>Voice now recovers automatically from lost connection messages, interrupted handshakes, temporary network failures, player reconnects, voice-engine restarts, and connections that get stuck halfway. Direct connections are still preferred, but Perfect Comms can automatically switch only the affected player to a relay when a direct route cannot be established.</sub>

- **No more manual NAT or Wine switches.**
  > <sub>The old Nat Fix and WineForceRelay options have been removed. Perfect Comms now tries the best direct connection first and falls back automatically when necessary, including on Wine, Proton, and CrossOver. Players no longer need to guess which network setting might make voice work.</sub>

- **Smoother sound on unstable connections.**
  > <sub>Voice buffering now adapts separately for every player, adding protection when someone’s connection becomes unstable and relaxing again when it improves. Playback timing, audio queues, and device clocks were also hardened to prevent choppy speech, growing delay, repeated frames, and audio that slowly falls out of sync.</sub>

- **All the immersive effects are still here.**
  > <sub>Distance, stereo positioning, walls, vision, radio voices, muffling, and ghost reverb have all been carried into the new engine. Echo cancellation and noise suppression now run closer to the actual audio devices where supported, with automatic timing adjustments and graceful fallback if an optional component is unavailable.</sub>

- **A proper Android experience.**
  > <sub>Android voice now uses its own native engine and touch-first HUD. Hold the microphone button to speak in Push To Talk mode. Tap Team Radio to cycle between eligible channels, or hold it to transmit. Desktop-only keybind and speaker-device settings stay hidden where they do not apply.</sub>

### Easier From the First Launch

- **A guided five-step setup.**
  > <sub>New players are welcomed with a guided Welcome, Audio, Controls, HUD, and Review flow. Choose and test your microphone and speaker, watch a live microphone meter, play an output test, select Open Mic or Push To Talk, configure important controls, and preview a complete HUD before saving everything together.</sub>

- **Every setting now explains itself.**
  > <sub>Settings, keybinds, host rules, and options added by compatible mods now have a small help button beside them. Hover it to see a clear explanation of what the option changes and whether it affects only you or the whole lobby. Device and selector rows can also reveal their complete current value, so long names are no longer left unexplained or cut off.</sub>

- **Audio devices that behave predictably.**
  > <sub>Microphones and speakers now use stable device identities instead of relying only on their position in a list. Perfect Comms can distinguish devices with identical names, follow changes to the system default, remember a temporarily disconnected device, and recover after unplugging a microphone, reconnecting Bluetooth audio, or switching devices quickly.</sub>

- **Settings designed for real screens.**
  > <sub>The settings menu has clearer sections, improved scrolling, friendlier slider targets, full-width device selection, and better behavior on smaller resolutions. Temporary previews and troubleshooting options turn themselves off when appropriate instead of becoming permanent accidental settings.</sub>

### Make Voice Look and Sound Like Yours

- **A completely customizable speaking bar.**
  > <sub>Choose from ten ready-made HUD presets or create a manual layout. Position the bar anywhere, arrange players horizontally or vertically, choose avatar direction and name placement, use single or wrapped side lanes, scale everything from 50% to 225%, and add or remove the backdrop. Show All Players can keep a stable slot for everyone instead of displaying only active speakers.</sub>

- **A simulated 15-player live preview.**
  > <sub>The HUD editor can move aside and reveal a simulated 15-player lobby preview while you make changes. It includes sample living players, ghosts, names, colors, and animated speaking activity, and responds immediately to layout changes. The simulation automatically closes when you leave the HUD editor, close settings, or restart the game.</sub>

- **Separate living and dead voice mixes.**
  > <sub>Two optional hold controls let you emphasize living players or dead players whenever you need to. Each control has independent living and dead volume levels from None to 200%. Release the control to return to the normal mix; holding both at once remains neutral.</sub>

- **More flexible controls.**
  > <sub>Every voice action can use keyboard keys, mouse buttons, exact left/right modifiers, or key combinations. The main defaults are `Shift+M` for mute, `Shift+N` for deafen, `Shift+B` for player volumes, `C` for Push To Talk, `V` for Team Radio, and `F7` to rebuild your local voice connection if audio becomes stuck.</sub>

- **A persistent mute and deafen reminder.**
  > <sub>An optional small HUD reminder stays visible whenever your microphone is muted or voice is deafened, making your current voice state obvious at a glance.</sub>

### Safer, Smarter, and Easier to Install

- **Hidden identities stay hidden.**
  > <sub>The speaking bar, meeting speaking glow, player-volume menu, and compatible mod overlays now respect disguises, concealment, blindness, and identity-changing roles. Appearance changes during speech are handled safely, and uncertain identity states hide information instead of briefly exposing the wrong player.</sub>

- **Better meeting and ghost visuals.**
  > <sub>Meeting speaking indicators follow the same privacy rules as the rest of the voice HUD. Fixed player slots remain stable through meeting transitions, and dead players now use the game’s proper ghost artwork instead of appearing as living crewmates.</sub>

- **The correct installer for every Windows store.**
  > <sub>Steam and itch.io players use `PerfectComms+dependencies-win-x86-steam-itch.zip`. Epic Games Store and Microsoft Store players use `PerfectComms+dependencies-win-x64-epic-msstore.zip`. Both include the matching BepInEx installation and Perfect Comms. `PerfectComms.dll` and `PerfectCommsAndroid.dll` remain available for existing installations.</sub>

## Perfect Comms v3.2.3

Perfect Comms v3.2.3 fixes a crash where players on CrossOver or Wine could take the whole lobby down when they joined, stops hitchy or weak-machine players from sounding choppy to everyone, and gives push-to-talk its own mic color.

<p align="center">
  <img src="https://raw.githubusercontent.com/artriy/Perfect-Comms/v3.2.3/assets/brand/divider.svg" alt="divider" width="900">
</p>

### What's Changed

- **CrossOver / Wine players no longer crash the lobby on join.**
  > <sub>Players running Among Us through CrossOver or Wine/Proton could freeze on their voice connection the moment they joined and take everyone else down with them. Voice now waits to sync the host's settings before it connects, instead of jumping onto a local default that could hang. As part of this fix the Interstellar voice backend is temporarily disabled, so everyone uses BetterCrewLink for now.</sub>

- **Choppy, cutting voice from stuttering players is smoothed out.**
  > <sub>When a player's machine hitches (a weak PC, or running under CrossOver/Wine), their voice arrived in bursts and sounded choppy or cut out for everyone listening. The receive buffer now deepens automatically just for that player while they're stuttering, so they come through clean again. It costs nothing for players on steady connections, and the extra buffering drains back on its own as soon as they recover.</sub>

- **Push-to-talk has its own mic color.**
  > <sub>In push-to-talk mode the mic button now shows cyan when it's armed and white while you're actually transmitting, so you can tell at a glance whether you're being heard. Mute still overrides with its usual color.</sub>

- **Mute and deafen now use Shift by default, and you can bind key combos.**
  > <sub>The default keys for muting your mic and toggling your speaker are now Shift+M and Shift+N (they were M and N), so you're less likely to hit them by accident. If you were still on the old defaults you'll be moved over once; custom keybinds are left alone. You can now also rebind any voice key to a combo, like Shift, Ctrl, or Alt plus a key, or back to a single key, in the voice settings.</sub>

## Perfect Comms v3.2.2

Perfect Comms v3.2.2 makes voice smoother and more responsive on shaky connections, fixes the framerate drop in the new Unity Audio mode, and adds a meeting grace period that gives the caller the floor.

<p align="center">
  <img src="https://raw.githubusercontent.com/artriy/Perfect-Comms/v3.2.2/assets/brand/divider.svg" alt="divider" width="900">
</p>

### What's Changed

- **Meeting grace period (new).**
  > <sub>A new host option in the renamed "Meeting & Voice" settings tab. When a meeting or report starts, everyone except the player who called it is briefly muted for a configurable 0 to 15 seconds, so the caller is heard first instead of everyone talking over each other. Set it to 0 to keep the old behavior.</sub>

- **Unity Audio mode no longer tanks your framerate.**
  > <sub>The Unity Audio compatibility mode added in 3.2.1 could drop the game to a near slideshow while you talked. Microphone encoding now runs off the render thread with its per-frame work capped, so framerate stays smooth in Unity Audio mode.</sub>

- **Smoother voice on poor connections.**
  > <sub>Voice now adapts to your link with up to 300ms of jitter buffering on both the sending and receiving sides, so audio holds together through packet loss, lag spikes, and bursty connections instead of breaking up.</sub>

- **More responsive voice.**
  > <sub>The send timing was tightened so voice goes out with less delay (around 20ms down to 5ms in steady state), making conversations feel snappier.</sub>

- **Voice reliability and audio fixes.**
  > <sub>A round of voice-engine fixes: a send-timing race, thread-safe muting, more accurate packet-loss recovery, audio memory-leak cleanup, and corrected meeting-mute timing. On Android, the Interstellar backend no longer produces occasional clicks or doubled audio. Plus assorted memory, HUD, and diagnostics fixes.</sub>

## Perfect Comms v3.2.1

Perfect Comms v3.2.1 adds a Unity Audio compatibility mode for players whose normal audio path does not work, and fixes deafening.

<p align="center">
  <img src="https://raw.githubusercontent.com/artriy/Perfect-Comms/v3.2.1/assets/brand/divider.svg" alt="divider" width="900">
</p>

### What's Changed

- **Unity Audio compatibility mode (new).**
  > <sub>A new "Use Unity Audio" toggle in Audio settings routes microphone capture and playback through Unity's own audio engine instead of the BASS path, for players whose voice does not work otherwise (some Wine/CrossOver setups and unusual audio devices). It is a fallback: it has a little more delay and runs without noise suppression, echo cancellation, or auto mic gain, since those need the BASS path. Enabling it switches those three off automatically and turns them back on when you disable it.</sub>

- **Deafening is fixed.**
  > <sub>Deafening had no effect: you would still hear everyone after deafening. It now properly silences all incoming voice.</sub>

## Perfect Comms v3.2.0

Perfect Comms v3.2.0 rebuilds the voice processing chain around the same battle-tested WebRTC audio engine that powers Chrome and Google Meet: real AEC3 echo cancellation and AGC2 automatic gain, with DeepFilterNet still handling noise suppression. Text-to-speech and other line-in audio now come through continuously instead of cutting out, and the whole mod is lighter on memory and more crash-resistant.

### What's Changed

- **Real echo cancellation (WebRTC AEC3).**
  > <sub>The Echo Cancellation toggle now runs WebRTC's AEC3, the same canceller used by Chrome and Google Meet, replacing the older Speex one. It properly removes speaker bleed for players who don't use headphones, including the harsh echo from cheap laptop speakers that the old canceller couldn't touch.</sub>

- **Smarter automatic gain (WebRTC AGC2).**
  > <sub>Auto Mic Gain now uses WebRTC's AGC2, which raises your level only while you're actually talking, so quiet mics are boosted cleanly without pumping up background noise during pauses.</sub>

- **Text-to-speech and line-in no longer cut out.**
  > <sub>Synthetic or already-clean audio (TTS, virtual cables, line-in) used to get chopped at the silent gaps between words. The mic now transmits continuously, so that audio comes through clean and uninterrupted, with no setting to flip.</sub>

- **Cleaner noise suppression.**
  > <sub>DeepFilterNet noise suppression is now capped so it removes noise without ever fully erasing quiet or steady speech, fixing voices that could sound thin or garbled in some conditions.</sub>

- **Lighter and smoother.**
  > <sub>Cut the mod's per-frame memory allocations dramatically, reducing the tiny stutters garbage collection can cause, and fixed a memory leak that slowly grew across a play session.</sub>

- **More stable.**
  > <sub>Closed several rare crash paths (malformed network messages, audio-thread and timer errors, and exceptions inside game patches) so they now log and recover instead of taking down the game, plus a few thread-safety fixes that matter most on 32-bit clients.</sub>

- **Fails gracefully.**
  > <sub>If a native audio component can't load, voice now degrades cleanly instead of breaking, and a couple of game-version-sensitive lookups warn once and keep going instead of silently breaking on an Among Us update.</sub>

## Perfect Comms v3.1.0

Perfect Comms v3.1.0 is a deep audio-quality release. The entire voice engine has been rebuilt around the BASS audio library, a native Opus 1.6.1 codec with neural packet-loss recovery, and DeepFilterNet 3 noise suppression, with a new adaptive playout buffer that makes voice noticeably smoother on any connection. It also updates the WebRTC transport for more reliable peer connections, restores the per-situation radio, wall-occlusion, and ghost voice filters with proper reverb, and centers the speaking bar with automatic row wrapping.

### What's Changed

- **Rebuilt audio engine.**
  > <sub>Microphone capture and playback are now built on the BASS audio library instead of the old NAudio stack, with a single managed mixer driving every voice. This is the foundation for the quality and smoothness improvements below, and it is lower-latency and cleaner under the hood.</sub>

- **Native Opus 1.6.1 with neural packet-loss recovery.**
  > <sub>The managed Opus port has been replaced with native libopus 1.6.1. You get better voice quality at the same bitrate, plus deep PLC (neural concealment of lost audio) and DRED (Deep REDundancy), which reconstructs multiple dropped frames from later packets. Brief connection hiccups no longer chop your voice the way they used to.</sub>

- **DeepFilterNet 3 noise suppression.**
  > <sub>RNNoise has been replaced with DeepFilterNet 3, a much stronger neural denoiser. Keyboard, fans, and background chatter are removed far more cleanly while your actual voice stays natural. It is still toggleable under Noise Suppression.</sub>

- **Much smoother voice.**
  > <sub>Fixed audio that could sound choppy or cut in and out. A new low-latency playback path plus an adaptive playout buffer that sizes itself to your connection: snappy and low-delay on a clean link, automatically adding cushion when the network gets bursty, then relaxing again when it clears.</sub>

- **Smarter jitter buffer.**
  > <sub>Playout depth is driven by a real per-player jitter estimate and is aware of FEC/DRED recovery frames, so unstable connections stay smooth while stable ones keep low delay.</sub>

- **More reliable peer connections.**
  > <sub>Updated the WebRTC voice transport (SIPSorcery 10.0.6 to 10.0.10, the latest release). Voice peer connections establish more reliably and stay stable, so players connect to each other faster and drop less often.</sub>

- **Per-situation voice filters restored.**
  > <sub>Radio voices get a crisp radio-band filter, voices heard through walls or while occluded are muffled with a subtle next-room reverb, and ghost voices heard by the living (Medium and similar roles) get a ghostly reverb. Ghosts talking to each other still sound completely normal.</sub>

- **Android parity.**
  > <sub>The Android build now runs the same voice mixer as desktop: per-situation filters, reverb, click-free fades, and gliding volume and stereo position.</sub>

- **Centered speaking bar with automatic rows.**
  > <sub>The speaking bar is now centered on screen and automatically wraps the talking players into multiple rows when there are too many to fit one line, so names always stay on-screen and readable instead of running off the edge.</sub>

- **Speaking bar shows the correct identity.**
  > <sub>During meetings the bar no longer briefly flashes a Glitch/Morphling's disguise for the first couple of frames before settling on their real appearance, while comms sabotage still greys everyone out (including when a meeting is called while comms is down). Also fixed players occasionally rendering as a grey blank in the bar.</sub>

- **Under the hood.**
  > <sub>Hardened the native-library loaders (hash-validated extraction, proper cleanup), removed unused audio components, and documented all bundled third-party library licenses.</sub>

## Perfect Comms v3.0.0

Perfect Comms is now fully standalone: no Reactor or MiraAPI required. This release also brings a rebuilt in-game settings menu, fully rebindable keyboard and mouse controls, hardware echo cancellation, a reworked speaking bar, another round of audio-reliability fixes, and a public mod-integration API so other mods can register custom voice behaviours without forking Perfect Comms.

### What's Changed

- **No more Reactor or MiraAPI dependency.**
  > <sub>Perfect Comms now runs on vanilla Among Us plus BepInEx alone. It still shares a `BepInEx/plugins` folder with mods that use Reactor or MiraAPI (such as TOU-Mira) without conflict, and TOU-Mira voice integrations still activate automatically when those mods are present.</sub>

- **Rebuilt in-game settings menu.**
  > <sub>Client settings open from the Among Us Options menu (or press F10); host voice settings open from the lobby game-settings console (or press F11). Settings are grouped into clear sections with the more advanced options tucked away. This replaces the previous MiraAPI settings tab, all the same voice and role rules are now here.</sub>

- **Fully rebindable keyboard and mouse controls.**
  > <sub>Every voice keybind can be rebound to any keyboard key or mouse button, including MB4 and MB5. Existing keybinds reset to their defaults **once** because of the new binding system.</sub>

- **Hardware echo cancellation.**
  > <sub>A new native acoustic echo canceller in the mic pipeline, with an Echo Cancellation toggle under Noise Suppression, stops the game and other players echoing back through your mic.</sub>

- **New host options.**
  > <sub>Added mid-game Team Radio, unlimited ghost hearing range, and a "jail persists if the Jailor dies" rule.</sub>

- **Reworked speaking bar.**
  > <sub>New always-on all-players mode, adjustable scale and position, and an optional backdrop for readability. Names always match your in-game nameplates, stay clamped on-screen, and the bar no longer bobs or flashes the wrong font.</sub>

- **More audio reliability fixes.**
  > <sub>Fixed left/right stereo drifting apart, smoother voice on bursty connections, faster recovery for stuck players, and a push-to-talk indicator that always releases when you stop talking.</sub>

- **Public mod-integration API (`PerfectComms.Api`).**
  > <sub>Other mods can register custom voice behaviours as a soft dependency, no forking required: gates (mute/muffle), channels (private/team audio), listener origin, host options, and a host-panel tab. Callbacks are fail-closed, so a broken or missing mod has no effect on voice. Full guide and reference in the [docs](https://artriy.github.io/Perfect-Comms/api/).</sub>

## Perfect Comms v2.1.7

This Perfect Comms release is a big audio-quality pass: smoother voice with no clicks or pops, lower delay that adapts to each player's connection, fixed Bluetooth headsets going silent, better quiet-mic handling, and a Jailor unmute that always sticks.

### What's Changed

- **Voice is much smoother all around.**
  > <sub>Moving around, crossing walls, muting, and range edges no longer click or cut hard. Volume and stereo position glide instead of stepping.</sub>

- **Fixed short stutter/echo bursts during packet loss.**
  > <sub>A bug repeated the same split-second of audio when several packets were lost in a row.</sub>

- **Lower voice delay that adapts per player.**
  > <sub>Stable connections get snappier voice, laggy players automatically get more cushion, and their late-arriving audio is played instead of dropped.</sub>

- **Voice quality adapts to real packet loss.**
  > <sub>Loss protection is dialed up only for players who need it, instead of a fixed setting for everyone.</sub>

- **Bluetooth headsets no longer go deaf.**
  > <sub>Using one headset (e.g. AirPods) for mic and speaker could leave you unable to hear; the mod now recovers automatically, and switches back to full listening quality while you're muted.</sub>

- **Quiet microphones sound better.**
  > <sub>Mic boost survives mute cycles, rumble no longer trips the voice gate, and unmuting is instant.</sub>

- **The Jailor's unmute always sticks now.**
  > <sub>It re-confirms itself automatically so a missed unmute can't leave the jailee silent.</sub>

- **Speaking-bar names match in-game names.**
  > <sub>Same font and outline as player nameplates, readable over any background.</sub>

- **More self-healing playback.**
  > <sub>A stalled or erroring output device restarts itself instead of staying silent until you switch devices.</sub>
## Perfect Comms v2.1.6

This Perfect Comms release reworks the per-player volume menu into a live mixer, adds an optional backdrop and steadier animation to the speaking bar, lets you switch between Open Mic and Push-to-Talk with a hotkey, fixes the volume menu hiding in the dark, and routes role-based spectators as voice ghosts.

### What's Changed

- **A live per-player volume mixer.** The volume menu now shows each player's avatar and a live voice meter that moves as they talk, you can scroll the list with the mouse wheel, and the roster refreshes as players join or leave. This makes it much easier to find and set the right person's level.
- **The volume menu no longer hides in the dark.** During blackouts and low-vision moments the menu's rows could vanish; they now stay fully visible regardless of in-game vision.
- **Optional speaking-bar backdrop, steadier bar.** You can switch on a subtle backdrop behind the speaking bar for readability over busy scenes, the talking icons now hold a stable order instead of jumping around, and their level animation is smoothed.
- **Switch Open Mic ↔ Push-to-Talk on the fly.** A new keybind flips your microphone between Open Mic and Push-to-Talk and shows a quick confirmation. It's unbound by default. Assign a key to it in the keybind settings to use it.
- **Spectators are handled as ghosts for voice.** Players the game marks dead through a role (e.g. Town of Us Spectator) are now routed like ghosts, so they hear and are heard the same as other dead players.
- **No more stray hover highlight on the voice buttons.** The mic/speaker buttons (cloned from the in-game map button) no longer show a leftover hover sprite.
## Perfect Comms v2.1.5

This Perfect Comms release fixes the speaking bar showing the wrong player and voice being heard across the whole map, clears an end-game crash that could disconnect you, tones down the end-game group call so it isn't ear-splitting, and trims a few more audio drop-outs.

### What's Changed

- **The speaking bar shows the right person again.** Fixed a bug where the talking indicator in meetings and on the in-game bar could light up the wrong player, or two players' voices could collapse onto a single name, especially after rounds where player slots got reshuffled. Each voice now reliably follows its own player.
- **No more being heard from across the map.** Caused by the same mix-up: a player's voice could ignore distance and come through from anywhere (and, the flip side, a player who was actually nearby could go unheard). Voice now tracks each player's real position again, so proximity works as intended.
- **Fixed a crash/kick around the end-game screen.** Dropping to the end-game results and rejoining the lobby could spam errors and get you disconnected. The voice HUD now steps aside cleanly during that transition, so the freeze-and-kick is gone.
- **The end-game group call is no longer ear-splitting.** On the results screen everyone was played back at full blast; levels are now dialed to a comfortable volume while staying clearly audible.
- **Fewer audio drop-outs and a little less stutter.** Tiny/odd audio frames are now handled cleanly instead of being dropped, and the playback buffer carries a touch more cushion so brief network hiccups don't turn into gaps.
## Perfect Comms v2.1.4

This Perfect Comms release gives the voice settings menu a cleaner, easier-to-read makeover, keeps voice and avatars from dropping out on the end-game screen, and rounds out another batch of fixes for one-way and patchy voice.

### What's Changed

- **A cleaner voice settings menu.** The settings page has a tidier two-column layout, easier-on-the-eyes colors, and shorter labels that no longer wrap onto two lines. The microphone and speaker pickers now clearly show which is which, instead of both just reading "Default".
- **Voice now stays put through the end-game screen.** Voice keeps working through the end screen and between rounds, and player voice and speaker icons no longer vanish the moment a game ends.
- **A heads-up when you refresh voice.** Pressing a voice-refresh key now shows a quick on-screen message so you know it worked. Refreshing as the host lets everyone know; refreshing just for yourself shows only to you.
- **No more freeze when switching microphone or speaker mid-game.** Changing your mic or speaker quickly no longer risks a crash, and leaving the speaker on "Default" now follows whatever your computer's current default speaker is.
- **Fixed some players' audio going flat (pure mono, non-directional).** In some cases a player's voice lost its proximity and direction and came through evenly no matter where they were on the map. Their audio now plays back with the correct distance and direction again.
- **More "I can hear you but you can't hear me" fixes.** Several cases where a voice link got stuck on one side could leave one player audible but unable to hear back, or leave a connected player completely silent. These cases now sort themselves out automatically instead of needing a rejoin.
- **Voice is a touch smoother still.** Continued behind-the-scenes tuning keeps speech steady through uneven connections, with a little less stutter.
## Perfect Comms v2.1.3

This Perfect Comms release targets choppy / robotic voice (the kind where a player's speech breaks up or cuts in and out, especially at random and in fuller lobbies) and makes voice connections noticeably more reliable.

### What's Changed

- **Much less choppy/robotic voice.** The playback buffer now adapts to each player's connection, deepening when their audio is arriving unevenly and easing back down between sentences, so brief network hiccups get smoothed over instead of turning into stutter.
- **Fewer voice drop-outs from bad packets.** A player who sends the occasional undecodable audio frame is no longer muted for several seconds; only a genuinely broken stream is parked, and short gaps are concealed instead of cutting out.
- **Players not hearing each other right after joining a fresh lobby is fixed.** When two players joined a brand-new lobby together, their voice link could get stuck so neither could hear the other until someone left and rejoined. The connection now repairs itself automatically.
- **Steadier voice connections.** Fixed a recovery loop that could repeatedly reset all of your voice connections when one player couldn't be reached, and tightened per-peer reconnection so a stuck connection re-establishes on its own. This reduces cases where you suddenly stop hearing someone mid-game while still being heard.
- **Smoother framerate in big lobbies.** Voice-related per-frame work that grew with the player count was trimmed, reducing hitches at 12+ players.
## Perfect Comms v2.1.2

This Perfect Comms release is a big stutter-and-lag-spike fix. If voice was making your game hitch, freeze, or drop, it should feel much smoother now.

### What's Changed

- **Much smoother voice.** The stutters and lag spikes around joining, talking, and hearing players should be greatly reduced.
- **Nat Fix (on by default).** Helps players behind strict NATs or firewalls connect when they couldn't before.
- **Steadier connections** that recover more gracefully instead of constantly dropping and retrying.
## Perfect Comms v2.1.1

This Perfect Comms release fixes an echo / doubled-voice bug that built up during a match whenever players' connections dropped and reconnected.

### What's Changed

- Fixed an "echoey" / doubled-voice bug: when a player's connection dropped and reconnected, their old voice channel was left running instead of being cleaned up, so the same player could be heard more than once and unused "zombie" channels piled up over the match. Each player now keeps exactly one live voice channel, and the stale one is torn down on reconnect.
- Reduced the matching slow build-up of wasted voice processing those leftover channels caused, so longer games stay lighter on CPU and audio.
## Perfect Comms v2.1.0

This Perfect Comms release adds new ways to arrange the speaking bar, gives the Parasite and Puppeteer their own special hearing, and polishes the speaking-bar player icons.

### What's Changed

- Added a **Speaking Bar Name Position** setting so you can place each player's name below, above, to the left, or to the right of their icon.
- Added **Parasite: Also Hear Controlled Victim**, letting the Parasite also hear everyone around the player they're controlling, on top of their own surroundings.
- Added **Puppeteer: Hear From Controlled Victim**, so the Puppeteer hears from their victim's location while controlling them, matching where they're actually looking.
- Fixed players' cosmetics (hats, skins, and visors) not showing on the speaking bar - they now load instantly and correctly.
- The speaking-bar icon no longer twists or leans as you move; it stays a clean, upright crewmate.
- Further tightened disguise and camouflage hiding, so even more concealed players and faded ghosts can't be identified from the speaking bar.
- Rainbow-colored players now get a matching rainbow glow on their meeting highlight.
- Refined the speaking ring's look and stopped names from clipping the ring above them in vertical layouts.
## Perfect Comms v2.0.9

This Perfect Comms release lets you customize the speaking bar, cleans up the in-game UI and player icons, and makes voice more reliable and secure.

### What's Changed

- Added a Voice Falloff Softness slider so you can adjust how clearly you hear players while they're within your vision.
- Added sliders to move the speaking bar wherever you like.
- Added a setting to switch the speaking bar between a horizontal or vertical layout, and player icons now stay neatly inside the screen.
- Added a setting to let team radio be used during meetings.
- Added a setting to move the Jailor's unmute button, so now you can unmute the jailee from the meeting card and switch the button's position in the settings.
- Improved the in-game UI and player icons, so speaking indicators always show up correctly and an icon is never left invisible.
- Disguised players (camouflage, morph, and similar) now stay properly hidden on the speaking bar instead of giving away who they are.
- Voice now repairs itself when someone's connection drops, instead of everyone needing to refresh.
- Strengthened security so hackers can't tamper with host settings or pretend to be someone else.
- Improved audio so it sounds smoother, with fewer crackles and dropouts when a connection hiccups.
- Fixed voice in more situations like joining a lobby, exile, meetings, security cameras, and when players disconnect, so the right people can always hear each other.
## Perfect Comms v2.0.8

This Perfect Comms release improves camera hearing, room-policy mutes, and boosted voice playback.

### What's Changed

- Fixed Airship camera hearing with real Airship camera positions.
- Added **Ghosts Also Meeting/Lobby Only** under **Meetings/Lobby Only**.
- Blocked disconnected, dummy, and invisible players from being routed through voice.
- Fixed speaker mute so volume refreshes and backend reconnects do not restore playback while deafened.
- Let player volume reach 200% while keeping boosted playback limited to avoid fuzzy output.
## Perfect Comms v2.0.7

This Perfect Comms release fixes transitional voice routing around exile and other non-gameplay phases.

### What's Changed

- Changed Exile to use meeting-style voice routing instead of falling back to lobby proximity.
- Preserved meeting mutes during Exile, so blackmailed and jailed players stay muted through the exile sequence.
- Kept task-only role mutes out of lobby-like phases such as Intro, EndGame, Menu, and Unknown.
- Shared the same phase policy across BetterCrewLink and Interstellar so both backends route transitions consistently.
## Perfect Comms v2.0.6

This Perfect Comms release expands role-aware voice behavior and adds team radio channels.

### What's Changed

- Added **Crewpostor: Use Impostor Voice**.
  - Crewpostor can use impostor radio, talk with impostors in vents, and inherit the other impostor-only voice behavior when this option is enabled.
- Added **Swooper: Mute While Swooped**.
- Added **Glitch: Mute Hacked Players**.
- Added **Medium: Ghost Voice**.
  - Choose **Medium -> Ghost**, **Ghost -> Medium**, or **Both** for private Medium spirit communication.
- Added **Eclipsal/Grenadier: Muffle Blinded/Flashed Hearing**.
- Added **Hypnotist: Muffle Hypnotized During Hysteria**.
- Changed **Impostor Radio** to **Team Radio** with:
  - **Team Radio - Impostors**
  - **Team Radio - Vampires**
  - **Team Radio - Lovers**
  - Players with more than one radio can cycle between channels with a keybind.
- Improved Role Voice Rules labels with role-first wording, role-matched colors thanks to @idkimneil in [#6](https://github.com/artriy/Perfect-Comms/pull/6), and cleaner ordering.
## Perfect Comms v2.0.5

This Perfect Comms release adds role-based voice controls and improves voice button placement.

### What's Changed

- Added a new *Perfect Comms: Role Voice Rules* settings section for role-specific voice behavior.
- Added *Mute Blackmailed Next Round* so blackmail can optionally continue after the meeting.
- Added options to mute parasite-controlled and puppeteer-controlled players.
- Improved voice button placement so mic, speaker, and jail controls stay visible and easier to position near the screen edge.
## Perfect Comms v2.0.4

This Perfect Comms release focuses on BetterCrewLink audio stability and chat input safety.

### Fixed

- Fixed intermittent fuzzy/static audio in BetterCrewLink lobbies when multiple voices overlap.
- Fixed hot BetterCrewLink mic frames after RNNoise so clipped capture peaks are limited before Opus encoding.
- Fixed chat input handling so Perfect Comms no longer intercepts textbox typing, preventing crashes while typing in chat.
## Perfect Comms v2.0.3

This Perfect Comms release focuses on voice stability, speaking ring accuracy, noise suppression, and cleaner in-game controls.

### What's Changed

- Added volume controls sliders by @idkimneil in [#4](https://github.com/artriy/Perfect-Comms/pull/4).
- Reduced mute/unmute spam crashes with serialized mic capture transitions.
- Added RNNoise noise suppression, enabled by default.
- Added host and local voice refresh keybinds.
- Added MB4/MB5 mouse button bind support (in local settings).
- Fixed comms sabotage voice blocking detection.
- Fixed rainbow, idle-pose, and morph/mimic speaking ring portraits.
- Added Middle Left and Middle Right speaking bar positions.
- Improved voice overlay positioning, layout, scale, and defaults.
- Improved the player volume menu and slider behavior.
- Deafened players now stop transmitting voice too.
- Removed `.DS_Store`.
## Perfect Comms v2.0.2

### What's Changed

- Fixed voice keybind behavior while chat is open so toggle shortcuts stay blocked during typing, while push-to-talk and impostor radio can still activate after a short hold.
- Fixed printable push-to-talk and radio keys in chat so quick taps type normally, but held voice keys do not spam characters into the message field.
- Fixed push-to-talk chat handling so it only applies when Mic Mode is set to Push To Talk.
- Fixed impostor radio chat handling so it only applies when the local player can actually use the radio, including blackmailer and jailor voice-block rules.
- Changed Push To Talk mode so the mute toggle no longer creates a redundant manual mute state; released PTT remains muted and holding PTT still transmits.
- Fixed the `VC: mic unavailable` warning appearing during normal Push To Talk idle mute.
## Perfect Comms v2.0.1

### What's Changed

- Changed the assets to a cleaner version by @AtonyGit in #1.
- Fixed the Voice Lobbies close X so it sits in a clearer top-right position and is easier to see.
- Fixed bottom-positioned speaking indicators so player names no longer clip off the bottom of the screen while staying close to the edge.
## Perfect Comms v2.0.0

This is the backend rewrite release. Perfect Comms no longer depends on Among Us RPCs for voice audio transport. Voice now runs through selectable voice backends, with BetterCrewLink live voice as the default path and Interstellar available as an alternate backend.

### Most Notable Changes

- BetterCrewLink backend + lobby browser is now fully built in.
- Interstellar backend is now fully supported.
- Voice transport no longer depends on Among Us RPCs.
- Public lobby browsing and publishing are much better.
- Directional and proximity audio are more reliable.
- Host settings now sync across the lobby automatically.
- Debug logs are quiet by default unless you turn them on.
## Perfect Comms v1.0.2

### Changed

- Reposition Perfect Comms as its own Among Us proximity chat mod.
- Document TOU-Mira as a supported mod behaviour instead of a requirement.
- Add `PerfectComms+dependencies.zip` with BepInEx, MiraAPI, Reactor, and Perfect Comms.
- Cache supported-mod role state for 0.25 seconds instead of checking every voice snapshot.

### Fixed

- Missing TOU-Mira role/modifier types now no-op and retry instead of being cached as unavailable.
- Default voice lobby title now uses `Perfect Comms` instead of TOU-Mira-specific wording.

## Perfect Comms v1.0.1

### Changed

- Update notifications now check GitHub releases directly for future releases.

### Fixed

- Speaking indicators now render above the Among Us game UI instead of being hidden behind menus or scene elements.
- Speaking-ring player icons now show a stable recolored crewmate body with loaded cosmetics, without cloning live player objects.

## Perfect Comms v1.0.0

**PUBLIC BETA: expect bugs.**
This is the first public Perfect Comms release. It is ready for real lobbies, but still needs wider testing.

### What makes this release special

- **Fully integrated proximity chat.** Voice runs inside Among Us, no separate voice app needed.
- **Supported mod behaviours.** TOU-Mira blackmailed players stay muted, and Jailor can unmute jailed players.
- **No more hackers messing with the voice.** Voice stays tied to compatible Perfect Comms clients.
- **Built-in Voice Lobbies.** Find compatible voice lobbies from the main menu and join with one click.
- **In-game update prompt.** Players can be sent straight to the newest release when an update drops.

### Added

- Native Perfect Comms BepInEx plugin.
- Windows release build: `PerfectComms.dll`.
- Android release build: `PerfectCommsAndroid.dll`.
- Dependency bundle: `PerfectComms+dependencies.zip` with BepInEx, MiraAPI, Reactor, and Perfect Comms.
- Proximity voice during gameplay.
- Meeting voice behavior for modded role states.
- Jailor-controlled jailed voice support.
- Blackmailer voice blocking support.
- Voice Lobby button and lobby browser.
- Compatible-client voice checks.
- Reactor mod list entry for Perfect Comms.
- Clickable main-menu update notification.

### Beta notes

- **Expect bugs in some lobbies.** Report anything weird to me.
- 15-player support is designed and hardened, but still needs more real public-lobby testing.
- Everyone in the lobby should use the same Perfect Comms release.

### Install

Download `PerfectComms.dll` and place it here:

```text
BepInEx/plugins/PerfectComms.dll
```

Requires MiraAPI and Reactor from your mod pack. Supported mod behaviours activate only when matching mods are installed.

---
description: "Every Perfect Comms voice setting, default and keybind: Audio, Devices, Keybinds, HUD and Advanced."
---

# Voice settings and controls

Open **Voice settings** from the Among Us Options menu, or press <kbd>F10</kbd> on desktop. These settings are local: they change your own microphone, playback, controls, and HUD, not the host's lobby rules.

A new install opens [first-time setup](/guide#first-time-setup); rerun it from **Advanced > First-Time Setup**. Its HUD choices are Top Middle, Middle Right, Middle Left, Compact, Top Left, Top Right, Left Stack, Right Stack, Bottom Center, and Minimal.

A curved arrow appears beside a setting when it differs from its default. Tap or click it to reset just that row. On Android, resetting **Button position** restores both coordinates. Resetting a desktop shortcut also restores its default chat permission.

## Audio tab

![The Audio tab of Perfect Comms voice settings](../assets/readme/settings/audio.png)

Voice connects automatically in online lobbies. **When you join** sets the initial state of your microphone and speakers. **Microphone** changes what you send, **Playback** changes what you hear, and **Audio processing** filters your mic. Turning off a parent setting hides its indented options without resetting them.

| Setting | Default | What it controls |
| :--- | :---: | :--- |
| **Start muted** | Off | Mutes your open mic when you enter a lobby. You can still listen. Push to Talk only sends while held. |
| **Start deafened** | Off | Pauses your mic and playback until you undeafen. Your mic then returns to its usual state. |
| **Mic Mode** | Open&nbsp;Mic | **Open Mic** (voice activation) or **Push To Talk**. |
| **Mic Volume** | 100% | How loudly your mic is sent; does not affect speech detection. |
| **Mic Sensitivity** | 1.00 | How easily quiet speech is detected; higher picks up quieter audio. |
| **Speaker Volume** | 100% | Overall Perfect Comms voice volume you hear. |
| **Meeting Spatial Audio** | Low | Off, Low, or Full stereo spread for Meeting and End Game voices; Team Radio stays centered. |
| **Voice Falloff Softness** | 30% | Keeps voices clearer through more of the host's range before fading near the edge; never extends the range. |
| **Noise Gate** | Off | Removes residual room noise between phrases; off preserves the quietest speech and word endings. |
| **Noise Suppression** | On | Reduces steady background noise in outgoing audio. |
| **Stronger Noise Suppression** | Off | Shown when Noise Suppression is on. Removes more noise, but quiet speech may sound less natural. |
| **Echo Cancellation** | On | Reduces other players' voices feeding back into your mic through your speakers. |
| **Automatic Mic Gain** | On | Android only. Raises quiet speech and lowers loud speech before applying Mic Volume. Turn it off if your phone already adjusts the level. |
| **OBS Compatibility Mode** | Off | Adds a minimized Perfect Comms Audio window for OBS Application Audio Capture; not needed with the OBS plugin. See [OBS Compatibility Mode](/obs#obs-compatibility-mode). |
| **OBS Recording Integration** | Off | Saves separate voice files beside your OBS recording via the optional plugin; excludes your own mic. See [OBS Recording Integration](/obs#obs-recording-integration). |
| **Separate Voice Files** | Per player | Shown while OBS Recording Integration is on. **Per player** or **Alive / dead**; applies to the next recording. |
| **OBS Recording Setup** | - | **Open Guide** opens the OBS setup guide in your browser. |

Ranges: Mic and Speaker Volume 10% to 200%, Mic Sensitivity 0.25 to 2.00, Voice Falloff Softness 0% to 100%.

The OBS settings appear at the bottom of **Audio** on native Windows only. While OBS Recording Integration is on, **OBS recording status** shows the recording state.

## Devices tab

![The Devices tab of Perfect Comms voice settings](../assets/readme/settings/devices.png)

- On desktop, **Microphone** and **Speaker** select devices. **Default** follows the system device. A saved device stays listed while temporarily unavailable.
- On Android, **Microphone** appears when Android reports more than one input. Choose **Built-in mic** to try your phone's mic while wearing a headset. Start **Microphone test** to see which input Android uses. Android still controls playback.
- Selecting **Bluetooth mic** asks Android to connect the headset for calls. Wait for the input name before speaking. The connection can take up to 30 seconds. Classic Bluetooth can lower playback quality while the mic is active. Choose **Default** to leave routing to Android.
- If a selected mic disconnects or Android routes recording elsewhere, voice transmission pauses. Reconnect the mic or choose **Default** to let Android decide. A saved mic stays listed so you can reset it.
- On Android, choose **Microphone test > Start test**, allow microphone access if prompted, and speak for three seconds. Starlight records a private clip, stops recording, then plays it back once. Choose **Start test** again to repeat.
- On desktop, **Start test** monitors your microphone through the selected speaker. Use headphones to avoid feedback. **Delayed Playback** adds a one-second delay and starts off each time you open settings.
- **Stop test**, leaving Devices, or closing settings ends the test.

## Keybinds tab (desktop)

![The Keybinds tab of Perfect Comms voice settings](../assets/readme/settings/keybinds.png)

Android uses touch controls instead (see [Android touch controls](/settings#android-touch-controls)). A binding can be a keyboard key, mouse button, standalone left/right modifier, or modifier chord. Select a binding and press the new key or chord, or clear it to unbind.

| Action | Default | What it does |
| :--- | :---: | :--- |
| **Open Voice Menu** | <kbd>F10</kbd> | Opens or closes Voice settings. |
| **Open Host Voice Settings** | <kbd>F11</kbd> | Opens host voice rules; host only. |
| **Mute / Unmute Mic** | <kbd>Right Alt</kbd> | Toggles mute in Open Mic; in Push To Talk it only clears a manual mute. |
| **Push To Mute** | Unbound | Mutes while held, then restores the previous mute state. |
| **Push To Talk (Hold)** | <kbd>C</kbd> | Transmits while held when Mic Mode is Push To Talk. |
| **Team Radio (Hold)** | <kbd>V</kbd> | Transmits on the selected eligible team channel while held. |
| **Cycle Team Radio Channel** | <kbd>G</kbd> | Cycles the built-in and mod channels available to you. |
| **Toggle Open Mic / Push To Talk** | Unbound | Switches mic mode. |
| **Toggle Deafen** | <kbd>Right Ctrl</kbd> | Mutes playback and pauses your mic until you undeafen. |
| **Player Volumes** | <kbd>Shift</kbd>+<kbd>B</kbd> | Opens the [player volume mixer](/settings#player-volume-mixer); either Shift works. |
| **Alive Louder / Dead Quieter (Hold)** | Unbound | Applies its alive/dead volume profile while held. |
| **Alive Quieter / Dead Louder (Hold)** | Unbound | Applies its alive/dead volume profile while held. |
| **Refresh Voice Connection** | <kbd>F7</kbd> | Rejoins only your local voice session; 10-second cooldown. |

- Tap <kbd>Right Alt</kbd> or <kbd>Right Ctrl</kbd> alone. A standalone modifier binding does not fire when the key is part of another shortcut. Chords support exact left/right modifiers, and a chord wins over an overlapping plain key.
- A blocked hold or chord must be released before it can fire again.
- Perfect Comms panels, active rebinding, task/minigame screens, the Friends List, the voice lobby info editor, and losing window focus always block keybinds.
- Push To Talk keeps the microphone device open between presses but sends nothing until you hold the key, so your OS may show the mic as in use.

### Chat behavior

**Allow all shortcuts in chat** (default Off) allows every shortcut while typing. With it off, only the bindings selected in **Chat shortcuts > Choose shortcuts** work in chat; by default that is Mute and Deafen.

New bindings to <kbd>Right Alt</kbd>, <kbd>Right Ctrl</kbd>, or MB4 to MB7 start allowed in chat; other keys start blocked. Rebinding recalculates this, and you can override it. An allowed printable key both triggers its action and types into chat.

### Alive/dead profiles

The settings icon beside either alive/dead binding shows its **Alive Players** and **Dead Players** levels, each 0% to 200% (0% shows **None**):

- **Alive louder / dead quieter:** 200% alive, 50% dead.
- **Alive quieter / dead louder:** 50% alive, 200% dead.

Releasing restores both groups to 100%. Holding both bindings is neutral.

## HUD tab

![The HUD tab of Perfect Comms voice settings](../assets/readme/settings/hud.png)

### Voice controls

| Setting | Default | What it controls |
| :--- | :---: | :--- |
| **Voice controls** | On | Shows the mic, deafen, and Android Team Radio buttons. Keep them on to use Push to Talk or Team Radio by touch. Desktop shortcuts work even when the buttons are hidden. |
| **Compact mode** | Off | Tap the floating microphone for quick actions. Drag it to move the group. Status text stays near the launcher when the menu opens. |
| **Button position X / Y** | PC: 99% / 10%<br>Android: 5% / 64% | Measured from the bottom left. On Android, choose **Move controls**, drag or tap in the preview, then **Save position**. You can place voice controls over game buttons. |
| **Button opacity** | 75% | Adjust idle controls from 25% to 100%. |
| **Button scale** | 1.30 | Button size, 0.75 to 3.00. |
| **Controls layout** | Vertical | Arrange the buttons vertically or horizontally. Hidden in desktop compact mode. |
| **Mute and deafen reminder** | On | Small persistent reminder while muted or deafened. |
| **Connection status** | On | Shows lobby connection progress and retry status in any phase; device warnings still show when off. |

In either layout, a red crossed speaker means you are deafened. A gray crossed mic means deafen paused your mic automatically. Undeafening restores your usual mic mode. A red crossed mic means manual mute, so if both icons are red, undeafening alone does not unmute you.

### Speaking bar

| Setting | Default | What it controls |
| :--- | :---: | :--- |
| **Speaking bar** | On | Shows the speaking bar and its layout settings. |
| **Show All Players** | Off | Keeps a slot for every connected player, not only current speakers. |
| **Live Preview** | Off | Shows a 15-player preview while you edit; turns off when you close settings, leave the HUD tab, or restart. |
| **Speaking Bar Position** | Top Middle | Top Left, Top Middle, Top Right, Bottom Left, Bottom Middle, Bottom Right, Middle Left, or Middle Right; manual layout overrides it. |
| **Side Layout** | Single Lane | Left and Right presets without manual layout: one lane or **Wrapped** columns. Top/Bottom Middle always wrap. Guided setup picks Wrapped. |
| **Name position** | Auto | Auto, Bottom, Top, Left, or Right. |
| **Speaking Bar Scale** | 100% | Icon and name size, 50% to 225%. |
| **Speaking Bar Backdrop** | On | Translucent backdrop behind the bar. |
| **Manual layout** | Off | Replaces the preset with the manual controls below. |

Manual layout adds **Speaking Bar Layout** (Vertical or Horizontal, default Horizontal), **Avatar Facing** (Right or Left, default Right), and **Speaking Bar X / Y** (0% to 100%, default 50% / 85%).

### Meeting overlay

**Meeting glow** (default On) highlights the real speaker's meeting card. Task-phase disguises, concealment, and blindness do not affect it once the meeting reveals identities; compatible mods can still hide or reattribute it.

## Advanced tab

![The Advanced tab of Perfect Comms voice settings](../assets/readme/settings/advanced.png)

- **First-Time Setup > Run setup again** reopens guided setup. Settings change only if you finish with changes; **Use existing settings** keeps everything and marks setup complete.
- **Host official voice lobbies** is off by default and unavailable with Reactor. Turn it on before creating a [mod-only official lobby](/compatibility#voice-servers). Guests with the same version connect automatically. It does not affect joining, Find Game or your current lobby.
- **Enable External Voice API** lets trusted apps on this device read player names and voice activity. Off by default. See [OBS browser source](/obs#voice-status-overlay) and the [API reference](/voice-status).
- **Share my mute/deafen status** sends your manual mute and deafen flags to compatible voice players, even out of hearing range. Off by default. It works independently of the local API.
- Under **Troubleshooting**, **Show 15 sample players** fills the speaking bar with a test roster. Hidden while the bar is disabled; resets off each launch.
- **Diagnostics** writes detailed voice and mic-calibration logs. Resets off each launch; leave it off unless investigating a problem.
- **Reset personal settings > Review reset** opens a confirmation. **Cancel** or Back keeps your settings. **Confirm reset** restores audio, devices, shortcuts, HUD, and advanced preferences, including hidden controls. It stops tests and previews. This cannot be undone.
- Personal reset never unmutes or undeafens you. If you use Push To Talk in a live session, it switches to Open Mic with the mic muted. It turns off status sharing and the API, removes its token, and keeps host rules, OBS audio settings, player volumes, microphone permission, and setup progress.
- **Reset host settings > Review reset** appears only for the host between rounds. **Confirm reset** restores all [lobby voice rules](/host), including hidden rules and registered mod options, without changing personal settings or player volumes. **Cancel** or Back keeps the current rules.

## Player volume mixer

Press <kbd>Shift</kbd>+<kbd>B</kbd> on desktop, tap **Audio > Open mixer** in an Android voice session, or choose **Player volumes** from the compact menu. Each player has a saved slider (0% to 200%), a reset arrow and a live speaking meter. Only affects what you hear. On desktop, use the arrow keys to select a player and adjust their volume. <kbd>Backspace</kbd> resets the selected player to 100%.

On desktop and Android, **Direct** means voice travels between the two players without a relay. **Relay** means a server forwards it. **Connecting** means a path is not established yet. The label updates in place. No label appears when the route is unavailable or hidden for privacy.

## Android touch controls

Switch between **Audio**, **Devices**, **HUD**, and **Advanced** at the top of Voice settings. Swipe up or down to scroll, drag sideways to adjust a slider, and tap **?** for details. Each tab remembers its scroll position until you close the menu.

**Advanced > Menu size** changes the voice menus without resizing the in-game buttons. Choose **Compact**, **Standard** (default), or **Large**. Use **HUD > Button scale** for the in-game controls:

- **Open Mic:** tap the mic button to mute or unmute.
- **Push To Talk:** hold the mic button to speak. After the first press, Android can keep the mic open between presses. Audio captured while you aren't holding the button is discarded, not sent. Deafening, leaving the lobby, or putting the app in the background stops capture.
- **Team Radio** (when available): tap to change channel, hold to transmit.
- Tap the speaker button to deafen or undeafen.

With **HUD > Compact mode** on, tap the floating icon to mute or unmute an open mic, deafen or undeafen, adjust player volumes, or open voice settings. Tap outside to close. Push to Talk and Team Radio keep their own hold buttons so dragging the icon never transmits.

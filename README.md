<p align="center">
  <img src="assets/brand/signal-mic.png" alt="" width="96">
</p>

<h1 align="center">Perfect Comms</h1>

<p align="center">
  <strong>Proximity voice chat built into Among Us.</strong><br>
  No Discord, no mute bots. Hear the players near you, with rules your host sets.
</p>

<p align="center">
  <a href="https://github.com/artriy/Perfect-Comms/releases/latest"><img src="https://img.shields.io/endpoint?style=for-the-badge&url=https%3A%2F%2Fgist.githubusercontent.com%2Fartriy%2Fb09ac2c39551270e9961b92e622b0893%2Fraw%2Flatest.json" alt="Latest release"></a>
  <a href="https://github.com/artriy/Perfect-Comms/releases"><img src="https://img.shields.io/endpoint?style=for-the-badge&url=https%3A%2F%2Fgist.githubusercontent.com%2Fartriy%2Fb09ac2c39551270e9961b92e622b0893%2Fraw%2Fdownloads.json" alt="Total downloads"></a>
</p>

<p align="center">
  <a href="https://artriy.github.io/Perfect-Comms/">Docs</a> &nbsp;·&nbsp;
  <a href="#install">Install</a> &nbsp;·&nbsp;
  <a href="#controls">Controls</a> &nbsp;·&nbsp;
  <a href="#settings">Settings</a> &nbsp;·&nbsp;
  <a href="#featured-mod-integrations">Featured mod integrations</a> &nbsp;·&nbsp;
  <a href="#for-mod-developers">Mod developers</a>
</p>

<p align="center">
  <img src="assets/readme/settings/preview.webp" alt="Perfect Comms desktop menu previews: audio, devices, keybinds, HUD and advanced settings" width="860">
</p>

## Features
<table>
  <tr><td><b>Built into the game</b></td><td>Talk through your own mic inside the match. No Discord or mute bots.</td></tr>
  <tr><td><b>Proximity audio</b></td><td>Clear up close and quiet at a distance, with optional wall and vision occlusion.</td></tr>
  <tr><td><b>Host-tuned rounds</b></td><td>Hearing range, ghost and meeting rules, Team Radio, and an optional Meetings &amp; Lobby Only mode.</td></tr>
  <tr><td><b>Mixed lobbies</b></td><td>On supported custom servers without Reactor, hosts can let friends without the mod play using game chat.</td></tr>
  <tr><td><b>Role-aware voice</b></td><td>Role mutes, private Team Radio, and hearing effects with <a href="#featured-mod-integrations">mods such as TOU-Mira and Endless Host Roles</a>.</td></tr>
  <tr><td><b>Voice lobbies</b></td><td>Find voice-ready public lobbies from the main menu.</td></tr>
  <tr><td><b>Voice overlays</b></td><td>Show speakers and shared mute or deafen icons in <a href="docs/obs.md#voice-status-overlay">OBS</a>, or build your own with the <a href="docs/voice-status.md">local API</a>.</td></tr>
  <tr><td><b>Plug and play</b></td><td>A short first-time setup, then every option is one key away (<code>F10</code>).</td></tr>
</table>

## Install

Desktop and Android players can share the same voice lobby using the same Perfect Comms version.

Starting with 4.3.0, everyone using voice needs protocol 9. Use a supported custom server or a server that negotiates Reactor for your modpack. To try an official voice lobby without Reactor, **only the host** enables **Voice settings > Advanced > Host official voice lobbies** before creating it. Everyone needs the same Perfect Comms version. Guests join by code or through **Prox Lobbies** without changing settings. Ordinary Find Game searches stay unchanged. This uses [Innersloth's all-client registration](https://github.com/Innersloth-LLC/AmongUsModdingInformation#built-in-registration-helpers-among-us-180). Live official-server compatibility is unverified. See [server and mod compatibility](docs/compatibility.md#voice-servers).

### Android (Starlight)

Select Perfect Comms in the **Starlight app**. No separate DLL download is needed. Launch Among Us through Starlight and open **Options > Voice settings**. See the [Android setup guide](https://artriy.github.io/Perfect-Comms/install#android-on-starlight).

### Desktop

1. Close Among Us.
2. Download `PerfectComms.dll` from the [GitHub release](https://github.com/artriy/Perfect-Comms/releases) that matches your host's version.
3. Put it in `BepInEx/plugins`. If your mod or modpack already provides BepInEx, keep it and **don't install another copy over it**.
4. Launch the game and follow the first-time setup.

<details>
<summary><b>No BepInEx yet?</b></summary>
<br>

1. Download **BepInEx 6 Unity IL2CPP** (`Unity.IL2CPP-win-x64`) from the [official build page](https://builds.bepinex.dev/projects/bepinex_be).
2. Extract it into the folder containing `Among Us.exe`.
3. Launch the game once to finish BepInEx setup, then close it and continue from step 2 above.

See the [official IL2CPP installation guide](https://docs.bepinex.dev/master/articles/user_guide/installation/unity_il2cpp.html) for help. Perfect Comms installs beside mods that use Reactor or MiraAPI (such as TOU-Mira) without replacing their loader or dependencies.

</details>

## Controls

| Key | Action |
| :---: | :--- |
| `Right Alt` | Mute / unmute microphone |
| `Right Ctrl` | Deafen / undeafen |
| Hold `C` | Push To Talk |
| Hold `V` | Team Radio |
| `G` | Cycle Team Radio channel |
| `Shift+B` | Player volumes |
| `F7` | Refresh voice connection |
| `F10` | Voice settings |
| `F11` | Host voice settings |

> [!TIP]
> **Open Mic** is the default: your voice sends when you speak. Switch to **Push To Talk** in **Voice settings > Audio**; it works during task minigames too. Tap `Right Alt` or `Right Ctrl` on their own (not with another key) to mute or deafen; both work while chat is open. Push To Mute, Toggle Open Mic / Push To Talk, and alive/dead volume holds are unbound by default and can be set in **Voice settings > Keybinds**.

<details>
<summary><b>Android touch controls</b></summary>
<br>

- **Open Mic:** tap the microphone button to mute or unmute.
- **Push To Talk:** hold the microphone button while speaking.
- **Team Radio:** tap its button to change channel, hold it to transmit.
- **Deafen:** tap the speaker button. Deafening mutes playback and pauses your microphone.
- **Compact mode:** turn it on in **Voice settings > HUD**. Drag the floating mic to move it, or tap for voice actions, player volumes and settings. Push To Talk and Team Radio keep separate hold buttons.

</details>

## Settings

Expand a tab to preview the desktop settings.

<details name="settings-tab" open>
<summary><b>Audio</b> &nbsp;·&nbsp; Tune your microphone and what you hear.</summary>
<p align="center"><img src="assets/readme/settings/audio.png" alt="Audio tab" width="860"></p>
</details>
<details name="settings-tab">
<summary><b>Devices</b> &nbsp;·&nbsp; Choose your microphone and speakers.</summary>
<p align="center"><img src="assets/readme/settings/devices.png" alt="Devices tab" width="860"></p>
</details>
<details name="settings-tab">
<summary><b>Keybinds</b> &nbsp;·&nbsp; Keep your voice controls within reach.</summary>
<p align="center"><img src="assets/readme/settings/keybinds.png" alt="Keybinds tab" width="860"></p>
</details>
<details name="settings-tab">
<summary><b>HUD</b> &nbsp;·&nbsp; Make your voice indicators feel at home.</summary>
<p align="center"><img src="assets/readme/settings/hud.png" alt="HUD tab" width="860"></p>
</details>
<details name="settings-tab">
<summary><b>Advanced</b> &nbsp;·&nbsp; Fine-tune your voice connection and processing.</summary>
<p align="center"><img src="assets/readme/settings/advanced.png" alt="Advanced tab" width="860"></p>
</details>

| Hosts set the match rules | Players set their own audio |
| :--- | :--- |
| Talk distance, falloff, and occlusion | Mic and speaker device |
| Vent, ghost, and meeting voice rules | Open Mic, Push To Talk, and an optional noise gate |
| Team Radio channels | Meeting spatial audio, noise suppression, and echo cancellation |
| Role-based mutes (with mod integrations) | Per-player volume and HUD layout |

**Recording on Windows:** the optional OBS plugin saves separate per-player or alive/dead voice files next to your recording. [Setup guide](https://artriy.github.io/Perfect-Comms/obs#obs-recording-integration).

## Featured mod integrations

Perfect Comms works on its own. Here are two examples of mods that use the [Perfect Comms API](#for-mod-developers) to add voice rules for their roles.

| Mod | Voice behavior |
| :--- | :--- |
| **[TOU-Mira](https://github.com/AU-Avengers/TOU-Mira)** | Blackmailer, Jailor, Parasite, Puppeteer, Swooper, and Glitch mutes.<br>Impostor hearing rules for Crewpostor and ghost voice modes for Medium.<br>Muffled hearing from Eclipsal, Grenadier, and Hypnotist effects.<br>Team Radio for Vampires and Lovers alongside the built-in Impostors channel. |
| **[Endless Host Roles (EHR)](https://github.com/Gurge44/EndlessHostRoles)** | Voice mutes for Silencer, Venerer, Devourer, and Shadow effects.<br>Chat mutes also apply to voice. Invisibility, camouflage, and time freezes can mute players during tasks.<br>Experimental Lovers Team Radio with an **L** badge. |

See the [role-by-role guide and version requirements](https://artriy.github.io/Perfect-Comms/compatibility#mod-compatibility-and-integrations).

## For mod developers

Add voice behavior to your roles mod **without forking Perfect Comms**: mutes, private routes, persistent host options, concealment-safe overlays, animated colors, and Team Radio on Perfect Comms' own controls and network path. Compile against the reference-only API package; it never copies the runtime into your mod.

```xml
<PackageReference Include="PerfectComms.Api" Version="4.2.0" PrivateAssets="all" />
```

```csharp
[BepInDependency("com.edgetel.perfectcomms", BepInDependency.DependencyFlags.SoftDependency)]
// in Load():
PerfectCommsApi.RegisterVoiceRule("com.me.mymod", ctx =>
    ctx.Phase == VoicePhaseKind.Meeting && MyRoles.IsGagged(ctx.Player)
        ? VoiceRuleResult.Mute("Gagged")
        : VoiceRuleResult.Pass);
```

Package `4.2.0` targets API 1.3. This API adds `PerfectCommsApi.IsInputBlocked` and `VoiceApiCapability.InputBlocking` so mods can skip wheel controls and hotkeys while Perfect Comms blocks input. Existing integrations need no rebuild. Players install Perfect Comms separately; declare it as a soft dependency. **[Mod integration docs](https://artriy.github.io/Perfect-Comms/api/)**.

## Credits

- [FangkuaiYa/AmongUs-VoiceChat](https://github.com/FangkuaiYa/AmongUs-VoiceChat)
- [OhMyGuus/BetterCrewLink](https://github.com/OhMyGuus/BetterCrewLink)
- Peer transport: [Pion WebRTC](https://github.com/pion/webrtc)
- Special thanks to [idkimneil](https://github.com/idkimneil), the reason I made this.

<p align="center">
  <img src="assets/brand/divider.svg" alt="" width="900">
</p>

> This mod is not affiliated with Among Us or Innersloth LLC, and the content contained therein is not endorsed or otherwise sponsored by Innersloth LLC. Portions of the materials contained herein are property of Innersloth LLC. © Innersloth LLC.

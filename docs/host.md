---
description: "Set lobby voice rules and preview how distance, falloff, walls and vision affect who you can hear."
---

# Host voice settings

The host sets match-wide voice rules. Changes sync to players with Perfect Comms. Except for **Require Perfect Comms**, rules are saved for later lobbies (settings file section `Host.VoiceChat`, location in [Uninstalling](/install#uninstalling)). Players keep their own devices, volumes, keybinds, and HUD.

Open **Host voice settings** from the **Lobby-wide · Perfect Comms** chip on the lobby game-settings console, or press <kbd>F11</kbd> on desktop (host only). If the host role moves to another player, the panel closes and shows **Host voice settings closed: host changed**. Each rule has a short explanation. Hover or tap **?** for more detail. Indented rules depend on a setting above them.

Tabs: **Proximity**, **Lobby**, **Voice rules**, **Team radio**, then one per installed mod with voice options under **Mod behaviour**.

To restore all defaults between rounds, open **Voice settings > Advanced > Reset host settings > Review reset** and choose **Confirm reset**. This resets hidden rules and registered mod options too, turns off **Public Voice Lobby**, and leaves personal settings alone. **Require Perfect Comms** turns back on only when allowed. If players are joining or don't have the mod, it stays off and nobody is kicked.

## Proximity tab

**Voice range** groups **Max distance** and **Voice falloff**. Under **Walls and vision**, turn on **Walls block audio** to choose a **Wall effect**. Turning it off hides the effect but keeps your choice. **Visible players only** can silence a player even if the wall effect would only muffle them. Change a rule below to see who you would hear.

<HostProximity />

The tab's last setting:

| Setting | Default | What it controls |
| :--- | :---: | :--- |
| **Hear Through Cameras** | On | Camera users hear around the active camera. |

## Lobby tab

For a mod-only lobby on official servers, enable **Voice settings > Advanced > Host official voice lobbies** before creating the lobby without Reactor. Guests need the same version, not the setting. Share the code privately or turn on **Public Voice Lobby** to list it in **Prox Lobbies**. Registration alone does not publish your code in the directory.

| Setting | Default | What it controls |
| :--- | :---: | :--- |
| **Require Perfect Comms** | On | Turn off on supported standalone custom servers to admit players without the mod. Players with the mod still need the host's version. Reactor and official voice lobbies lock this on. |
| **Public Voice Lobby** | Off | Lists the lobby in the Perfect Comms live directory; carries no audio and changes no rules. |

**Require Perfect Comms** controls who can enter the lobby. Players with the mod connect to voice automatically in either mode. Muting or deafening doesn't affect who can join.

Change the requirement between rounds, not during a match. It stays in effect for this lobby. To turn it back on, wait for pending joins to finish and players without the mod to leave. Nobody gets kicked when you change the setting.

Voice conversations aren't copied into game chat. Use text for decisions everyone needs to see.

## Voice rules tab

Rows shown in panel order. Hiding a dependent row does not reset its saved value.

| Setting | Default | Shown when | What it controls |
| :--- | :---: | :--- | :--- |
| **Meeting Floor Grace Period** | Off | Always | Meeting caller gets an exclusive voice floor at meeting start. |
| **Grace Period Seconds** | 5 | **Meeting Floor Grace Period** is on | 0 to 15 seconds, steps of 1. |
| **Meetings/Lobby Only** | Off | Always | No living-player voice during tasks. |
| **Meeting Only - Impostor Chat** | Off | **Meetings/Lobby Only** is on | Living actual impostors speak globally during tasks; ghosts and spectators listen; dead impostors speak only with **Impostors Talk Across Death**; living crew and mod impostor privileges excluded. |
| **Ghosts Also Meeting/Lobby Only** | Off | **Meetings/Lobby Only** is on | Applies **Meetings/Lobby Only** to dead players. |
| **Only Ghosts can Talk/Hear** | Off | Always | Task voice for dead players only, except the rule below. |
| **Ghosts Hear Living During Tasks** | Off | **Meetings/Lobby Only** or **Only Ghosts can Talk/Hear** is on, and not **Ghosts Also Meeting/Lobby Only** with **Meetings/Lobby Only** | Ghosts and spectators hear nearby living players during tasks, with normal ghost distance, falloff, vent privacy, mute, Push To Talk, deafen, and host role mutes; no living-to-living speech. |
| **Ghosts Hear Each Other Anywhere** | Off | Always | No distance limit between dead players. |
| **Impostors Hear Dead** | Off | Always | Living impostors hear dead players when ghost rules permit speech. |
| **Impostors Talk Across Death** | Off | Always | Dead actual impostors reply in task-phase impostor chat and impostor Team Radio; crew ghosts and spectators stay listen-only. |
| **Impostors Talk Across Death in Meetings** | On | **Impostors Talk Across Death** is on | Living and dead actual impostors hold radio in Meeting to speak privately; living impostors, ghosts, and spectators listen; living crew get neither audio nor radio state. |
| **Hear Impostors in Vents** | Off | Always | Nearby players hear a vented impostor. |
| **Private Talk in Vents** | On | Always | Players outside vents cannot hear vented speech. |
| **Comms Sabotage Disables Voice** | On | Always | No ordinary voice during Communications sabotage. |

The meeting exception works independently of Team Radio and **Meeting Only - Impostor Chat**, not in Exile or tasks. Releasing radio restores normal speech and death separation; mute and meeting-floor rules still win.

Ghost listening grants no replies to the living and no Team Radio access, and leaves impostor chat and radio audiences unchanged. While active, a yellow bottom-right lobby notice warns everyone and the task mic status reads **Ghosts only** (mute, deafen, and Push To Talk take priority). After host migration, clients wait for a fresh host grant; ghost-only delivery stops when authenticated roster information is unavailable.

## Team radio tab

| Setting | Default | Shown when | What it controls |
| :--- | :---: | :--- | :--- |
| **Team Radio** | On | Always | Private hold-to-talk channels for eligible teams and roles. |
| **Impostor radio** | On | **Team Radio** is on | Impostor channel. |
| **Radio in meetings** | Off | **Team Radio** is on | Channels usable in meetings. |
| **Radio during tasks** | On | **Team Radio** and **Radio in meetings** are on | Controls whether channels are usable during tasks. With **Team Radio** on and **Radio in meetings** off, task radio stays available regardless of this saved value. |

Controls: [Keybinds](/settings#keybinds-tab-desktop) on desktop, the Team Radio button on Android. Hosts can enable Vampires and Lovers in the [TOU MIRA tab](#tou-mira-tab). Other mods, such as [Endless Host Roles](/compatibility#endless-host-roles-ehr), add channels automatically without a settings tab.

## TOU MIRA tab

Registered by TOU-Mira through the [mod integration API](/api/); shown under **Mod behaviour** only when TOU-Mira with Perfect Comms support is installed. Each rule is dormant until its role state exists.

| Setting | Default | What it controls |
| :--- | :---: | :--- |
| **Blackmailer: Mute Blackmailed in Meetings** | On | Mutes the currently blackmailed player during Meeting and Exile voice. |
| **Blackmailer: Mute Blackmailed Next Round** | Off | Carries the meeting mute into the following task round. |
| **Parasite: Mute Controlled Victim** | On | Mutes the active controlled victim during tasks. |
| **Parasite: Also Hear Controlled Victim** | On | Adds the victim's position and light radius as another hearing point for the Parasite. |
| **Puppeteer: Mute Controlled Victim** | On | Mutes the active controlled victim during tasks. |
| **Puppeteer: Hear From Controlled Victim** | On | Replaces the Puppeteer's hearing point with the victim's position and light radius. |
| **Swooper: Mute While Swooped** | On | Mutes a Swooper while the swoop is active. |
| **Eclipsal/Grenadier: Muffle Blinded/Flashed Hearing** | On | Muffles incoming voice for the affected local listener. |
| **Hypnotist: Muffle Hypnotized During Hysteria** | On | Muffles incoming voice for affected players during Mass Hysteria. |
| **Crewpostor: Use Impostor Voice** | On | Applies Impostor vent and ghost hearing rules without granting access to Impostors Team Radio. |
| **Glitch: Mute Hacked Players** | On | Mutes a player while the Glitch's Hack effect is active. |
| **Jailor: Mute Jailee in Meetings** | On | Mutes the jailee during Meeting and Exile voice unless temporarily allowed. |
| **Jailor: Jail Persists If Jailor Dies** | Off | Keeps meeting voice jail active after the Jailor dies; shown when jailee muting is enabled. |
| **Jailor: Can Unmute Jailee** | On | Lets the Jailor temporarily permit the jailee to speak. |
| **Medium: Ghost Voice** | None | Chooses None, Medium to Ghost, Ghost to Medium, or Both during tasks. |
| **Team Radio - Vampires** | On | Enables the vampire channel while Team Radio and the current phase permit it. |
| **Team Radio - Lovers** | On | Enables the lovers channel while Team Radio and the current phase permit it. |

## Additional mod tabs

Other mods can add tabs with synced options through the [mod integration API](/api/). Clients without the mod do not show its tab. Options are saved in your settings file; host values apply only for that lobby.

## How synchronization works

- Only the current host can edit (others see **Host only**). Host and players should run the same Perfect Comms version; incompatible snapshots are rejected and re-requested.
- The host sends settings on every change and roster change; joining players request them. Clients accept settings only from the current host.
- On a [supported standalone custom server](/compatibility#voice-servers), players who identify each other as compatible can use local rules after 10 seconds if the host never ran Perfect Comms.
- When the host changes, the old ghost-listening grant expires immediately. A new Perfect Comms host inherits the room's installation requirement and sends their own voice rules. If the room had a managed voice roster and the new host doesn't provide one within 10 seconds, voice pauses. Game chat still works.

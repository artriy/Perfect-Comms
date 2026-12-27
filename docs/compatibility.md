---
description: "Version matching, supported game builds, platform differences, TOU-Mira and Endless Host Roles voice integrations, and connection messages."
---

# Compatibility and versions

## Matching the host version {#everyone-needs-the-hosts-exact-version}

Everyone using voice needs the host's **exact Perfect Comms version**. On a supported custom server without Reactor, the host can turn off [Require Perfect Comms](/host#lobby-tab) to admit people without the mod. Standalone admission works as follows:

- Different version: removed with **Perfect Comms version mismatch.** (lobby's version and theirs), then **Update Perfect Comms to join this lobby.**
- No Perfect Comms: rejected in required lobbies. In optional lobbies you can play and use game chat, but can't hear or transmit voice.

With Reactor installed, Perfect Comms registers as required on all clients and Reactor performs the check. Keep Reactor on both sides or neither. Other mods and servers can still impose their own installation requirements.

Desktop and Android players can share a voice lobby. On Android, use the official release in the [Starlight app](/install#android-on-starlight), not a separate DLL.

Perfect Comms 4.3.0 uses voice protocol 9. Versions that use protocol 8, including 4.2.0, cannot connect to it.

### Checking your version

- With Reactor, its main-menu and in-game credits list **Perfect Comms** with your version.
- The version-mismatch message names both versions.
- The [latest release](https://github.com/artriy/Perfect-Comms/releases/latest) page shows the newest version; the main-menu update card appears when one exists ([Updating](/install#updating)).

## Voice servers

- **Custom servers without Reactor:** Perfect Comms recognizes `au-eu.duikbo.at`, `au-as.duikbo.at`, `www.aumods.org`, and `www.aumods.us`. For a private server, ask the operator whether it supports Perfect Comms. Set [CustomVoiceMatchmaker](/privacy#config-file-settings) to the exact hostname on each client. A region's display name does not enable voice.
- **TOU-Mira and other Reactor modpacks:** use a server that negotiates Reactor's server handshake. Perfect Comms uses its own registered Reactor channel. It does not switch to standalone packets if that handshake is missing.
- **Official servers without Reactor:** only the host enables **Voice settings > Advanced > Host official voice lobbies** before creating a new lobby. Everyone needs the host's exact Perfect Comms version. Guests enter the code or select a public listing in **Prox Lobbies**. No guest setting is needed. The option does not change Find Game, convert an existing lobby or allow mixed play.
- **Other mods:** Perfect Comms does not replace another mod's official registration. If it detects a conflicting RPC or join hook, it leaves voice off rather than trying other IDs. You can still use game chat.

The host uses [Innersloth's all-client registration](https://github.com/Innersloth-LLC/AmongUsModdingInformation#built-in-registration-helpers-among-us-180). Guests wait silently for a matching invitation from the current host. Voice starts only after that host answers a fresh request and confirms the guest's seat. A code or listing alone cannot enable voice. This checks host compatibility, not the server's registration record. Live official-server behavior is unverified.

## Voice lobbies and "Wrong version"

In **Voice lobbies**, **Wrong version** means the advertised Perfect Comms release or voice protocol differs from yours. Update to the host's version even when the mod is optional.

## Lobbies whose host does not run Perfect Comms

On a supported standalone custom server, players who identify each other as compatible can use voice after about 10 seconds. Each uses their own saved [Host voice settings](/host), so rules can differ. If a Perfect Comms host leaves an existing managed lobby, voice pauses instead of switching to local rules when the new host supplies no roster.

Voice does not start in Freeplay or in games hosted on this computer (`localhost` or a loopback address).

## Game versions

| Build | Game |
| :--- | :--- |
| Desktop `PerfectComms.dll` | Among Us v19 or newer, x64 Windows build. Current release targets Steam Among Us `2026.9.29`. Windows x86 not supported. |
| Android | Starlight 2.3.2, targeting Among Us `2026.12.1`. |

If a game update breaks hooks Perfect Comms needs, voice stays off and the HUD repeats **Perfect Comms voice disabled: critical game hooks are unavailable. Update the mod or game.** Install the release that supports your game version.

## Platform differences

| | Windows | Linux (Proton) | macOS (Wine/CrossOver) | Android (Starlight) |
| :--- | :---: | :---: | :---: | :---: |
| Get Perfect Comms | `PerfectComms.dll` | `PerfectComms.dll` | `PerfectComms.dll` | [Open in Starlight](starlight://mods/com.edgetel.perfectcomms) |
| Audio engine | `PerfectCommsAudio.exe` helper | Native Linux helper | Native macOS helper | Android microphone with Starlight fallback and Unity playback |
| Keybinds tab | Yes | Yes | Yes | No (touch buttons) |
| Speaker selector | Yes | Yes | Yes | No (follows the system audio route) |
| Noise Suppression and Echo Cancellation | Yes | Yes | Yes | Yes |
| Automatic Mic Gain | No | No | No | Yes |
| OBS Compatibility Mode and OBS Recording Integration | Yes | No | No | No |

Under Proton or Wine, the helper runs as a native Linux or macOS process, not inside Wine. On native Windows, antivirus can block it; see [Antivirus blocks voice chat](/troubleshooting#antivirus-blocks-voice-chat).

## Mod compatibility and integrations

Perfect Comms runs without MiraAPI, Reactor, or any role mod. Keep the BepInEx, MiraAPI, and Reactor files your modpack supplies. Do not install extra copies. When present, Reactor handles the version check and lists Perfect Comms in its credits.

These are two examples of mods that add role-specific voice rules through the [Perfect Comms API](/api/), not a complete list of compatible mods. The host's [Team Radio settings](/host#team-radio-tab) still control when private channels are available.

### TOU-Mira

[TOU-Mira](https://github.com/AU-Avengers/TOU-Mira) v1.7.0 and later require Perfect Comms v4.1.7 or newer. Perfect Comms v4.1.6 and earlier support TOU-Mira only through v1.6.3. Hosts can configure these rules under **Mod behaviour** in the [TOU MIRA tab](/host#tou-mira-tab).

**Role mutes and hearing effects**

- **Blackmailer:** Blackmailed players are muted during meetings and exile. The host can extend the mute into the next task round.
- **Jailor:** Jailed players are muted during meetings and exile. The Jailor can temporarily let them speak if the host allows it.
- **Parasite:** The controlled player is muted during tasks. The Parasite can hear from both their own position and the victim's.
- **Puppeteer:** The controlled player is muted during tasks. The Puppeteer can hear from the victim's position instead of their own.
- **Swooper:** The Swooper is muted while swooped.
- **Glitch:** Hacked players are muted until the hack ends.
- **Crewpostor:** Impostor hearing rules apply to vents and ghosts. This does not grant access to Impostors Team Radio.
- **Medium:** During tasks, the host can allow the Medium to speak to ghosts, hear them, or both. This is off by default.
- **Eclipsal and Grenadier:** Blinded or flashed players hear muffled voices during tasks.
- **Hypnotist:** Hypnotized players hear muffled voices during Mass Hysteria.

**Team Radio**

- **Impostors:** Use the built-in private Impostors channel.
- **Vampires:** Share a private channel with other Vampires.
- **Lovers:** Each pair gets its own private channel.

### Endless Host Roles (EHR)

[Endless Host Roles v8.1.2](https://github.com/Gurge44/EndlessHostRoles/releases/tag/v8.1.2) includes experimental Perfect Comms integration for IL2CPP builds, not Mono. Use a supported custom server. Perfect Comms leaves EHR's official registration alone. EHR applies its rules through local role information on clients running EHR. Don't assume clients without EHR have the same role-specific voice restrictions.

**Role mutes**

- **Silencer:** Silenced players are muted during meetings and exile.
- **Venerer:** The Venerer is muted while camouflaged during tasks.
- **Devourer:** Players consumed by the Devourer are muted during tasks.
- **Shadow:** Players camouflaged by Shadow are muted during tasks.

**Other voice interactions**

- EHR chat mutes also mute voice.
- During tasks, invisible players are muted. Global camouflage and time freezes mute all living players.

**Team Radio**

- **Lovers:** EHR adds a **Lovers** channel with an **L** badge outside the lobby while both partners are alive. Perfect Comms matches the [partner IDs reported by EHR v8.1.2](https://github.com/Gurge44/EndlessHostRoles/blob/v8.1.2/Modules/ModCompatibility/PerfectCommsVoiceIntegration.cs) only when each player names the other.

## Connection status messages

Shown above the voice controls when **HUD > Connection status** is on ([HUD tab](/settings#hud-tab)). The trailing dots animate.

| Message | Meaning |
| :--- | :--- |
| **Connecting voice... starting audio** | Your local audio engine is starting. |
| **Connecting voice... syncing session** | Waiting for the lobby's player list or the host's voice settings. |
| **Connecting voice... 3/5 players connected** | Some voice connections are not ready. In a mixed lobby hosted with Perfect Comms, players without the mod are not counted. Hides after 30 seconds while the player list stays the same. |
| **Voice paused** | The new host hasn't provided a Perfect Comms player list. Voice resumes automatically when a Perfect Comms host does. Game chat still works. |
| **Voice unavailable - retrying audio...** | The audio engine failed and is retrying. Also appears during a match. |
| **Antivirus blocked voice chat** / **Antivirus may be blocking voice** | See [Antivirus blocks voice chat](/troubleshooting#antivirus-blocks-voice-chat). |

The starting, syncing, and player-count messages appear only in the lobby.

**Perfect Comms voice is waiting for a confirmed lobby join. Leave and rejoin this lobby.** means exactly that. For other stuck connections, press <kbd>F7</kbd> (10-second cooldown).

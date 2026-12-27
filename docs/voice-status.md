---
description: "Read Perfect Comms speaking, mute, and deafen states from a local app or OBS overlay."
---

# External Voice API

The API gives local apps a read-only view of voice activity. It sends no audio and accepts no controls. To show the built-in overlay, follow [OBS browser source](/obs#voice-status-overlay). You don't need the recording plugin.

## Connect a local app

1. In **Voice settings > Advanced**, turn on **Enable External Voice API**.
2. Choose **Copy token**. Keep the token private. Your app needs it on each connection.
3. Connect to `ws://127.0.0.1:29420/` on the same device. Send one UTF-8 text message within five seconds. Replace `YOUR_TOKEN` with the copied value.

```json
{"type":"auth","token":"YOUR_TOKEN"}
```

The server accepts up to eight connections, including pending handshakes. The authentication message must fit in 512 bytes. Use the exact address above, without query parameters or subprotocols. Native clients should omit `Origin`. Browser clients must come from `http://127.0.0.1:29420`, the built-in overlay's origin. Other websites and local HTML files cannot connect directly.

A successful login adds one to **Connected apps**. Invalid credentials or another command close the socket with code `1008`. **Replace token** disconnects apps and invalidates the previous token and overlay URL. Turning off the API closes the listener.

## Read updates

The first message replaces your entire roster. An empty roster is valid in menus, during transitions, or when the viewer cannot see identities.

```json
{
  "type": "snapshot",
  "version": 1,
  "players": [
    {"id":"a15c","name":"Rin","local":true,"muted":false,"deafened":false,"speaking":true,"level":0.48,"audible":true},
    {"id":"8e10","name":"Max","local":false,"muted":null,"deafened":null,"speaking":false,"level":0,"audible":false}
  ]
}
```

Each delta lists removed IDs and complete records for new or changed players. Remove those IDs first, then replace each listed record by `id`. Keep all other records. On disconnect, clear the roster and authenticate again for a fresh snapshot.

```json
{
  "type": "delta",
  "version": 1,
  "players": [
    {"id":"8e10","name":"Max","local":false,"muted":true,"deafened":false,"speaking":false,"level":0,"audible":false}
  ],
  "removed": ["a15c"]
}
```

| Field | Meaning |
| :--- | :--- |
| `id` | Opaque string for a displayed identity. Never a game or account ID. Examples use shortened IDs. Discard mappings when an ID leaves. |
| `name` | Plain display name. Names can repeat. Render as text, never as HTML. |
| `local` | This is the current player's entry. |
| `muted` | Manual microphone mute, including Push To Mute. Idle Push To Talk and game restrictions do not set this flag. |
| `deafened` | The player's deafen control. This stops playback and capture independently of the manual mute flag. |
| `speaking` | Detected outgoing speech for you, or incoming speech you are allowed to hear for another player. |
| `level` | Activity from `0` to `1`, not a distance or a volume setting. Zero when not speaking. |
| `audible` | Active voice, not permission to hear a silent player. For you, this indicates local mic activity eligible for transmission, not confirmation anyone heard it. |

Remote `muted` and `deafened` are `null` without a fresh, explicit report. Don't treat unknown as muted or unmuted. Players opt in separately with **Share my mute/deafen status** on desktop or Android. They don't need to enable the API. Compatible peers send changes, refresh every three seconds, and drop a report after ten seconds without a refresh. These are self-reports, not proof of microphone or headset state.

Speaking and flag changes don't wait for the level timer. Level-only changes update at most ten times per second per player. Slow readers can miss intermediate transitions, but each delta applies to the last message sent to that reader. Treat this as current state, not an event log.

## Privacy and Discord matching

The overlay follows [identity rules](/api/overlay-privacy). Speech can appear under a safe alias, but the speaker's own flags never transfer to the alias. During tasks, an already public roster entry stays in place so a disappearance doesn't identify a concealed player. The feed doesn't include roles, death state, position, radio channel, routing reasons, lobby code, or game IDs. Silence doesn't tell you why a player can't be heard.

For a combined overlay, let the user map each displayed ID to a Discord account in their companion app. Never match on name alone. Show speaking if either source reports speech. Show muted or deafened only if all connected sources confirm it. Ignore disconnected sources and keep unknown flags unknown. Perfect Comms doesn't access Discord or send data to Fugi.

The [built-in overlay source](https://github.com/artriy/Perfect-Comms/blob/main/Resources/VoiceStatusOverlay.html) shows authentication, updates, removal, and reconnection.

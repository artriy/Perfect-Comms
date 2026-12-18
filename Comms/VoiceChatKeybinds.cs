using System;
using BepInEx.Configuration;
using UnityEngine;

namespace VoiceChatPlugin.VoiceChat;

public static class VoiceChatKeybinds
{
    internal const string ToggleDeafenDisplayName = "Toggle Deafen";
    internal const string ToggleDeafenHelpText =
        "Deafens or undeafens Perfect Comms. Deafening mutes voice playback and pauses microphone transmission.";

    private static VoiceKeybind[] _allBindings = Array.Empty<VoiceKeybind>();
    internal static VoiceKeybind[] AllBindings => _allBindings;

    internal static void RestoreDefaults()
    {
        foreach (var binding in _allBindings)
            binding.RestoreDefault();
    }

    public static VoiceKeybind ToggleMute { get; private set; } = null!;
    public static VoiceKeybind PushToMute { get; private set; } = null!;
    public static VoiceKeybind TeamRadio { get; private set; } = null!;
    public static VoiceKeybind CycleTeamRadioChannel { get; private set; } = null!;
    public static VoiceKeybind ImpostorRadio => TeamRadio;
    public static VoiceKeybind PushToTalk { get; private set; } = null!;
    public static VoiceKeybind ToggleMicMode { get; private set; } = null!;
    public static VoiceKeybind ToggleSpeaker { get; private set; } = null!;
    public static VoiceKeybind VolumeMenu { get; private set; } = null!;
    public static VoiceKeybind AliveLouderDeadQuieter { get; private set; } = null!;
    public static VoiceKeybind AliveQuieterDeadLouder { get; private set; } = null!;
    public static VoiceKeybind LocalVoiceRefresh { get; private set; } = null!;
    public static VoiceKeybind OpenVoiceMenu { get; private set; } = null!;
    public static VoiceKeybind OpenHostVoiceSettings { get; private set; } = null!;

    public static void Initialize(ConfigFile config)
    {
        const string s = "Keybinds";
        ToggleMute = new VoiceKeybind(config, s, "Mute / Unmute Mic", KeyCode.RightAlt,
            KeyCode.None, VoiceModifierMatch.Exact,
            helpText: "Toggles whether your microphone sends voice.");
        // Preserve the original persisted key so existing preview-build bindings survive the rename.
        PushToMute = new VoiceKeybind(
            config, s, "Push To Mute", "Hold To Mute", KeyCode.None,
            helpText: "Mutes your microphone only while the key is held; releasing restores your previous mute state.");
        TeamRadio = new VoiceKeybind(config, s, "Team Radio (Hold)", KeyCode.V,
            helpText: "While held, transmits over your selected private team channel when your role and the host settings allow it.");
        CycleTeamRadioChannel = new VoiceKeybind(config, s, "Cycle Team Radio Channel", KeyCode.G,
            helpText: "Cycles through the built-in and mod-registered team-radio channels available to you.");
        PushToTalk = new VoiceKeybind(config, s, "Push To Talk (Hold)", KeyCode.C,
            helpText: "While held, transmits your microphone when Mic Mode is set to Push To Talk.");
        ToggleMicMode = new VoiceKeybind(config, s, "Toggle Open Mic / Push To Talk", KeyCode.None,
            helpText: "Switches your microphone between Open Mic and Push To Talk mode.");
        // Keep the pre-v4 persisted key so the clearer deafen label does not reset existing binds.
        ToggleSpeaker = new VoiceKeybind(
            config, s, ToggleDeafenDisplayName, "Toggle Speaker", KeyCode.RightControl,
            ToggleDeafenHelpText);
        VolumeMenu = new VoiceKeybind(
            config, s, "Player Volumes", KeyCode.B, KeyCode.LeftShift, VoiceModifierMatch.EitherSide,
            helpText: "Opens the local per-player volume mixer. Its adjustments affect only what you hear.");
        AliveLouderDeadQuieter = new VoiceKeybind(
            config, s, "Alive Louder / Dead Quieter (Hold)", KeyCode.None,
            helpText: "While held, applies this binding's configured Alive and Dead volume levels. Releasing restores both groups to 100%. If both mix bindings are held, neither profile is applied.");
        AliveQuieterDeadLouder = new VoiceKeybind(
            config, s, "Alive Quieter / Dead Louder (Hold)", KeyCode.None,
            helpText: "While held, applies this binding's separately configured Alive and Dead volume levels. Releasing restores both groups to 100%. If both mix bindings are held, neither profile is applied.");
        LocalVoiceRefresh = new VoiceKeybind(config, s, "Refresh Voice Connection", KeyCode.F7,
            helpText: "Rejoins only your local voice session to repair stuck audio. It has a 10-second cooldown.");
        RemoveRetiredHostRefreshBindings(config, s);
        OpenVoiceMenu = new VoiceKeybind(config, s, "Open Voice Menu", KeyCode.F10,
            helpText: "Opens or closes this local Perfect Comms settings menu.");
        OpenHostVoiceSettings = new VoiceKeybind(config, s, "Open Host Voice Settings", KeyCode.F11,
            helpText: "Opens the host-only voice rules for the current lobby. It does nothing if you are not the host.");
        _allBindings = new[]
        {
            ToggleMute,
            PushToMute,
            TeamRadio,
            CycleTeamRadioChannel,
            PushToTalk,
            ToggleMicMode,
            ToggleSpeaker,
            VolumeMenu,
            AliveLouderDeadQuieter,
            AliveQuieterDeadLouder,
            LocalVoiceRefresh,
            OpenVoiceMenu,
            OpenHostVoiceSettings,
        };

        var rightModifierDefaultsMigrated = config.Bind(s, "RightModifierDefaultsMigrated", false,
            new ConfigDescription("Internal one-time flag: changed Mute and deafen to standalone right-side modifiers. Do not edit."));
        if (!rightModifierDefaultsMigrated.Value)
        {
            ToggleMute.SetBinding(KeyCode.RightAlt, KeyCode.None, VoiceModifierMatch.Exact);
            ToggleSpeaker.SetBinding(KeyCode.RightControl, KeyCode.None, VoiceModifierMatch.Exact);
            rightModifierDefaultsMigrated.Value = true;
        }

        var playerVolumeShiftDefaultMigrated = config.Bind(s, "PlayerVolumeShiftDefaultMigrated", false,
            new ConfigDescription("Internal one-time flag: changed the untouched Player Volumes default from B to Shift+B. Do not edit."));
        if (!playerVolumeShiftDefaultMigrated.Value)
        {
            if (ShouldMigratePlayerVolumeDefault(VolumeMenu.Value, VolumeMenu.Modifier))
                VolumeMenu.SetModifier(KeyCode.LeftShift, VoiceModifierMatch.EitherSide);
            playerVolumeShiftDefaultMigrated.Value = true;
        }
    }

    internal static bool ShouldMigratePlayerVolumeDefault(KeyCode key, KeyCode modifier)
        => key == KeyCode.B && modifier == KeyCode.None;

    private static void RemoveRetiredHostRefreshBindings(ConfigFile config, string section)
    {
        foreach (var key in new[] { "Refresh Voice Connections (Host)", "Refresh Host Voice Connection" })
        {
            var primary = config.Bind(section, key, KeyCode.None,
                new ConfigDescription("Retired host-wide voice refresh binding."));
            PerfectCommsConfigStore.Remove(config, primary.Definition);

            var modifier = config.Bind(section, key + " Modifier", KeyCode.None,
                new ConfigDescription("Retired host-wide voice refresh modifier."));
            PerfectCommsConfigStore.Remove(config, modifier.Definition);

            var modifierMatch = config.Bind(section, key + " Modifier Match", VoiceModifierMatch.Exact,
                new ConfigDescription("Retired host-wide voice refresh modifier matching mode."));
            PerfectCommsConfigStore.Remove(config, modifierMatch.Definition);
        }
    }

    internal static bool HasConfiguredChordUsingModifier(
        KeyCode modifier,
        VoiceKeybind except)
    {
        foreach (var bind in _allBindings)
        {
            if (ReferenceEquals(bind, except) || bind.Value == KeyCode.None
                || bind.Modifier == KeyCode.None) continue;
            if (bind.MatchesModifierKey(modifier)) return true;
        }
        return false;
    }

    internal static bool HasActiveChordUsingModifier(
        KeyCode modifier,
        VoiceKeybind except)
    {
        foreach (var bind in _allBindings)
        {
            if (ReferenceEquals(bind, except) || bind.Value == KeyCode.None
                || bind.Modifier == KeyCode.None) continue;
            if (bind.MatchesModifierKey(modifier) && bind.IsPrimaryHeldRaw()) return true;
        }
        return false;
    }

    internal static bool HasActiveChordForPrimary(
        KeyCode primary,
        VoiceKeybind except)
    {
        foreach (var bind in _allBindings)
        {
            if (ReferenceEquals(bind, except) || bind.Value != primary
                || bind.Modifier == KeyCode.None) continue;
            if (bind.IsModifierSatisfied()) return true;
        }
        return false;
    }
}

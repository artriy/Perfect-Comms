using BepInEx;
using BepInEx.Configuration;
using PerfectComms.Api;
using VoiceChatPlugin.VoiceChat;
using Xunit;

[CollectionDefinition("Host settings reset", DisableParallelization = true)]
public sealed class HostSettingsResetCollection { }

[Collection("Host settings reset")]
public sealed class HostSettingsResetTests : IDisposable
{
    private static readonly BepInPlugin Metadata = new("tests.host.reset", "Host reset", "1.0.0");
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public void ResetPersistsHiddenRulesAndListingWithoutChangingPersonalPreferences()
    {
        var instance = new ConfigFile(Path.Combine(_root.FullName, "instance.cfg"), false, Metadata);
        using var store = PerfectCommsConfigStore.Open(instance, Metadata, _root.FullName,
            _ => { }, message => throw new Xunit.Sdk.XunitException(message));
        var rules = new VoiceChatGameOptions(store.Config);
        var mute = store.Config.Bind("Audio", "StartMuted", false);
        var volume = store.Config.Bind("Player volumes", "Player", 1f);
        store.CompleteInitialization();
        mute.Value = true;
        volume.Value = 0.45f;
        rules.PublicVoiceLobby.Value = true;
        rules.MaxChatDistance.Value = 18f;
        rules.FalloffMode.Value = (int)VoiceFalloffMode.Linear;
        rules.GracePeriodSeconds.Value = 12f;
        rules.TeamRadio.Value = false;
        rules.TeamRadioImpostors.Value = false;
        rules.TeamRadioInTasks.Value = false;
        rules.ImpostorsTalkAcrossDeathInMeetings.Value = false;

        Assert.True(rules.ResetHostSettings());

        var saved = new ConfigFile(store.Path, false, Metadata);
        var restored = new VoiceChatGameOptions(saved);
        var defaults = VoiceRoomSettingsSnapshot.Defaults;
        Assert.False(restored.PublicVoiceLobby.Value);
        Assert.Equal(defaults.MaxChatDistance, restored.MaxChatDistance.Value);
        Assert.Equal(defaults.FalloffMode, restored.FalloffMode.Value);
        Assert.Equal(defaults.GracePeriodSeconds, restored.GracePeriodSeconds.Value);
        Assert.True(restored.TeamRadio.Value);
        Assert.True(restored.TeamRadioImpostors.Value);
        Assert.True(restored.TeamRadioInTasks.Value);
        Assert.True(restored.ImpostorsTalkAcrossDeathInMeetings.Value);
        Assert.True(saved.Bind("Audio", "StartMuted", false).Value);
        Assert.Equal(0.45f, saved.Bind("Player volumes", "Player", 1f).Value);
    }

    [Fact]
    public void WallEffectIsHiddenWithoutDiscardingTheChoiceWhenWallsAreOff()
    {
        var config = new ConfigFile(Path.Combine(_root.FullName, "walls.cfg"), false, Metadata);
        var rules = new VoiceChatGameOptions(config);
        rules.OcclusionMode.Value = (int)VoiceOcclusionMode.SoftMuffle;
        rules.WallsBlockSound.Value = false;
        Assert.False(rules.OcclusionMode.IsVisible);
        Assert.True(rules.OnlyHearInSight.IsVisible);

        rules.WallsBlockSound.Value = true;
        Assert.True(rules.OcclusionMode.IsVisible);
        Assert.Equal((int)VoiceOcclusionMode.SoftMuffle, rules.OcclusionMode.Value);
    }

    [Fact]
    public void ModOnlyResetPublishesRegisteredDefaultsEvenForHiddenOptions()
    {
        string id = $"tests.reset.{Guid.NewGuid():N}";
        var previous = VoiceModConfigPersistence.Config;
        string path = Path.Combine(_root.FullName, "mods.cfg");
        void Register()
        {
            PerfectCommsApi.RegisterModTab(id, "Test rules");
            PerfectCommsApi.RegisterHostOption(id, new VoiceHostOption("enabled", "Enabled", true));
            PerfectCommsApi.RegisterHostEnumOption(id, new VoiceHostEnumOption("mode", "Mode", 1, ["Off", "On"]));
            PerfectCommsApi.RegisterHostNumberOption(id, new VoiceHostNumberOption("range", "Range", 3f, 1f, 5f, 0.5f)
            {
                Visible = _ => false
            });
        }
        try
        {
            var config = new ConfigFile(path, false, Metadata);
            VoiceModConfigPersistence.Config = config;
            var rules = new VoiceChatGameOptions(config);
            Register();
            string enabled = VoiceModRegistry.Compose(id, "enabled");
            string mode = VoiceModRegistry.Compose(id, "mode");
            string range = VoiceModRegistry.Compose(id, "range");
            VoiceModRegistry.SetBoolValue(enabled, false);
            VoiceModRegistry.SetEnumValue(mode, 0);
            VoiceModRegistry.SetNumberValue(range, 4.5f);
            int before = VoiceModRegistry.OptionRevision;

            Assert.True(rules.ResetHostSettings());

            Assert.NotEqual(before, VoiceModRegistry.OptionRevision);
            var synced = VoiceModRegistry.SyncedValues().ToArray();
            Assert.Contains((VoiceModRegistry.KeyHash(enabled), false, 1), synced);
            Assert.Contains((VoiceModRegistry.KeyHash(mode), true, 1), synced);
            Assert.Equal(3f, VoiceModRegistry.GetNumberValue(range));
            PerfectCommsApi.Unregister(id);
            VoiceModConfigPersistence.Config = new ConfigFile(path, false, Metadata);
            Register();
            Assert.True(VoiceModRegistry.GetBoolValue(enabled));
            Assert.Equal(1, VoiceModRegistry.GetEnumValue(mode));
            Assert.Equal(3f, VoiceModRegistry.GetNumberValue(range));
        }
        finally
        {
            PerfectCommsApi.Unregister(id);
            VoiceModConfigPersistence.Config = previous;
        }
    }
}

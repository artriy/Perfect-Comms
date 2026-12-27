using System.Buffers.Binary;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using VoiceChatPlugin;
using VoiceChatPlugin.VoiceChat;
using Xunit;

public sealed class VoiceNetworkPolicyTests
{
    private enum KnownCalls { Bomb = 203, Changeling = 205, Doomsayer = 209, Last = 246 }
    private enum ConflictingCalls : byte { Claimed = VoiceRpc.StandaloneId }

    [Fact]
    public void OnlyTheKnownNonConflictingEhrReceiverCanShareStandaloneDispatch()
    {
        const string receiver = "EHR.Modules.RPCHandlerPatch";
        Assert.True(VoiceNetworkPolicy.CompatibleForeignReceiver(false, receiver, typeof(KnownCalls)));
        Assert.False(VoiceNetworkPolicy.CompatibleForeignReceiver(false, receiver, typeof(ConflictingCalls)));
        Assert.False(VoiceNetworkPolicy.CompatibleForeignReceiver(false, receiver, typeof(int)));
        Assert.False(VoiceNetworkPolicy.CompatibleForeignReceiver(false, receiver, null));
        Assert.False(VoiceNetworkPolicy.CompatibleForeignReceiver(false, "Unknown.RPCHandlerPatch", typeof(KnownCalls)));
        Assert.False(VoiceNetworkPolicy.CompatibleForeignReceiver(true, receiver, typeof(KnownCalls)));
        Assert.False(VoiceNetworkPolicy.CompatibleForeignReceiver(false, null, null));
    }

    [Fact]
    public void TouMiraUsesOnlyANegotiatedReactorServerWithoutRawFallback()
    {
        foreach (var region in Enum.GetValues<VoiceRegion>())
        {
            foreach (bool supported in new[] { false, true })
            {
                var policy = VoiceNetworkPolicy.Choose(region, true, supported, false, true, true, false, false);
                bool allowed = supported && region is VoiceRegion.Modded or VoiceRegion.Other;
                Assert.Equal(allowed ? VoiceNetworkMode.Reactor : VoiceNetworkMode.Disabled, policy.Mode);
                Assert.Equal(allowed, string.IsNullOrEmpty(policy.Reason));
            }
        }
        Assert.Equal(VoiceNetworkMode.Disabled, VoiceNetworkPolicy.Choose(VoiceRegion.Modded,
            true, false, true, false, false, true, false).Mode);
        Assert.False(VoiceJoinGuard.AreCriticalHooksRegistered(true, true, false, true, true, true));
        Assert.True(VoiceJoinGuard.AreCriticalHooksRegistered(true, true, true, false, false, true));
    }

    [Fact]
    public void OnlyHostingRequiresOptInAndGuestsWaitForConfirmationEvenWithASavedHostingPreference()
    {
        foreach (bool host in new[] { false, true })
        foreach (bool optedIn in new[] { false, true })
        foreach (bool registered in new[] { false, true })
        foreach (bool otherMod in new[] { false, true })
        foreach (bool compatible in new[] { false, true })
        {
            var policy = VoiceNetworkPolicy.Choose(VoiceRegion.Official, false, false, compatible,
                optedIn, otherMod, host, registered);
            var expected = !compatible || otherMod ? VoiceNetworkMode.Disabled
                : !host ? VoiceNetworkMode.AwaitingHost
                : optedIn && registered ? VoiceNetworkMode.Registered : VoiceNetworkMode.Disabled;
            Assert.Equal(expected, policy.Mode);
            Assert.Equal(compatible && !otherMod && (!host || !optedIn || registered), string.IsNullOrEmpty(policy.Reason));
        }
    }

    [Fact]
    public void OfficialGuestsRequireASentRequestAndAFreshActiveReplyEvenIfListedAsActive()
    {
        var host = new VoiceRoster();
        host.Promote(3, true, false);
        host.Admit(7, true);
        VoiceOfficialGuest? pending = null;
        Assert.False(VoiceOfficialGuest.Accept(ref pending, host, 7, Guid.Empty, 100));
        var invitation = Assert.IsType<VoiceOfficialGuest>(pending);
        Assert.True(invitation.Due(100));
        invitation.RecordAttempt(100, false);
        Assert.False(invitation.Due(349));
        Assert.True(invitation.Due(350));
        Assert.True(VoiceRoster.TryDecode(host.Encode(11), 11, 3, 7, true, out var active));
        Assert.True(active.Confirm(7));
        Assert.False(VoiceOfficialGuest.Accept(ref pending, active, 7, invitation.RequestId, 350));
        invitation.RecordAttempt(350, true);
        Assert.False(VoiceOfficialGuest.Accept(ref pending, host, 7, invitation.RequestId, 400));
        Assert.False(VoiceOfficialGuest.Accept(ref pending, active, 7, Guid.Empty, 500));
        Assert.Same(invitation, pending);
        Assert.False(invitation.Due(2349));
        Assert.True(invitation.Due(2350));
        Assert.False(VoiceOfficialGuest.Accept(ref pending, active, 7, Guid.NewGuid(), 2351));
        Assert.True(VoiceOfficialGuest.Accept(ref pending, active, 7, invitation.RequestId, 2352));
        Assert.Null(pending);
        Assert.False(VoiceOfficialGuest.Accept(ref pending, active, 7, invitation.RequestId, 2353));
        Assert.Null(pending);
    }

    [Fact]
    public void HostSwitchExpiryAndRejoiningTheSameCodeInvalidatePendingOfficialReplies()
    {
        var host = new VoiceRoster();
        host.Promote(3, true, false);
        host.Admit(7, true);
        Assert.True(host.Confirm(7));
        VoiceOfficialGuest? pending = null;
        Assert.False(VoiceOfficialGuest.Accept(ref pending, host, 3, Guid.Empty, 0));
        Assert.False(VoiceOfficialGuest.Accept(ref pending, host, 9, Guid.Empty, 0));
        Assert.Null(pending);
        Assert.False(VoiceOfficialGuest.Accept(ref pending, host, 7, Guid.Empty, 0));
        var first = Assert.IsType<VoiceOfficialGuest>(pending);
        first.RecordAttempt(0, true);
        Assert.False(VoiceOfficialGuest.Accept(ref pending, host, 7, Guid.Empty, 9999));
        Assert.False(first.Due(10000));
        Assert.False(VoiceOfficialGuest.Accept(ref pending, host, 7, first.RequestId, 10000));
        Assert.Null(pending);
        Assert.False(VoiceOfficialGuest.Accept(ref pending, host, 7, Guid.Empty, 10001));
        var second = Assert.IsType<VoiceOfficialGuest>(pending);
        second.RecordAttempt(10002, true);
        Assert.False(VoiceOfficialGuest.Accept(ref pending, host, 7, first.RequestId, 10003));
        var next = new VoiceRoster();
        next.Promote(5, true, true);
        next.Admit(7, true);
        Assert.True(next.Confirm(7));
        Assert.False(VoiceOfficialGuest.Accept(ref pending, next, 7, Guid.Empty, 10004));
        var migrated = Assert.IsType<VoiceOfficialGuest>(pending);
        Assert.Equal(5, migrated.HostId);
        migrated.RecordAttempt(10005, true);
        Assert.False(VoiceOfficialGuest.Accept(ref pending, next, 7, second.RequestId, 10006));
        Assert.True(VoiceOfficialGuest.Accept(ref pending, next, 7, migrated.RequestId, 10007));
    }

    [Fact]
    public void OfficialGuestRejectsChangedSeatsAtTheSameRevisionAndSupersededRosters()
    {
        var host = new VoiceRoster();
        host.Promote(3, true, false);
        host.Admit(7, true);
        VoiceOfficialGuest? pending = null;
        Assert.False(VoiceOfficialGuest.Accept(ref pending, host, 7, Guid.Empty, 1));
        var join = Assert.IsType<VoiceOfficialGuest>(pending);
        join.RecordAttempt(2, true);
        var changed = host.Encode(11);
        changed[^1] = 1;
        Assert.True(VoiceRoster.TryDecode(changed, 11, 3, 7, true, out var conflict));
        Assert.False(VoiceOfficialGuest.Accept(ref pending, conflict, 7, join.RequestId, 3));
        host.Admit(8, true);
        Assert.True(VoiceRoster.TryDecode(host.Encode(11), 11, 3, 7, true, out var newer));
        Assert.False(VoiceOfficialGuest.Accept(ref pending, newer, 7, Guid.Empty, 4));
        Assert.False(VoiceOfficialGuest.Accept(ref pending, conflict, 7, join.RequestId, 5));
        Assert.True(host.Confirm(7));
        Assert.True(VoiceOfficialGuest.Accept(ref pending, host, 7, join.RequestId, 6));
    }

    [Fact]
    public void ExistingPlayersKeepNormalMatchmakingUntilTheyOptInAndTheirChoiceSurvivesReload()
    {
        var root = Directory.CreateTempSubdirectory();
        float softness = VoiceAudioOcclusion.ProximitySoftness01;
        try
        {
            var filename = Path.Combine(root.FullName, "settings.cfg");
            var metadata = new BepInPlugin(VoiceChatPluginMain.Id, "Perfect Comms", VoiceChatPluginMain.Version);
            File.WriteAllText(filename, "[Audio]\nStartMuted = true\n");
            var config = new ConfigFile(filename, false, metadata);
            var settings = new VoiceChatLocalSettings(config);
            Assert.False(settings.OfficialVoiceLobbies.Value);
            Assert.Equal(string.Empty, settings.CustomVoiceMatchmaker.Value);
            settings.OfficialVoiceLobbies.Value = true;
            settings.CustomVoiceMatchmaker.Value = "voice.example";
            config.Save();
            var saved = new VoiceChatLocalSettings(new ConfigFile(filename, false, metadata));
            Assert.True(saved.OfficialVoiceLobbies.Value);
            Assert.True(saved.StartMuted.Value);
            Assert.Equal(VoiceRegion.Modded, VoiceNetworkPolicy.Classify("https://voice.example",
                saved.CustomVoiceMatchmaker.Value));
        }
        finally
        {
            VoiceAudioOcclusion.ProximitySoftness01 = softness;
            root.Delete(true);
        }
    }

    [Fact]
    public void HostRequestMustBeReliableExactlyFramedAndEndWithOurGuid()
    {
        byte[] message = [1, 0, 0, 0, 0, 25, 3, 7, 8, 9, 0, 0, 0, 0, 0, .. new Guid(VoiceOfficialRegistration.Id).ToByteArray()];
        BinaryPrimitives.WriteUInt16LittleEndian(message.AsSpan(3), (ushort)(message.Length - 6));
        Assert.True(VoiceOfficialRegistration.IsHostMessage(message));
        for (int size = 0; size < message.Length; size++)
            Assert.False(VoiceOfficialRegistration.IsHostMessage(message.AsSpan(0, size)));
        foreach (int offset in new[] { 0, 3, 4, 5, message.Length - 16, message.Length - 1 })
        {
            message[offset] ^= 1;
            Assert.False(VoiceOfficialRegistration.IsHostMessage(message));
            message[offset] ^= 1;
        }
        Assert.False(VoiceOfficialRegistration.IsHostMessage([.. message, 0]));
        message[5] = 0;
        Assert.False(VoiceOfficialRegistration.IsHostMessage(message));
    }

    [Fact]
    public void OnlySupportedMatchmakersEnableStandaloneAndOfficialNamesCannotBecomePrivateOverrides()
    {
        foreach (var endpoint in new[] { "https://au-eu.duikbo.at:443/", "au-as.duikbo.at", "WWW.AUMODS.ORG", "www.aumods.us" })
            Assert.Equal(VoiceRegion.Modded, VoiceNetworkPolicy.Classify(endpoint, null));
        Assert.Equal(VoiceRegion.Official, VoiceNetworkPolicy.Classify("https://matchmaker.among.us", "matchmaker.among.us"));
        Assert.Equal(VoiceRegion.Official, VoiceNetworkPolicy.Classify("na.among.us.:443", null));
        Assert.Equal(VoiceRegion.Other, VoiceNetworkPolicy.Classify("na.among.us.test", null));
        Assert.Equal(VoiceRegion.Other, VoiceNetworkPolicy.Classify("au-eu.duikbo.at.invalid", null));
        Assert.Equal(VoiceRegion.Other, VoiceNetworkPolicy.Classify("192.0.2.10:22023", "192.0.2.1"));
        Assert.Equal(VoiceRegion.Modded, VoiceNetworkPolicy.Classify("192.0.2.10:22023", "192.0.2.10"));
        Assert.Equal(VoiceRegion.Modded, VoiceNetworkPolicy.Classify("https://private.example:443/", "PRIVATE.EXAMPLE"));
        Assert.Equal(VoiceRegion.Unknown, VoiceNetworkPolicy.Classify("https://au-eu.duikbo.at@example.test", null));
        Assert.Equal(VoiceRegion.Unknown, VoiceNetworkPolicy.Classify("not a server", null));
        Assert.Equal(VoiceRegion.Unknown, VoiceNetworkPolicy.Classify(null, null));
        foreach (var region in new[] { VoiceRegion.Unknown, VoiceRegion.Other, VoiceRegion.Modded })
        foreach (bool compatible in new[] { false, true })
        {
            var policy = VoiceNetworkPolicy.Choose(region, false, false, compatible, true, true, true, true);
            Assert.Equal(region == VoiceRegion.Modded && compatible ? VoiceNetworkMode.Standalone : VoiceNetworkMode.Disabled,
                policy.Mode);
        }
    }

    [Fact]
    public void SceneClassificationUsesTheCompleteOriginalMessageEvenAfterAnotherReaderHasReadTheScene()
    {
        var version = Encoding.UTF8.GetBytes(VoiceChatPluginMain.Version);
        byte[] frame = [7, 5, .. "LobbyPCV1"u8, (byte)version.Length, .. version];
        byte[] buffer = [99, 88, .. frame, 77];
        var original = buffer.ToArray();
        foreach (int position in new[] { 0, 1, 7, frame.Length })
        {
            Assert.True(VoiceRpc.ValidReaderRange(2, frame.Length, position, buffer.Length, VoiceJoinAdmission.MaxFrameBytes));
            var admission = VoiceJoinAdmission.ClassifyScene(buffer.AsSpan(2, frame.Length), VoiceChatPluginMain.Version);
            Assert.True(admission.Installed);
            Assert.Equal(7, admission.ClientId);
        }
        Assert.Equal(original, buffer);
        var previous = VoiceJoinAdmission.ClassifyScene("\u0007\u0005LobbyPCV1\u00054.2.0"u8, VoiceChatPluginMain.Version);
        Assert.False(previous.Allowed(true));
        Assert.False(previous.Allowed(false));
        var foreign = VoiceJoinAdmission.ClassifyScene("\u0007\u0005Lobbyother"u8, VoiceChatPluginMain.Version);
        Assert.True(foreign.Allowed(false));
        Assert.False(foreign.Installed);
    }

    [Fact]
    public void PassiveGuestsDoNotProbeVanillaOrForeignHostsAndNeverPromotePendingSeats()
    {
        var guest = new VoiceRoster();
        Assert.False(guest.CanRequestFrom(VoiceNetworkMode.Standalone, 7, 8, false));
        Assert.False(guest.CanRequestFrom(VoiceNetworkMode.Registered, 7, 8, true));
        Assert.False(guest.CanRequestFrom(VoiceNetworkMode.AwaitingHost, 7, 8, true));
        Assert.False(guest.CanUseLocalRules(VoiceNetworkMode.AwaitingHost, false));
        Assert.False(guest.CanRequestFrom(VoiceNetworkMode.Disabled, 7, 8, true));
        Assert.True(guest.CanRequestFrom(VoiceNetworkMode.Reactor, 7, 8, false));
        Assert.False(guest.CanRequestFrom(VoiceNetworkMode.Reactor, -1, 8, true));
        Assert.False(guest.CanRequestFrom(VoiceNetworkMode.Reactor, 8, 8, true));
        Assert.True(guest.CanUseLocalRules(VoiceNetworkMode.Standalone, false));
        Assert.False(guest.CanUseLocalRules(VoiceNetworkMode.Standalone, true));
        Assert.False(guest.CanUseLocalRules(VoiceNetworkMode.Registered, false));
        Assert.False(guest.CanUseLocalRules(VoiceNetworkMode.Reactor, false));
        var host = new VoiceRoster();
        host.Promote(7, true, false);
        host.Admit(8, true);
        host.Admit(9, true);
        Assert.True(VoiceRoster.TryDecode(host.Encode(-6), -6, 7, 8, true, out var initial));
        Assert.False(initial.Active(8));
        Assert.True(initial.CanRequestFrom(VoiceNetworkMode.Registered, 7, 8, false));
        Assert.False(initial.CanRequestFrom(VoiceNetworkMode.Standalone, 9, 8, false));
        Assert.True(host.Confirm(8));
        Assert.True(host.Confirm(9));
        Assert.True(VoiceRoster.TryDecode(host.Encode(-6), -6, 7, 8, true, out var confirmed));
        Assert.True(confirmed.CanReplace(initial));
        Assert.False(initial.CanReplace(confirmed));
        Assert.True(confirmed.CanRequestFrom(VoiceNetworkMode.Standalone, 9, 8, false));
        confirmed.RemoveDeparted(7);
        Assert.False(confirmed.CanUseLocalRules(VoiceNetworkMode.Standalone, false));
        Assert.False(confirmed.CanRequestFrom(VoiceNetworkMode.Registered, 7, 8, false));
        Assert.False(host.CanReplace(confirmed));
        confirmed.Promote(8, true, true);
        Assert.True(confirmed.Active(9));
        confirmed.RemoveDeparted(9);
        confirmed.Admit(9, true);
        Assert.False(confirmed.Active(9));
    }
}

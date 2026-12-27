using VoiceChatPlugin.VoiceChat;
using Xunit;

public sealed class VoiceStatusProjectionTests
{
    private static readonly VoicePlayerSnapshot Me = Player(1, 501, "One") with { IsLocal = true };
    private static readonly VoicePlayerSnapshot Other = Player(2, 502, "Two");
    private static readonly VoicePlayerSnapshot Alias = Player(3, 503, "Three");
    private static readonly VoiceLocalOverlayState Local = new(false, false, 0.8f, false, true, true);
    private static readonly VoiceRemoteOverlayState Heard = new(2, "Transport name", 0.8f, true, true, VoiceProximityReason.Proximity);
    private static readonly VoiceGameStateSnapshot Room = new(VoiceGamePhase.Tasks, 0, 501, 501, 1, null, 1f,
        false, -1, null, new[] { Me, Other }, false, false, 0, 0, AuthenticatedRosterAvailable: true);

    private static VoicePlayerSnapshot Player(byte id, int client, string name) => default(VoicePlayerSnapshot) with
    {
        PlayerId = id, ClientId = client, PlayerName = name, IsVisible = true, IsAuthenticatedClient = true
    };

    private static VoiceIdentityPrivacyResolution Normal(byte id, VoiceGamePhase phase)
        => new(id, VoiceIdentityPrivacyDecision.Normal, id);

    private static VoiceStatusProjection Projection() => new((_, _, _) => new VoiceStatusPeer(null, .6f), Normal);

    [Fact]
    public void LocalFlagsAreIndependentOfPttAndOnlyAnActiveMicCanSpeak()
    {
        var projection = Projection();
        var idle = projection.Project(1, Room, Local, [], false, 10).Single(p => p.Local);
        Assert.False(idle.Muted);
        Assert.False(idle.Deafened);
        Assert.False(idle.Speaking);
        Assert.Equal(0f, idle.Level);
        var open = Local with { IsSpeaking = true };
        var active = projection.Project(1, Room, open, [], false, 11).Single(p => p.Local);
        Assert.True(active.Speaking);
        Assert.Equal(.8f, active.Level);
        Assert.Equal(idle.Id, active.Id);
        foreach (var blocked in new[] { open with { IsMuted = true }, open with { IsDeafened = true }, open with { MicrophoneAvailable = false } })
        {
            var row = projection.Project(1, Room, blocked, [], false, 12).Single(p => p.Local);
            Assert.Equal(blocked.IsMuted, row.Muted);
            Assert.Equal(blocked.IsDeafened, row.Deafened);
            Assert.False(row.Speaking);
            Assert.False(row.Audible);
            Assert.Equal(0f, row.Level);
        }
    }

    [Fact]
    public void OnlyActiveAudiblePlaybackExportsActivityAndNoEligibilitySignalRemainsWhenSilent()
    {
        var projection = Projection();
        var heard = projection.Project(1, Room, Local, [Heard], false, 100).Single(p => !p.Local);
        Assert.True(heard.Audible && heard.Speaking);
        Assert.Equal(.6f, heard.Level);
        Assert.Null(heard.Muted);
        Assert.Null(heard.Deafened);
        foreach (var remote in new[] { Heard with { IsAudible = false }, Heard with { IsSpeaking = false } })
        {
            var silent = projection.Project(1, Room, Local, [remote], false, 101).Single(p => !p.Local);
            Assert.Equal(heard with { Speaking = false, Audible = false, Level = 0 }, silent);
        }
        foreach (var listener in new[] { Local with { IsDeafened = true }, Local with { SpeakerAvailable = false } })
        {
            var silent = projection.Project(1, Room, listener, [Heard], false, 102).Single(p => !p.Local);
            Assert.False(silent.Speaking);
            Assert.Equal(0f, silent.Level);
        }
    }

    [Fact]
    public void ANewRouteCannotExposeAnOldUnheardSample()
    {
        var playback = new VoiceStatusPlayback();
        playback.SetRoute(2, false);
        playback.ObserveLevel();
        playback.SetRoute(2, true);
        Assert.False(playback.HasLevel(2));
        playback.ObserveLevel();
        Assert.True(playback.HasLevel(2));
        Assert.False(playback.HasLevel(3));
        playback.SetRoute(2, false);
        playback.SetRoute(2, true);
        Assert.False(playback.HasLevel(2));
        playback.ObserveLevel();
        playback.SetRoute(3, true);
        Assert.False(playback.HasLevel(3));
    }

    [Fact]
    public void LevelsAreBoundedAndThrottledWithoutDelayingMuteOrSpeechEdges()
    {
        var peer = new VoiceStatusPeer(new(false, false), 1.5f);
        var projection = new VoiceStatusProjection((_, _, _) => peer, Normal);
        VoiceStatusPlayer[] Read(long now) => projection.Project(1, Room, Local, [Heard], false, now);
        var first = Read(0);
        Assert.Equal(1, first.Single(p => !p.Local).Level);
        peer = peer with { PlaybackLevel = .2f };
        Assert.Same(first, Read(99));
        Assert.Equal(.2f, Read(100).Single(p => !p.Local).Level);
        peer = new VoiceStatusPeer(new(true, false), 0f);
        var muted = Read(101).Single(p => !p.Local);
        Assert.True(muted.Muted);
        Assert.False(muted.Deafened);
        Assert.False(muted.Speaking);
        peer = new VoiceStatusPeer(new(false, true), float.NaN);
        var deafened = Read(102).Single(p => !p.Local);
        Assert.True(deafened.Deafened);
        Assert.Equal(0f, deafened.Level);
        peer = new VoiceStatusPeer(null, .7f);
        var unshared = Read(103).Single(p => !p.Local);
        Assert.Null(unshared.Deafened);
        Assert.Null(unshared.Muted);
        Assert.True(unshared.Speaking);
        Assert.Equal(.7f, unshared.Level);
        Assert.Equal(1, first.Single(p => !p.Local).Level);
    }

    [Fact]
    public void AliasCollisionsUseOnePublicIdentityAndNeverTransferSourceFlags()
    {
        var projection = new VoiceStatusProjection((_, id, _) => id == 2
            ? new VoiceStatusPeer(new(true, true), .75f) : new VoiceStatusPeer(null, .2f),
            (id, phase) => id == 2 ? new(id, VoiceIdentityPrivacyDecision.Alias, 3) : Normal(id, phase));
        var snapshot = Room with { Players = new[] { Me, Other, Alias } };
        var rows = projection.Project(1, snapshot, Local, [Heard, Heard with { PlayerId = 3 }], false, 0);
        var presentation = Assert.Single(rows, row => !row.Local);
        Assert.Equal("Three", presentation.Name);
        Assert.Null(presentation.Muted);
        Assert.Null(presentation.Deafened);
        Assert.True(presentation.Speaking);
        Assert.Equal(.75f, presentation.Level);
        var missing = projection.Project(1, Room, Local, [Heard], false, 1);
        Assert.True(Assert.Single(missing).Local);
    }

    [Fact]
    public void ViewerRestrictionsAndHiddenSourcesApplyEvenToSilentSharedPlayers()
    {
        var verdict = VoiceIdentityPrivacyDecision.HideSource;
        var projection = new VoiceStatusProjection((_, _, _) => new VoiceStatusPeer(new(true, true), .5f),
            (id, phase) => id != 2 || verdict == VoiceIdentityPrivacyDecision.Normal ? Normal(id, phase) : new(id, verdict, null));
        Assert.True(Assert.Single(projection.Project(1, Room, Local, [], false, 1)).Local);
        Assert.True(Assert.Single(projection.Project(1, Room, Local, [Heard], false, 2)).Local);
        verdict = VoiceIdentityPrivacyDecision.HideAllForViewer;
        Assert.Empty(projection.Project(1, Room, Local, [], false, 3));
        verdict = VoiceIdentityPrivacyDecision.DimAll;
        Assert.Empty(projection.Project(1, Room, Local, [Heard], false, 4));
        verdict = VoiceIdentityPrivacyDecision.Normal;
        Assert.Empty(projection.Project(1, Room, Local, [Heard], true, 5));
    }

    [Fact]
    public void ConcealmentDoesNotAnnounceAHiddenDeathOrLinkADisguiseToItsSource()
    {
        var decision = VoiceIdentityPrivacyDecision.Normal;
        var projection = new VoiceStatusProjection((_, _, _) => new VoiceStatusPeer(null, .5f),
            (id, phase) => id != 2 || decision == VoiceIdentityPrivacyDecision.Normal ? Normal(id, phase)
                : new(id, decision, decision == VoiceIdentityPrivacyDecision.Alias ? (byte)3 : null));
        var lobby = Room with { Phase = VoiceGamePhase.Lobby, Players = [Me, Other, Alias] };
        var before = projection.Project(1, lobby, Local, [], false, 0);
        var original = before.Single(p => p.Name == "Two");
        var hidden = Other with { PlayerName = "Private", IsDead = true, IsVisible = false };
        var tasks = Room with { Players = [Me, hidden, Alias] };
        decision = VoiceIdentityPrivacyDecision.HideSource;
        Assert.Same(before, projection.Project(1, tasks, Local, [Heard], false, 1));
        decision = VoiceIdentityPrivacyDecision.Alias;
        var disguised = projection.Project(1, tasks, Local, [Heard], false, 2);
        Assert.Equal(original, disguised.Single(p => p.Id == original.Id));
        Assert.Equal("Three", Assert.Single(disguised, p => p.Speaking).Name);
        Assert.DoesNotContain(disguised, p => p.Name == "Private");
    }

    [Fact]
    public void OnlyCompleteTrustedRostersCanPublishAndLeavingOrReusingAnIdentityRotatesItsId()
    {
        var projection = Projection();
        var duplicate = Other with { PlayerName = "<color=red>One</color>\n" };
        VoiceStatusPlayer[] Read(VoicePlayerSnapshot player, int session = 7) => projection.Project(session,
            Room with { Players = new[] { Me, player } }, Local, [], false, 10);
        var rows = Read(duplicate);
        Assert.All(rows, p => Assert.Equal("One", p.Name));
        Assert.NotEqual(rows[0].Id, rows[1].Id);
        var second = rows.Single(p => !p.Local);
        Assert.Equal(second, Read(duplicate with { IsDead = true, IsImpostor = true }).Single(p => !p.Local));
        Assert.True(Assert.Single(Read(duplicate with { Disconnected = true })).Local);
        var rejoined = Read(duplicate).Single(p => !p.Local);
        Assert.NotEqual(second.Id, rejoined.Id);
        var replacement = Read(duplicate with { ClientId = 600 }).Single(p => !p.Local);
        Assert.NotEqual(rejoined.Id, replacement.Id);
        var renamed = Read(Other with { ClientId = 600 }).Single(p => !p.Local);
        Assert.NotEqual(replacement.Id, renamed.Id);
        Assert.NotEqual(renamed.Id, Read(Other with { ClientId = 600 }, 8).Single(p => !p.Local).Id);
        Assert.True(Assert.Single(Read(Other with { IsAuthenticatedClient = false })).Local);
        Assert.True(Assert.Single(Read(Other with { IsDummy = true })).Local);
        Assert.Empty(Read(Other, 0));
        foreach (var invalid in new[] { Room with { PlayerEnumerationCompleted = false }, Room with { LiveLocalPlayerResolved = false },
            Room with { Phase = VoiceGamePhase.Menu }, Room with { AuthenticatedRosterAvailable = false }, Room with { RoutingRosterRetained = true } })
            Assert.Empty(projection.Project(1, invalid, Local, [Heard], false, 20));
        var noCompatiblePeers = new VoiceStatusProjection((_, _, _) => null, Normal);
        Assert.True(Assert.Single(noCompatiblePeers.Project(1, Room, Local, [Heard], false, 0)).Local);
    }
}

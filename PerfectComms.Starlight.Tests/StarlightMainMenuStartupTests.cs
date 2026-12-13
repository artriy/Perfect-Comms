using VoiceChatPlugin.VoiceChat;
using Xunit;

namespace PerfectComms.Starlight.Tests;

public sealed class StarlightMainMenuStartupTests
{
    [Fact]
    public void SplashMissingAndDisabledMenusDoNotStartUntilReady()
    {
        var startup = new StarlightMainMenuStartup();

        Assert.Equal(StarlightMainMenuStep.None, startup.Tick(17, true, true, 10));
        startup.ObserveScene(2);
        Assert.Equal(StarlightMainMenuStep.None, startup.Tick(null, false, false, 11));
        Assert.Equal(StarlightMainMenuStep.None, startup.Tick(17, false, true, 12));
        Assert.Equal(StarlightMainMenuStep.Begin, startup.Tick(17, true, true, 13));
        Assert.Equal(StarlightMainMenuStep.None, startup.Tick(17, true, true, 13));
        Assert.Equal(StarlightMainMenuStep.FirstUpdate, startup.Tick(17, true, true, 14));
        Assert.Equal(StarlightMainMenuStep.None, startup.Tick(17, true, true, 14));
        Assert.Equal(StarlightMainMenuStep.Update, startup.Tick(17, true, true, 15));
    }

    [Fact]
    public void ActiveMenuCannotStartDuringLoginOrSkipTheFirstFrameAfterLogin()
    {
        var startup = new StarlightMainMenuStartup();
        startup.ObserveScene(2);
        Assert.Equal(StarlightMainMenuStep.None, startup.Tick(17, true, false, 10));
        Assert.Equal(StarlightMainMenuStep.None, startup.Tick(17, true, false, 400));
        Assert.Equal(StarlightMainMenuStep.Begin, startup.Tick(17, true, true, 401));
        Assert.Equal(StarlightMainMenuStep.None, startup.Tick(17, true, true, 401));
        Assert.Equal(StarlightMainMenuStep.None, startup.Tick(17, true, false, 402));
        Assert.Equal(StarlightMainMenuStep.FirstUpdate, startup.Tick(17, true, true, 403));
    }

    [Fact]
    public void DisablingAnExistingMenuPausesUpdatesWithoutRestartingIt()
    {
        var startup = new StarlightMainMenuStartup();
        startup.ObserveScene(2);

        Assert.Equal(StarlightMainMenuStep.Begin, startup.Tick(17, true, true, 10));
        Assert.Equal(StarlightMainMenuStep.None, startup.Tick(17, false, true, 11));
        Assert.Equal(StarlightMainMenuStep.FirstUpdate, startup.Tick(17, true, true, 12));
        startup.ObserveScene(2);
        Assert.Equal(StarlightMainMenuStep.None, startup.Tick(17, false, true, 13));
        Assert.Equal(StarlightMainMenuStep.Update, startup.Tick(17, true, true, 14));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void LeavingAndReenteringRequiresAFullMenuStartup(int reenteredScene)
    {
        var startup = new StarlightMainMenuStartup();
        startup.ObserveScene(2);
        Assert.Equal(StarlightMainMenuStep.Begin, startup.Tick(17, true, true, 10));

        startup.ObserveScene(null);
        startup.ObserveScene(reenteredScene);
        Assert.Equal(StarlightMainMenuStep.Begin, startup.Tick(17, true, true, 11));
        Assert.Equal(StarlightMainMenuStep.None, startup.Tick(17, true, true, 11));
        Assert.Equal(StarlightMainMenuStep.FirstUpdate, startup.Tick(17, true, true, 12));
    }

    [Fact]
    public void ChangingToAnotherMenuSceneDiscardsPendingStartup()
    {
        var startup = new StarlightMainMenuStartup();
        startup.ObserveScene(2);
        Assert.Equal(StarlightMainMenuStep.Begin, startup.Tick(17, true, true, 10));

        startup.ObserveScene(3);
        Assert.Equal(StarlightMainMenuStep.Begin, startup.Tick(17, true, true, 11));
        Assert.Equal(StarlightMainMenuStep.FirstUpdate, startup.Tick(17, true, true, 12));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReplacementStartsAnewEvenIfNoEmptyFrameWasObserved(bool observedDestroyedMenu)
    {
        var startup = new StarlightMainMenuStartup();
        startup.ObserveScene(2);
        Assert.Equal(StarlightMainMenuStep.Begin, startup.Tick(17, true, true, 10));

        if (observedDestroyedMenu)
            Assert.Equal(StarlightMainMenuStep.None, startup.Tick(null, false, false, 11));
        Assert.Equal(StarlightMainMenuStep.None, startup.Tick(18, true, false, 12));
        Assert.Equal(StarlightMainMenuStep.Begin, startup.Tick(18, true, true, 13));
        Assert.Equal(StarlightMainMenuStep.None, startup.Tick(18, true, true, 13));
        Assert.Equal(StarlightMainMenuStep.FirstUpdate, startup.Tick(18, true, true, 14));
    }

    [Fact]
    public void DeferredAutomaticSetupWaitsForBackoffAndRearmsForNextMenu()
    {
        var setup = new MainMenuAutomaticSetup();
        Assert.False(setup.ShouldAttempt(100));
        setup.Arm(100);
        Assert.False(setup.ShouldAttempt(100));
        Assert.True(setup.ShouldAttempt(101));

        setup.RecordAttempt(101, shown: false, shouldDefer: true);
        Assert.False(setup.ShouldAttempt(102));
        Assert.False(setup.ShouldAttempt(131));
        Assert.True(setup.ShouldAttempt(132));

        setup.Arm(110);
        Assert.False(setup.ShouldAttempt(110));
        Assert.True(setup.ShouldAttempt(111));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void ShowingSetupOrNoLongerDeferringStopsAutomaticAttempts(bool shown, bool shouldDefer)
    {
        var setup = new MainMenuAutomaticSetup();
        setup.Arm(100);
        Assert.True(setup.ShouldAttempt(101));

        setup.RecordAttempt(101, shown, shouldDefer);
        Assert.False(setup.ShouldAttempt(132));
    }
}

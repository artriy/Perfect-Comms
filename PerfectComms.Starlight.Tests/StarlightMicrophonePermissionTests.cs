using VoiceChatPlugin.VoiceChat;
using Xunit;

namespace PerfectComms.Starlight.Tests;

public sealed class StarlightMicrophonePermissionTests
{
    [Fact]
    public void ExistingPermissionCompletesImmediatelyWithoutPrompting()
    {
        var permission = new MicrophonePermission(() => true, () => throw new InvalidOperationException());
        bool? result = null;
        permission.Request(granted => result = granted, 0);
        Assert.True(result);
    }

    [Fact]
    public void GrantBetweenCheckAndRequestIsNotLost()
    {
        var permission = new MicrophonePermission(() => false, () => true);
        bool? result = null;
        permission.Request(granted => result = granted, 0);
        Assert.True(result);
    }

    [Fact]
    public void QueuedRequestWaitsForAndroidAndSharesOnePromptAcrossCallers()
    {
        bool granted = false;
        int prompts = 0;
        var permission = new MicrophonePermission(() => granted, () => { prompts++; return false; });
        var results = new List<bool>();
        permission.Request(results.Add, 0);
        permission.Request(results.Add, 1);
        permission.Tick(2_000);
        Assert.Empty(results);
        granted = true;
        permission.Tick(2_500);
        permission.Tick(30_000);
        Assert.Equal(1, prompts);
        Assert.Equal([true, true], results);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LongDialogWaitsForBothFocusAndResumeAndAcceptsDelayedGrant(bool focusFirst)
    {
        bool granted = false;
        var permission = new MicrophonePermission(() => granted, () => false);
        bool? result = null;
        permission.Request(value => result = value, 10);
        permission.SetFocused(false, 20);
        permission.SetPaused(true, 30);
        permission.Tick(60_000);
        if (focusFirst) permission.SetFocused(true, 60_000);
        else permission.SetPaused(false, 60_000);
        permission.Tick(65_000);
        Assert.Null(result);
        if (focusFirst) permission.SetPaused(false, 65_000);
        else permission.SetFocused(true, 65_000);
        permission.Tick(65_000);
        Assert.Null(result);
        granted = true;
        permission.Tick(65_250);
        Assert.True(result);
    }

    [Fact]
    public void DenialDoesNotReopenThePromptAndANewAttemptCanSucceed()
    {
        bool granted = false;
        int prompts = 0;
        var permission = new MicrophonePermission(() => granted, () => { prompts++; return false; });
        var results = new List<bool>();
        permission.Request(results.Add, 0);
        permission.SetFocused(false, 20);
        permission.SetFocused(true, 300);
        permission.Tick(1_500);
        permission.Tick(60_000);
        Assert.Equal([false], results);
        Assert.Equal(1, prompts);
        permission.Request(results.Add, 60_001);
        Assert.Equal(2, prompts);
        granted = true;
        permission.Tick(60_200);
        Assert.Equal([false, true], results);
    }

    [Fact]
    public void CancelledHoldDoesNotCaptureOrCancelAnotherPendingUser()
    {
        bool granted = false;
        var permission = new MicrophonePermission(() => granted, () => false);
        var results = new List<string>();
        void Hold(bool allowed) => results.Add("hold");
        permission.Request(Hold, 0);
        permission.Request(allowed => results.Add(allowed ? "monitor" : "denied"), 1);
        permission.Cancel(Hold);
        granted = true;
        permission.Tick(500);
        Assert.Equal(["monitor"], results);
    }

    [Fact]
    public void CancelledBackgroundRequestNeverPromptsOnResume()
    {
        int prompts = 0;
        var permission = new MicrophonePermission(() => false, () => { prompts++; return false; });
        permission.SetPaused(true, 0);
        void OnResult(bool granted) => throw new InvalidOperationException();
        permission.Request(OnResult, 10);
        permission.Cancel(OnResult);
        permission.SetPaused(false, 100);
        permission.Tick(200);
        Assert.Equal(0, prompts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MicCheckAndMonitorStaySilentAndLeaveWaitingStateWhenAndroidSuppressesDialog(bool monitor)
    {
        int prompts = 0;
        var permission = new MicrophonePermission(() => false, () => { prompts++; return false; });
        using var preview = new FirstRunAudioPreview(permission);
        preview.StartMicrophone(new FirstRunSetupDraft(), monitorPlayback: monitor);
        Assert.Equal(1, prompts);
        Assert.True(preview.IsMicrophoneTestStarting);
        Assert.False(preview.IsListening);
        permission.Tick(Environment.TickCount64 + 30_000);
        Assert.False(preview.IsMicrophoneTestActive);
        Assert.False(preview.IsListening);
        Assert.Contains("Starlight", preview.MicrophoneStatus);
        Assert.True(preview.ConsumeUiRefresh());
    }

    [Fact]
    public void StoppingMicCheckBeforeGrantLeavesTheMicrophoneOff()
    {
        bool granted = false;
        var permission = new MicrophonePermission(() => granted, () => false);
        using var preview = new FirstRunAudioPreview(permission);
        preview.StartMicrophone(new FirstRunSetupDraft());
        Assert.True(preview.IsMicrophoneTestStarting);
        preview.StopMicrophone();
        granted = true;
        permission.Tick(Environment.TickCount64 + 500);
        Assert.False(preview.IsMicrophoneTestActive);
        Assert.False(preview.IsListening);
        Assert.False(preview.ConsumeUiRefresh());
    }
}

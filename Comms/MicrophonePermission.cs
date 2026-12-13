#if ANDROID
using System;

namespace VoiceChatPlugin.VoiceChat;

internal enum MicrophonePermissionCompletionAction
{
    Ignore,
    StartCapture,
    RestoreMuted,
}

internal static class MicrophonePermissionDecisions
{
    internal static MicrophonePermissionCompletionAction DecideCompletion(
        bool granted,
        bool roomAvailable,
        bool roomIsCurrent,
        bool roomIsMuted)
    {
        if (!roomAvailable || !roomIsCurrent || roomIsMuted)
            return MicrophonePermissionCompletionAction.Ignore;
        return granted
            ? MicrophonePermissionCompletionAction.StartCapture
            : MicrophonePermissionCompletionAction.RestoreMuted;
    }
}

internal sealed class MicrophonePermission(Func<bool> checkAccess, Func<bool> requestAccess)
{
    private const int PollIntervalMs = 100;
    private const int NoDialogTimeoutMs = 10_000;
    private const int ReturnGraceMs = 750;
    internal const string DeniedMessage = "Mic off. Allow microphone access for Starlight in Android settings.";

    private Action<bool>? _completed;
    private bool _paused;
    private bool _focused = true;
    private bool _requested;
    private long _nextCheck;
    private long _deadline;

    internal bool IsGranted
    {
        get
        {
            try { return checkAccess(); }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                VoiceChatPluginMain.Logger.LogWarning("[PC-MIC] Cannot check Starlight microphone access: " + ex.Message);
                return false;
            }
        }
    }

    internal void Request(Action<bool> completed, long now)
    {
        _completed += completed;
        Tick(now);
    }

    internal void Cancel(Action<bool> completed)
        => _completed -= completed;

    internal void SetPaused(bool paused, long now)
    {
        if (_paused == paused) return;
        _paused = paused;
        if (!paused) OnReturn(now);
    }

    internal void SetFocused(bool focused, long now)
    {
        if (_focused == focused) return;
        _focused = focused;
        if (focused) OnReturn(now);
    }

    private void OnReturn(long now)
    {
        if (!_requested || _paused || !_focused) return;
        _nextCheck = now;
        _deadline = now + ReturnGraceMs;
    }

    internal void Tick(long now)
    {
        if ((_completed == null && !_requested) || _paused || !_focused || now < _nextCheck) return;
        if (IsGranted)
        {
            Complete(true);
            return;
        }

        if (!_requested)
        {
            _requested = true;
            _deadline = now + NoDialogTimeoutMs;
            bool alreadyGranted;
            try { alreadyGranted = requestAccess(); }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                VoiceChatPluginMain.Logger.LogWarning("[PC-MIC] Cannot request Starlight microphone access: " + ex.Message);
                Complete(false);
                return;
            }
            if (alreadyGranted)
            {
                Complete(true);
                return;
            }
        }
        if (now >= _deadline)
        {
            Complete(false);
            return;
        }
        _nextCheck = Math.Min(now + PollIntervalMs, _deadline);
    }

    private void Complete(bool granted)
    {
        var completed = _completed;
        _completed = null;
        _requested = false;
        _nextCheck = 0;
        completed?.Invoke(granted);
    }
}
#endif

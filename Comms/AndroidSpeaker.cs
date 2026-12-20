#if ANDROID
using System;
using System.Threading;
using Il2CppInterop.Runtime.Injection;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace VoiceChatPlugin.VoiceChat;

internal sealed class AndroidVoiceDsp : MonoBehaviour
{
    internal volatile AndroidEnginePcmSpeaker? Speaker;

    public AndroidVoiceDsp(IntPtr pointer) : base(pointer) { }

    public void OnApplicationPause(bool paused)
    {
        if (paused) Speaker?.AbortTest();
    }

    public void OnAudioFilterRead(Il2CppStructArray<float> data, int channels)
    {
        var speaker = Speaker;
        if (speaker == null) data.AsSpan().Clear();
        else speaker.Read(data.AsSpan(), channels);
    }
}

internal sealed class AndroidEnginePcmSpeaker : IDisposable
{
    private static bool _registered;
    private const int HealthCheckIntervalMs = 500;
    private const int CallbackStallTimeoutMs = 3_000;
    private const int InitialRetryDelayMs = 250;
    private const int MaxRetryDelayMs = 10_000;
    private readonly AndroidVoicePlayback _playback;
    private readonly AndroidMicrophoneMonitor _monitor;
    private readonly Action? _onPreviewPaused;
    private volatile int _drainMs;
#if STARLIGHT
    private AndroidOutputRoute _route;
#endif
    private static long _replayUntil;
    internal static long ReplayUntil => Volatile.Read(ref _replayUntil);
    internal int OutputRate => _outputRate;
    internal int OutputDevices { get; private set; }
    internal int RouteRevision => _playback.RouteRevision;
    private readonly GameObject _output;
    private readonly AudioSource _source;
    private readonly AndroidVoiceDsp _dsp;
    private volatile int _outputRate;
    private int _readErrors;
    private int _reportedReadErrors;
    private int _recoveryAttempt;
    private long _lastReadMs;
    private long _nextHealthCheckMs;
    private long _nextRecoveryMs;
    private volatile bool _disposed;

    public bool IsPlaying
    {
        get
        {
            var source = _source;
            return !_disposed && source != null && source.isPlaying;
        }
    }
    internal bool IsValid => !_disposed && _source != null && _dsp != null;
    internal void SetEchoCanceller(AndroidEchoCanceller? echo) => _playback.EchoCanceller = echo;

    internal void AbortTest()
    {
        _monitor.Cancel();
        _onPreviewPaused?.Invoke();
    }

    private void RefreshRoute()
    {
        int rate = AudioSettings.outputSampleRate;
        AudioSettings.GetDSPBufferSize(out int size, out int buffers);
        int devices = 0;
#if STARLIGHT
        int endpoints = 0, communication = 0;
        try { devices = AndroidDeviceMicrophone.OutputRoute(out endpoints, out communication); }
        catch (Exception ex)
        {
            VoiceDiagnostics.Log("voice.android.route", $"probe={ex.GetType().Name}");
        }
        bool changed = _route.Update(rate, devices, endpoints, communication, AndroidDeviceMicrophone.RequestedOutput);
#else
        bool changed = _outputRate != 0 && rate != _outputRate;
#endif
        if (changed)
        {
            _monitor.Cancel();
            _playback.RouteRevision++;
            _playback.EchoCanceller = null;
        }
        _outputRate = rate;
        OutputDevices = devices;
        _drainMs = Math.Max(300, (int)((long)size * (buffers + 1) * 1000 / Math.Max(rate, 1)) + 150);
    }

    public AndroidEnginePcmSpeaker(AndroidMicrophoneMonitor monitor, MobileVoiceClient? voice = null,
        Action? onPreviewPaused = null)
    {
        var host = VoiceChatPluginMain.ResidentObject
            ?? throw new InvalidOperationException("[VC] ResidentObject is null");
        if (!_registered)
        {
            ClassInjector.RegisterTypeInIl2Cpp<AndroidVoiceDsp>();
            _registered = true;
        }

        _monitor = monitor;
        _onPreviewPaused = onPreviewPaused;
        _playback = voice == null
            ? new AndroidVoicePlayback(monitor)
            : new AndroidVoicePlayback(monitor, voice.ReadPlayback, () => voice.PlaybackVersion);
        RefreshRoute();
        _output = new GameObject("PerfectComms Voice Output");
        try
        {
            _output.transform.SetParent(host.transform, false);
            _output.hideFlags = HideFlags.DontUnloadUnusedAsset | HideFlags.HideAndDontSave;
            _source = _output.AddComponent<AudioSource>();
            _source.spatialBlend = 0f;
            _source.loop = true;
            _dsp = _output.AddComponent<AndroidVoiceDsp>();
            _dsp.Speaker = this;
            _lastReadMs = Environment.TickCount64;
            _source.Play();
            if (!_source.isPlaying)
                throw new InvalidOperationException("[VC] AudioSource.Play did not start playback");
        }
        catch
        {
            _disposed = true;
            UnityEngine.Object.Destroy(_output);
            throw;
        }
        VoiceDiagnostics.DebugInfo($"[VC] Android managed-starlight speaker initialised ({_outputRate} Hz).");
    }

    internal void Read(Span<float> output, int channels)
    {
        if (_disposed)
        {
            output.Clear();
            return;
        }
        Volatile.Write(ref _lastReadMs, Environment.TickCount64);
        Interlocked.Exchange(ref _recoveryAttempt, 0);
        Volatile.Write(ref _nextRecoveryMs, 0);
        try
        {
            var test = _monitor.Current;
            if (test?.Playing == true && test.DrainUntil == 0)
                Volatile.Write(ref _replayUntil, Environment.TickCount64 + _drainMs);
            _playback.Render(output, channels, _outputRate, _drainMs);
            if (test != null && test.DrainUntil > ReplayUntil)
                Volatile.Write(ref _replayUntil, test.DrainUntil);
            if (_disposed) output.Clear();
        }
        catch
        {
            output.Clear();
            Interlocked.Increment(ref _readErrors);
        }
    }

    /// <summary>
    /// Revalidates Unity playback on the main thread. Android may stop an AudioSource when audio
    /// focus is lost, the app is suspended, or the output route changes. Recovery continues with
    /// capped backoff and also detects a source that claims to play while PCM callbacks are stalled.
    /// </summary>
    public bool Tick()
    {
        var source = _source;
        if (!IsValid) return false;

        var now = Environment.TickCount64;
        if (now < _nextHealthCheckMs) return IsPlaying;
        _nextHealthCheckMs = now + HealthCheckIntervalMs;

        // Diagnostics belong on the Unity/main thread, never in the realtime PCM callback.
        var readErrors = Volatile.Read(ref _readErrors);
        if (readErrors != _reportedReadErrors)
        {
            _reportedReadErrors = readErrors;
            VoiceDiagnostics.DebugWarning(
                $"[VC] Android managed-starlight speaker emitted silence after playback read errors count={readErrors}.");
        }
        RefreshRoute();

        bool focused;
        try { focused = Application.isFocused; }
        catch { focused = true; }

        bool playing;
        try { playing = source.isPlaying; }
        catch { playing = false; }

        if (!focused) return playing;

        var callbackAgeMs = Math.Max(0, now - Volatile.Read(ref _lastReadMs));
        if (playing && callbackAgeMs < CallbackStallTimeoutMs) return true;
        if (now < _nextRecoveryMs) return false;

        _monitor.Cancel();
        var reason = playing ? $"callback-stall-{callbackAgeMs}ms" : "source-stopped";
        return RestartPlayback(now, reason);
    }

    private bool RestartPlayback(long now, string reason)
    {
        var source = _source;
        if (!IsValid) return false;

        var attempt = Math.Min(Interlocked.Increment(ref _recoveryAttempt), 30);
        try
        {
            source.Stop();
            source.Play();
            if (source.isPlaying)
            {
                // Allow the audio thread a full stall window to deliver its first callback. The
                // callback resets the retry state; if it never arrives, subsequent stop/play
                // attempts back off instead of churning the Unity output route every three seconds.
                var retryDelayMs = AndroidMicrophone.RecoveryDelayMilliseconds(
                    attempt, InitialRetryDelayMs, MaxRetryDelayMs, CallbackStallTimeoutMs);
                Volatile.Write(ref _lastReadMs, now);
                Volatile.Write(ref _nextRecoveryMs, now + retryDelayMs);
                VoiceDiagnostics.Log("voice.unity.speaker.restart",
                    $"state=play-issued reason={reason} attempt={attempt} retryAfterMs={retryDelayMs}");
                return true;
            }
        }
        catch (Exception ex)
        {
            VoiceDiagnostics.Log("voice.unity.speaker.restart",
                $"state=play-failed reason={reason} attempt={attempt} error=\"{ex.Message.Replace('"', '\'')}\"");
        }

        var delayMs = AndroidMicrophone.RecoveryDelayMilliseconds(attempt, InitialRetryDelayMs, MaxRetryDelayMs);
        _nextRecoveryMs = now + delayMs;
        VoiceDiagnostics.Log("voice.unity.speaker.restart",
            $"state=retry-scheduled reason={reason} attempt={attempt} delayMs={delayMs}");
        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _monitor.Cancel();
        if (_dsp != null) _dsp.Speaker = null;
        try
        {
            if (_source != null) _source.Stop();
        }
        finally
        {
            if (_output != null) UnityEngine.Object.Destroy(_output);
        }
        VoiceDiagnostics.DebugInfo("[VC] Android managed-starlight speaker disposed.");
    }
}
#endif

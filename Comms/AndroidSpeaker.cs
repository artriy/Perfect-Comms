#if ANDROID
using System;
using System.Threading;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace VoiceChatPlugin.VoiceChat;

/// <summary>
/// Unity playback surface for the managed Starlight engine. Unity pulls interleaved stereo
/// from MobileVoiceClient's lock-free playback ring; no external backend is involved.
/// </summary>
internal sealed class AndroidEnginePcmSpeaker : IDisposable
{
    private const int SampleRate = 48000;
    private const int Channels = 2;
    private const int HealthCheckIntervalMs = 500;
    private const int CallbackStallTimeoutMs = 3_000;
    private const int InitialRetryDelayMs = 250;
    private const int MaxRetryDelayMs = 10_000;
    private const int ClipFrames = SampleRate / 2;
    // A streaming PCM callback cannot ask for more samples than the complete clip. Allocate that
    // upper bound before AudioClip.Create so the realtime callback never resizes or allocates.
    internal const int MaximumCallbackSamples = ClipFrames * Channels;
    private AudioSource? _source;
    private AudioClip? _clip;
    private readonly MobileVoiceClient _voice;
    private readonly AndroidMicrophoneMonitor? _microphoneMonitor;
    private volatile AndroidEchoCanceller? _echoCanceller;
    private int _readCallbacks;
    private int _readErrors;
    private int _oversizeCallbacks;
    private int _reportedReadErrors;
    private int _reportedOversizeCallbacks;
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
    internal bool IsValid => !_disposed && _source != null && _clip != null;
    public int ReadCallbacks => Volatile.Read(ref _readCallbacks);
    internal AndroidEchoCanceller? EchoCanceller => _echoCanceller;

    internal void SetEchoCancellation(bool enabled)
    {
        if (enabled) _echoCanceller ??= new AndroidEchoCanceller();
        else _echoCanceller = null;
    }

    public AndroidEnginePcmSpeaker(
        MobileVoiceClient voice,
        AndroidMicrophoneMonitor? microphoneMonitor = null)
    {
        _voice = voice ?? throw new ArgumentNullException(nameof(voice));
        _microphoneMonitor = microphoneMonitor;

        var host = VoiceChatPluginMain.ResidentObject
            ?? throw new InvalidOperationException("[VC] ResidentObject is null");
        AudioSource? source = null;
        AudioClip? clip = null;
        try
        {
            source = host.AddComponent<AudioSource>();
            source.hideFlags |= HideFlags.DontUnloadUnusedAsset | HideFlags.HideAndDontSave;
            source.spatialBlend = 0f;
            source.volume = 1f;

            clip = AudioClip.Create(
                "VCManagedStarlight",
                ClipFrames,
                Channels,
                SampleRate,
                true,
                (AudioClip.PCMReaderCallback)Read);
            if (clip == null)
                throw new InvalidOperationException("[VC] AudioClip.Create returned null");

            source.clip = clip;
            source.loop = true;
            source.Play();
            if (!source.isPlaying)
                throw new InvalidOperationException("[VC] AudioSource.Play did not start playback");

            _source = source;
            _clip = clip;
            _lastReadMs = Environment.TickCount64;
        }
        catch
        {
            if (source != null)
            {
                try { source.Stop(); } catch { }
                try { source.clip = null; } catch { }
                try { UnityEngine.Object.Destroy(source); } catch { }
            }
            if (clip != null)
                try { UnityEngine.Object.Destroy(clip); } catch { }
            throw;
        }

        VoiceDiagnostics.DebugInfo($"[VC] Android managed-starlight speaker initialised ({SampleRate} Hz, {Channels} ch).");
    }

    private readonly float[] _scratch = new float[MaximumCallbackSamples];

    internal static bool IsSupportedCallbackSize(int count)
        => count >= 0 && count <= MaximumCallbackSamples;

    private void Read(Il2CppStructArray<float> data)
    {
        Interlocked.Increment(ref _readCallbacks);
        Volatile.Write(ref _lastReadMs, Environment.TickCount64);
        Interlocked.Exchange(ref _recoveryAttempt, 0);
        Volatile.Write(ref _nextRecoveryMs, 0);
        var count = data.Length;
        if (!IsSupportedCallbackSize(count))
        {
            // This should be impossible for the configured clip. Stay fail-silent without
            // allocating or logging on Unity's realtime audio thread.
            Interlocked.Increment(ref _oversizeCallbacks);
            for (var i = 0; i < count; i++) data[i] = 0f;
            return;
        }
        if (_disposed)
        {
            Array.Clear(_scratch, 0, count);
        }
        else
        {
            try { _voice.ReadPlayback(_scratch, count); }
            catch
            {
                Array.Clear(_scratch, 0, count);
                Interlocked.Increment(ref _readErrors);
            }
            _echoCanceller?.WritePlayback(_scratch.AsSpan(0, count));
            _microphoneMonitor?.MixInto(_scratch, count);
        }
        for (var i = 0; i < count; i++) data[i] = _scratch[i];
    }

    /// <summary>
    /// Revalidates Unity playback on the main thread. Android may stop an AudioSource when audio
    /// focus is lost, the app is suspended, or the output route changes. Recovery continues with
    /// capped backoff and also detects a source that claims to play while PCM callbacks are stalled.
    /// </summary>
    public bool Tick()
    {
        var source = _source;
        if (_disposed || source == null || _clip == null) return false;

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
        var oversizeCallbacks = Volatile.Read(ref _oversizeCallbacks);
        if (oversizeCallbacks != _reportedOversizeCallbacks)
        {
            _reportedOversizeCallbacks = oversizeCallbacks;
            VoiceDiagnostics.DebugWarning(
                $"[VC] Android speaker rejected oversized realtime callbacks count={oversizeCallbacks} maxSamples={MaximumCallbackSamples}.");
        }

        bool focused;
        try { focused = Application.isFocused; }
        catch { focused = true; }

        bool playing;
        try { playing = source.isPlaying; }
        catch { playing = false; }

        // Do not fight Android while it deliberately owns audio focus. A focused Tick after resume
        // observes the stale callback timestamp and immediately rebuilds the source/clip binding.
        if (!focused) return playing;

        var callbackAgeMs = Math.Max(0, now - Volatile.Read(ref _lastReadMs));
        if (playing && callbackAgeMs < CallbackStallTimeoutMs) return true;
        if (now < _nextRecoveryMs) return false;

        var reason = playing ? $"callback-stall-{callbackAgeMs}ms" : "source-stopped";
        return RestartPlayback(now, reason);
    }

    private bool RestartPlayback(long now, string reason)
    {
        var source = _source;
        var clip = _clip;
        if (_disposed || source == null || clip == null) return false;

        var attempt = Math.Min(Interlocked.Increment(ref _recoveryAttempt), 30);
        try
        {
            source.Stop();
            source.clip = null;
            source.clip = clip;
            source.loop = true;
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
        var source = _source;
        var clip = _clip;
        _source = null;
        _clip = null;
        if (source != null)
        {
            try { source.Stop(); } catch { }
            try { source.clip = null; } catch { }
            try { UnityEngine.Object.Destroy(source); } catch { }
        }
        if (clip != null)
            try { UnityEngine.Object.Destroy(clip); } catch { }
        VoiceDiagnostics.DebugInfo("[VC] Android managed-starlight speaker disposed.");
    }
}
#endif

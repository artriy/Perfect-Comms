#if ANDROID || WINDOWS
#if STARLIGHT
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace VoiceChatPlugin.VoiceChat;

internal sealed class AndroidMicrophone : IDisposable, ICaptureSource
{
    private const int OutputSampleRate = 48_000;
    private const int RequestedBufferFrames = 960;
    private const int PollMilliseconds = 4;
    private const int StallTimeoutMs = 1_500;
    private const int InitialRetryDelayMs = 250;
    private const int MaxRetryDelayMs = 30_000;
    private static readonly long DeadAfterTicks = 15L * Stopwatch.Frequency;
    private static readonly ExclusiveCaptureLease CaptureLease = new();
    internal static bool CaptureInUse => CaptureLease.IsHeld;
    internal static readonly MicrophonePermission Permission = new(
        NativeCapture.HasRecordAudioPermission,
        NativeCapture.RequestRecordAudioPermission);
    private static long _nextCaptureOwner;
    private static AndroidMicInputs _inputs = new([]);
    private static AndroidMicrophone? _current;
    private string _preference = string.Empty;

    internal static bool ShowInputPicker => _inputs.ShowPicker(VoiceSettings.Instance?.MicrophoneDevice ?? string.Empty);

    internal static int TestTimeoutMs(string preference)
        => 12_000 + (_inputs.Resolve(preference).Bluetooth ? AndroidMicInputs.BluetoothTimeoutMs : 0);

    internal static bool ConnectingBluetooth => _current?._run is
        { Preferred.Bluetooth: true, Recording: false, Finished: false, Rejection: null };

    internal static void RefreshInputs(System.Collections.Generic.List<VoiceDeviceInfo> devices)
    {
        var inputs = AndroidDeviceMicrophone.EnumerateInputs() ?? [];
        if (!_inputs.Matches(inputs)) _inputs = new AndroidMicInputs(inputs);
        _inputs.AddDevices(devices);
    }

    internal static string InputStatus
    {
        get
        {
            var microphone = _current;
            if (microphone == null) return "Test your mic to check the active input.";
            if (microphone.InputFailure is { } failure) return failure;
            var run = microphone._run;
            if (ConnectingBluetooth) return "Connecting Bluetooth mic...";
            if (run?.Recording != true) return "Checking microphone...";
            return _inputs.Using(run.RouteId, run.RouteType);
        }
    }

    internal string? InputFailure => !_inputs.Resolve(_preference).Available
        ? "Mic unavailable. Reconnect it or select Default."
        : _run?.Rejection;

    private sealed class CaptureRun(AndroidMicInputs inputs, AndroidMicInputs.Route preferred)
    {
        internal readonly long Owner = Interlocked.Increment(ref _nextCaptureOwner);
        internal readonly AndroidMicInputs Inputs = inputs;
        internal readonly AndroidMicInputs.Route Preferred = preferred;
        internal volatile int RouteId;
        internal volatile string? Rejection;
        internal AndroidCaptureEffects Effects;
        internal volatile bool Recording;
        internal volatile bool Finished;
        internal volatile bool RouteChanged;
        internal volatile int RouteType;
        internal volatile int Rate;
        internal volatile bool Device;
        internal string? Failure;
        internal long LastAdvance;
    }

    private volatile CaptureRun? _run;
    private bool _captureRequested;
    private bool _retryLeaseWhenUnavailable;
    private long _nextRecoveryMs;
    private int _recoveryAttempt;
    private long _interruptedAt;
    private long _nextPermissionCheck;
    private int _revision;
    private int _inputGeneration;
    private int _drainedGeneration;
    internal AndroidCaptureEffects RequestedEffects { get; init; }
    internal AndroidCaptureEffects ActiveEffects => _run is { Recording: true } run ? run.Effects : default;
    internal string Backend => _run is { Recording: true } run ? run.Device ? "AudioRecord" : "starlight" : "off";
    internal int SourceRate => _run?.Rate ?? 0;
    internal int RouteType => _run?.RouteType ?? 0;
    internal bool RouteChanged => _run?.RouteChanged == true;
    internal int Revision => Volatile.Read(ref _revision);

    public event Action<float[], int>? DataAvailable;
    public event Action<int>? SamplesDropped;
    public event Action<float[], int>? OnFrame;

    public bool ReuseBuffer { get; set; }
    public bool IsCapturing => _run?.Recording == true;
    public bool CaptureRequested => _captureRequested;
    public bool LeaseUnavailable { get; private set; }

    public bool Start(string deviceName, bool retryLeaseWhenUnavailable = false)
    {
        Stop();
        if (!Permission.IsGranted) return false;
        _preference = deviceName;
        if (_preference.Length != 0) VoiceChatLocalSettings.MaybeRefreshDeviceLists(resolveSavedIndices: false);
        _current = this;
        _captureRequested = true;
        _retryLeaseWhenUnavailable = retryLeaseWhenUnavailable;
        _nextPermissionCheck = Environment.TickCount64 + 500;
        return StartWorker();
    }

    private bool StartWorker()
    {
        if (Environment.TickCount64 < AndroidEnginePcmSpeaker.ReplayUntil)
        {
            _nextRecoveryMs = AndroidEnginePcmSpeaker.ReplayUntil;
            return false;
        }
        var preferred = _inputs.Resolve(_preference);
        if (!preferred.Available) return false;
        var run = new CaptureRun(_inputs, preferred);
        LeaseUnavailable = !CaptureLease.TryAcquire(run.Owner);
        if (LeaseUnavailable)
        {
            if (_retryLeaseWhenUnavailable)
                ScheduleRecovery(Environment.TickCount64, "capture lease unavailable");
            else
            {
                Interlocked.CompareExchange(ref _current, null, this);
                _captureRequested = false;
            }
            return false;
        }
        _run = run;
        try
        {
            new Thread(() => Drain(run)) { IsBackground = true, Name = "PerfectComms.Microphone" }.Start();
            return true;
        }
        catch
        {
            CaptureLease.Release(run.Owner);
            _run = null;
            Stop();
            throw;
        }
    }

    public void Stop()
    {
        Interlocked.CompareExchange(ref _current, null, this);
        _run = null;
        _captureRequested = false;
        _nextRecoveryMs = 0;
        _recoveryAttempt = 0;
        _interruptedAt = 0;
        LeaseUnavailable = false;
    }

    public void Tick()
    {
        if (!_captureRequested) return;
        long now = Environment.TickCount64;
        if (now >= _nextPermissionCheck)
        {
            if (!Permission.IsGranted)
            {
                Stop();
                return;
            }
            _nextPermissionCheck = now + 500;
        }
        var run = _run;
        if (_preference.Length != 0)
        {
            VoiceChatLocalSettings.MaybeRefreshDeviceLists(resolveSavedIndices: false);
            var preferred = _inputs.Resolve(_preference);
            if (run != null && (run.Preferred != preferred || (run.Rejection != null && run.Inputs != _inputs)))
            {
                run.RouteChanged = true;
                return;
            }
            if (!preferred.Available || run?.Rejection != null) return;
            if (run is { Finished: true, RouteChanged: false, LastAdvance: 0 } && _recoveryAttempt >= 2)
            {
                run.Rejection = "Mic paused: could not open this input. Try Default.";
                return;
            }
        }
        if (run != null)
        {
            if (run.Recording) _recoveryAttempt = 0;
            if (!run.Finished || run.RouteChanged) return;
            _run = null;
            if (run.LastAdvance != 0) _interruptedAt = run.LastAdvance;
            ScheduleRecovery(now, run.Failure ?? "input ended");
        }
        if (now < _nextRecoveryMs) return;
        if (Permission.IsGranted) StartWorker();
        else Stop();
    }

    private void Drain(CaptureRun run)
    {
        try
        {
            if (_run != run) return;
            try
            {
                using var device = new AndroidDeviceMicrophone();
                device.Start(RequestedEffects, run.Preferred);
                ReadLoop(run, device, device.SampleRate);
                return;
            }
            catch (Exception ex)
            {
                run.Recording = false;
                run.Failure = ex.GetType().Name;
                if (_run != run || run.RouteChanged || run.Preferred.Id != 0) return;
            }

            try
            {
                int rate = NativeCapture.StartCapture(OutputSampleRate, RequestedBufferFrames);
                if (rate <= 0) throw new InvalidOperationException("Host capture unavailable");
                int reported = NativeCapture.GetSampleRate();
                ReadLoop(run, null, reported > 0 ? reported : rate);
            }
            finally { NativeCapture.StopCapture(); }
        }
        catch (Exception ex) { run.Failure = ex.GetType().Name; }
        finally
        {
            run.Recording = false;
            CaptureLease.Release(run.Owner);
            run.Finished = true;
        }
    }

    internal int InputGeneration => Volatile.Read(ref _inputGeneration);
    internal bool InputIsCurrent => _drainedGeneration == InputGeneration;

    internal void DiscardPendingInput() => Interlocked.Increment(ref _inputGeneration);

    internal bool AcceptRead(int generation, int count, StarlightCaptureResampler? resampler)
    {
        if (generation != InputGeneration) return false;
        if (_drainedGeneration == generation) return true;
        if (count == 0)
        {
            resampler?.Reset();
            _drainedGeneration = generation;
        }
        return false;
    }

    private void ReadLoop(CaptureRun run, AndroidDeviceMicrophone? device, int rate)
    {
        if (rate is < 8_000 or > 96_000) throw new InvalidOperationException("Invalid microphone rate");
        var source = new float[(rate + 99) / 100];
        var resampler = rate == OutputSampleRate ? null : new StarlightCaptureResampler(rate);
        var output = resampler == null ? source : new float[resampler.GetMaximumOutputSamples(source.Length)];
        long interruptedAt = run.LastAdvance != 0 ? run.LastAdvance : _interruptedAt;
        long lastProgress = Environment.TickCount64;
        long nextHealthCheck = lastProgress + 250;
        bool connecting = run.Preferred.Bluetooth;
        bool drainHeadset = connecting;
        long routeDeadline = lastProgress + (device?.BluetoothRouteAccepted == true ? AndroidMicInputs.BluetoothTimeoutMs : StallTimeoutMs);
        run.Rate = rate;
        run.Device = device != null;
        run.Effects = device?.ActiveEffects ?? default;
        run.RouteId = 0;
        run.RouteType = 0;
        Interlocked.Increment(ref _revision);
        while (_run == run)
        {
            long now = Environment.TickCount64;
            if (device == null && now >= nextHealthCheck)
            {
                if (!NativeCapture.IsCaptureRunning()) throw new InvalidOperationException("Host capture stopped");
                nextHealthCheck = now + 250;
            }
            int generation = InputGeneration;
            int count = device != null ? device.Read(source) : NativeCapture.ReadFloat(source, source.Length);
            if (_run != run) return;
            if (device != null)
            {
                run.RouteId = device.RouteId;
                run.RouteType = device.RouteType;
                if (device.RouteChanged || run.RouteChanged)
                {
                    run.RouteChanged = true;
                    return;
                }
            }
            if ((uint)count > source.Length) throw new InvalidOperationException("Invalid capture read");
            if (connecting && now >= routeDeadline)
            {
                run.Rejection = run.RouteId == 0 || run.Preferred.Accepts(run.RouteId, run.RouteType)
                    ? "Mic paused: Bluetooth timed out. Reconnect or try Default."
                    : AndroidMicInputs.Rejection(run.RouteType);
                return;
            }
            if (!AcceptRead(generation, count, resampler))
            {
                if (count > 0) lastProgress = now;
                continue;
            }
            if (count == 0)
            {
                if (!connecting && now - lastProgress >= StallTimeoutMs) throw new TimeoutException("Microphone stalled");
                Thread.Sleep(PollMilliseconds);
                continue;
            }

            if (!run.Preferred.Accepts(run.RouteId, run.RouteType))
            {
                if (run.Recording)
                {
                    run.RouteChanged = true;
                    return;
                }
                lastProgress = now;
                if (now >= routeDeadline)
                {
                    run.Rejection = AndroidMicInputs.Rejection(run.RouteType);
                    return;
                }
                continue;
            }
            if (drainHeadset)
            {
                drainHeadset = false;
                lastProgress = now;
                DiscardPendingInput();
                continue;
            }
            connecting = false;
            long ticks = Stopwatch.GetTimestamp();
            if (interruptedAt != 0)
            {
                int lost = InterruptedSamples(ticks - interruptedAt, Stopwatch.Frequency, rate, count);
                if (lost > 0) SamplesDropped?.Invoke(lost);
                interruptedAt = 0;
            }
            lastProgress = now;
            Volatile.Write(ref run.LastAdvance, ticks);
            run.Recording = true;
            if (resampler != null) count = resampler.Convert(source.AsSpan(0, count), output);
            if (count == 0 || _run != run) continue;
            var published = ReuseBuffer ? output : output.AsSpan(0, count).ToArray();
            DataAvailable?.Invoke(published, count);
            OnFrame?.Invoke(published, count);
        }
    }

    private void ScheduleRecovery(long now, string failure)
    {
        _recoveryAttempt = Math.Min(_recoveryAttempt + 1, 30);
        int delayMs = RecoveryDelayMilliseconds(
            _recoveryAttempt,
            InitialRetryDelayMs,
            MaxRetryDelayMs);
        _nextRecoveryMs = now + delayMs;
        VoiceDiagnostics.Log(
            "voice.starlight.capture.restart",
            $"retry-scheduled attempt={_recoveryAttempt} delayMs={delayMs} reason={failure}");
    }

    bool ICaptureSource.Start(string? deviceId) => Start(deviceId ?? string.Empty);

    public CaptureHealth Health
        => _run is { } run
            ? ClassifyPosition(run.Recording, Stopwatch.GetTimestamp(), Volatile.Read(ref run.LastAdvance), DeadAfterTicks)
            : CaptureHealth.Dead;

    public void Dispose() => Stop();

    public static string[] GetDeviceNames() => VoiceChatLocalSettings.MicDeviceNames;

    internal static bool ShouldAttemptRecovery(
        bool requested,
        bool recording,
        long nowMs,
        long nextRecoveryMs)
        => requested && !recording && nowMs >= nextRecoveryMs;

    internal static bool ShouldRecoverDestroyedClip(bool recording, bool clipAvailable)
        => recording && !clipAvailable;

    internal static int RecoveryDelayMilliseconds(
        int attempt,
        int initialDelayMs,
        int maximumDelayMs)
    {
        var initial = Math.Max(1, initialDelayMs);
        var maximum = Math.Max(initial, maximumDelayMs);
        var shift = Math.Clamp(attempt - 1, 0, 20);
        var delay = (long)initial << shift;
        return (int)Math.Min(delay, maximum);
    }

    internal static int RecoveryDelayMilliseconds(
        int attempt,
        int initialDelayMs,
        int maximumDelayMs,
        int minimumDelayMs)
    {
        var effectiveMaximum = Math.Max(Math.Max(1, initialDelayMs), maximumDelayMs);
        var minimum = Math.Clamp(minimumDelayMs, 1, effectiveMaximum);
        return Math.Max(
            minimum,
            RecoveryDelayMilliseconds(attempt, initialDelayMs, maximumDelayMs));
    }

    public static CaptureHealth ClassifyPosition(
        bool recording,
        long now,
        long lastAdvanceTicks,
        long deadAfterTicks)
    {
        if (!recording) return CaptureHealth.Dead;
        return now - lastAdvanceTicks >= deadAfterTicks
            ? CaptureHealth.Dead
            : CaptureHealth.Healthy;
    }

    internal static int InterruptedSamples(long elapsedTicks, long tickFrequency, int sourceRate, int delivered)
    {
        if (elapsedTicks <= 0 || tickFrequency <= 0 || sourceRate <= 0 || delivered < 0) return 0;
        double elapsed = elapsedTicks * (double)OutputSampleRate / tickFrequency;
        double received = delivered * (double)OutputSampleRate / sourceRate;
        return (int)Math.Clamp(Math.Floor(elapsed - received), 0, int.MaxValue);
    }

    private static class NativeCapture
    {
        private const string Library = "libstarlight.so";

        [DllImport(
            Library,
            EntryPoint = "starlight_voice_has_record_audio_permission",
            CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        internal static extern bool HasRecordAudioPermission();

        [DllImport(
            Library,
            EntryPoint = "starlight_voice_request_record_audio_permission",
            CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        internal static extern bool RequestRecordAudioPermission();

        [DllImport(
            Library,
            EntryPoint = "starlight_voice_start_capture",
            CallingConvention = CallingConvention.Cdecl)]
        internal static extern int StartCapture(int requestedRate, int requestedBufferFrames);

        [DllImport(
            Library,
            EntryPoint = "starlight_voice_read_float",
            CallingConvention = CallingConvention.Cdecl)]
        internal static extern int ReadFloat(
            [Out] float[] destination,
            int capacity);

        [DllImport(
            Library,
            EntryPoint = "starlight_voice_stop_capture",
            CallingConvention = CallingConvention.Cdecl)]
        internal static extern void StopCapture();

        [DllImport(
            Library,
            EntryPoint = "starlight_voice_is_capture_running",
            CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        internal static extern bool IsCaptureRunning();

        [DllImport(
            Library,
            EntryPoint = "starlight_voice_get_sample_rate",
            CallingConvention = CallingConvention.Cdecl)]
        internal static extern int GetSampleRate();

        [DllImport(
            Library,
            EntryPoint = "starlight_voice_get_buffer_frames",
            CallingConvention = CallingConvention.Cdecl)]
        internal static extern int GetBufferFrames();

        [DllImport(
            Library,
            EntryPoint = "starlight_voice_get_last_error",
            CallingConvention = CallingConvention.Cdecl)]
        internal static extern IntPtr GetLastError();
    }
}

internal sealed class StarlightCaptureResampler
{
    private const int OutputSampleRate = 48_000;
    private readonly int _sourceSampleRate;
    private int _phase;
    private float _previous;
    private bool _hasPrevious;

    internal StarlightCaptureResampler(int sourceSampleRate)
    {
        if (sourceSampleRate is < 8_000 or > 96_000)
            throw new ArgumentOutOfRangeException(nameof(sourceSampleRate));
        _sourceSampleRate = sourceSampleRate;
    }

    internal int GetMaximumOutputSamples(int inputSamples)
    {
        if (inputSamples <= 0) return 0;
        return (int)Math.Min(
            ((long)inputSamples * OutputSampleRate +
             _sourceSampleRate - 1) /
            _sourceSampleRate,
            int.MaxValue);
    }

    internal int Convert(ReadOnlySpan<float> input, Span<float> output)
    {
        int required = GetMaximumOutputSamples(input.Length);
        if (output.Length < required)
            throw new ArgumentException("Output buffer is too small.", nameof(output));

        int written = 0;
        foreach (float current in input)
        {
            if (!_hasPrevious)
            {
                _previous = current;
                _hasPrevious = true;
            }

            int phaseBefore = _phase;
            int phaseTotal = phaseBefore + OutputSampleRate;
            for (int threshold = _sourceSampleRate;
                 threshold <= phaseTotal;
                 threshold += _sourceSampleRate)
            {
                float fraction =
                    (threshold - phaseBefore) / (float)OutputSampleRate;
                output[written++] =
                    _previous + (current - _previous) * fraction;
            }

            _phase = phaseTotal % _sourceSampleRate;
            _previous = current;
        }

        return written;
    }

    internal void Reset()
    {
        _phase = 0;
        _previous = 0f;
        _hasPrevious = false;
    }
}
#else
using System;
using System.Threading;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace VoiceChatPlugin.VoiceChat;

/// <summary>
/// Android microphone capture backend.
///
/// Uses Unity's looping Microphone clip as the platform capture surface:
/// <code>
///   Il2CppStructArray&lt;float&gt; audioData = new((long)sampleCount);
///   micAudioClip.GetData(audioData, lastPosition.Value);
/// </code>
///
/// Perfect Comms forwards newly captured frames directly into the managed Starlight pipeline for
/// Opus encoding and WebRTC transport.
/// </summary>
internal sealed class AndroidMicrophone : IDisposable, ICaptureSource
{
    private const int SampleRate = 48000;
    private const int ClipSeconds = 1;     // Nebula uses 1 s looping clip

    private static readonly ExclusiveCaptureLease CaptureLease = new();
    internal static bool CaptureInUse => CaptureLease.IsHeld;
    private static long _nextCaptureOwner;
    private readonly long _captureOwner = Interlocked.Increment(ref _nextCaptureOwner);

    private string _device = "";
    private AudioClip? _clip;
    private int _lastPos;
    private bool _recording;
    private bool _physicalCaptureNeedsEnd;
    private bool _captureRequested;
    private bool _retryLeaseWhenUnavailable;
    private float _volume = 1f;
    private long _lastAdvanceTicks;
    private static readonly long DeadAfterTicks = 15L * System.Diagnostics.Stopwatch.Frequency;
    private long _lastProgressMs;
    private long _nextRecoveryMs;
    private int _recoveryAttempt;
    private const int StallTimeoutMs = 1500;
    private const int InitialRetryDelayMs = 250;
    private const int MaxRetryDelayMs = 30_000;

    // Fires on main thread (via Tick) with (float[] buf, int length)
    public event Action<float[], int>? DataAvailable;
    public event Action<int>? SamplesDropped;

    public event Action<float[], int>? OnFrame;

    public bool ReuseBuffer { get; set; }
    private float[] _pollBuf = Array.Empty<float>();
    private Il2CppStructArray<float>? _il2cppPollBuf;

    public bool IsCapturing => _recording && _clip != null;
    public bool CaptureRequested => _captureRequested;
    public bool LeaseUnavailable { get; private set; }

    public void SetVolume(float v) => _volume = Math.Clamp(v, 0f, 4f);

    /// <summary>
    /// Start capture. Mirrors Nebula's SetUnityMicrophone():
    /// falls back to first available device if the given name is empty/invalid.
    /// Never passes null to Microphone.Start (IL2CPP does not accept null here).
    /// </summary>
    public bool Start(string deviceName, bool retryLeaseWhenUnavailable = false)
    {
        Stop();

        _device = ResolveDevice(deviceName);
        _captureRequested = true;
        _retryLeaseWhenUnavailable = retryLeaseWhenUnavailable;
        _recoveryAttempt = 0;
        _nextRecoveryMs = 0;
        if (!CaptureLease.TryAcquire(_captureOwner))
        {
            LeaseUnavailable = true;
            VoiceDiagnostics.Log("voice.unity.mic.lease",
                $"acquired=false device=\"{DescribeDevice()}\" reason=already-owned retry={retryLeaseWhenUnavailable.ToString().ToLowerInvariant()}");
            if (retryLeaseWhenUnavailable)
                ScheduleRecovery(Environment.TickCount64, "capture lease unavailable");
            else
                _captureRequested = false;
            return false;
        }

        LeaseUnavailable = false;
        return TryStartCapture(Environment.TickCount64, "initial");
    }

    public void Stop()
    {
        _captureRequested = false;
        EndCurrentCapture(releaseLease: true);
        _recording = false;
        _clip = null;
        _il2cppPollBuf = null;
        _nextRecoveryMs = 0;
        _recoveryAttempt = 0;
        _retryLeaseWhenUnavailable = false;
        LeaseUnavailable = false;
    }

    /// <summary>
    /// Poll for new samples — call once per frame from the main thread.
    ///
    /// Mirrors Nebula's PushAudioData():
    /// <code>
    ///   int currentPosition = Microphone.GetPosition(currentMic);
    ///   Il2CppStructArray&lt;float&gt; audioData = new((long)sampleCount);
    ///   micAudioClip.GetData(audioData, lastPosition.Value);
    ///   unityMic?.PushAudioData(audioData);
    /// </code>
    /// We skip the Il2CppStructArray here because AudioClip.GetData accepts float[]
    /// in the IL2CPP interop layer — the array is marshalled automatically.
    /// </summary>
    public void Tick()
    {
        if (!_captureRequested) return;
        if (ShouldRecoverDestroyedClip(_recording, _clip != null))
        {
            var now = Environment.TickCount64;
            VoiceDiagnostics.Log("voice.unity.mic.restart",
                $"clip-destroyed device=\"{DescribeDevice()}\" attempt={_recoveryAttempt + 1}");
            EndCurrentCapture(releaseLease: false);
            _clip = null;
            _recording = false;
            ScheduleRecovery(now, "microphone clip destroyed");
        }
        if (!_recording || _clip == null)
        {
            MaybeRetryCapture();
            return;
        }

        int clipSamples;
        try
        {
            clipSamples = _clip.samples;
            if (clipSamples <= 0)
                throw new InvalidOperationException("microphone clip has no samples");
        }
        catch (Exception ex)
        {
            RecoverFromReadFailure(ex.Message);
            return;
        }

        int pos;
        try { pos = Microphone.GetPosition(_device); }
        catch { pos = -1; }
        if (pos < 0) { MaybeRecoverFromStall(); return; }

        int newSamples = pos >= _lastPos
            ? pos - _lastPos
            : (clipSamples - _lastPos) + pos;

        if (newSamples <= 0) { MaybeRecoverFromStall(); return; }

        Volatile.Write(ref _lastAdvanceTicks, System.Diagnostics.Stopwatch.GetTimestamp());
        _lastProgressMs = Environment.TickCount64;
        _recoveryAttempt = 0;
        _nextRecoveryMs = 0;

        // Cap main-thread work: drop oldest backlog so a slow frame can't compound into a death spiral.
        const int MaxSamplesPerTick = SampleRate / 5;
        if (newSamples > MaxSamplesPerTick)
        {
            int droppedSamples = newSamples - MaxSamplesPerTick;
            _lastPos = (_lastPos + droppedSamples) % clipSamples;
            newSamples = MaxSamplesPerTick;
            SamplesDropped?.Invoke(droppedSamples);
        }

        try
        {
            int start = _lastPos % clipSamples;
            int firstRead = Math.Min(newSamples, clipSamples - start);
            ReadAndPublish(start, firstRead);

            int remaining = newSamples - firstRead;
            if (remaining > 0)
                ReadAndPublish(0, remaining);
        }
        catch (Exception ex)
        {
            RecoverFromReadFailure(ex.Message);
            return;
        }

        _lastPos = pos;
    }

    private void RecoverFromReadFailure(string failure)
    {
        var now = Environment.TickCount64;
        VoiceDiagnostics.Log("voice.unity.mic.restart",
            $"read-failed device=\"{DescribeDevice()}\" attempt={_recoveryAttempt + 1} error=\"{SafeDiagnostic(failure)}\"");
        EndCurrentCapture(releaseLease: false);
        _clip = null;
        _recording = false;
        ScheduleRecovery(now, "read failed");
    }

    private void MaybeRecoverFromStall()
    {
        if (!_captureRequested || !_recording || _clip == null) return;
        long now = Environment.TickCount64;
        if (now - _lastProgressMs < StallTimeoutMs) return;

        VoiceDiagnostics.Log("voice.unity.mic.restart",
            $"stalled device=\"{DescribeDevice()}\" attempt={_recoveryAttempt + 1} stallMs={now - _lastProgressMs} lastPos={_lastPos}");
        EndCurrentCapture(releaseLease: false);
        _clip = null;
        _recording = false;
        ScheduleRecovery(now, "stalled");
    }

    private void MaybeRetryCapture()
    {
        var now = Environment.TickCount64;
        if (!ShouldAttemptRecovery(_captureRequested, _recording, now, _nextRecoveryMs)) return;
        _device = ResolveDevice(_device);

        if (!CaptureLease.IsOwnedBy(_captureOwner))
        {
            if (!CaptureLease.TryAcquire(_captureOwner))
            {
                LeaseUnavailable = true;
                if (_retryLeaseWhenUnavailable)
                    ScheduleRecovery(now, "capture lease unavailable");
                else
                    _captureRequested = false;
                return;
            }

            LeaseUnavailable = false;
            _recoveryAttempt = 0;
            _nextRecoveryMs = 0;
            VoiceDiagnostics.Log("voice.unity.mic.lease",
                $"acquired=true device=\"{DescribeDevice()}\" reason=retry");
        }

        TryStartCapture(now, "retry");
    }

    private bool TryStartCapture(long now, string reason)
    {
        if (!CaptureLease.IsOwnedBy(_captureOwner))
        {
            LeaseUnavailable = true;
            if (_retryLeaseWhenUnavailable)
                ScheduleRecovery(now, "capture lease lost");
            else
                _captureRequested = false;
            return false;
        }

        AudioClip? clip = null;
        string failure = "Microphone.Start returned null";
        try
        {
            // Unity may reserve its process-global microphone surface even when the returned
            // AudioClip is immediately destroyed or the managed call throws. Remember that the
            // physical Start entry point was entered independently of Unity's overloaded null
            // comparison so this owner always issues the matching End.
            _physicalCaptureNeedsEnd = true;
            clip = Microphone.Start(_device, true, ClipSeconds, SampleRate);
        }
        catch (Exception ex)
        {
            failure = $"{ex.GetType().Name}: {ex.Message}";
        }

        _clip = clip;
        _lastPos = 0;
        _il2cppPollBuf = null;
        _lastProgressMs = now;
        Volatile.Write(ref _lastAdvanceTicks, System.Diagnostics.Stopwatch.GetTimestamp());
        _recording = clip != null;
        if (_recording)
        {
            _nextRecoveryMs = 0;
            VoiceDiagnostics.Log("voice.unity.mic.restart",
                $"started device=\"{DescribeDevice()}\" reason={reason} attempt={_recoveryAttempt}");
            return true;
        }

        // Unity can fail after touching its global microphone state. Close this owner's physical
        // attempt before the scheduled retry, while retaining the process-local logical lease.
        EndCurrentCapture(releaseLease: false);
        ScheduleRecovery(now, failure);
        return false;
    }

    private void ScheduleRecovery(long now, string failure)
    {
        _recoveryAttempt = Math.Min(_recoveryAttempt + 1, 30);
        var delayMs = RecoveryDelayMilliseconds(_recoveryAttempt, InitialRetryDelayMs, MaxRetryDelayMs);
        _nextRecoveryMs = now + delayMs;
        VoiceDiagnostics.Log("voice.unity.mic.restart",
            $"retry-scheduled device=\"{DescribeDevice()}\" attempt={_recoveryAttempt} delayMs={delayMs} error=\"{SafeDiagnostic(failure)}\"");
    }

    private void EndCurrentCapture(bool releaseLease)
    {
        if (!CaptureLease.IsOwnedBy(_captureOwner)) return;

        // Empty string is the IL2CPP-safe representation of Unity's default device and is the
        // same value passed to Start, so it must also be passed to End to release the mic lease.
        try
        {
            // Do not call the process-global End API for an instance that never started a clip.
            // In particular, a blocked setup preview must not stop the active room microphone.
            if (_physicalCaptureNeedsEnd)
                Microphone.End(_device);
        }
        catch { }
        finally
        {
            _physicalCaptureNeedsEnd = false;
            // A stalled capture retains logical ownership while it retries. Only an explicit Stop
            // hands the global Unity microphone surface to another Perfect Comms consumer.
            if (releaseLease)
                CaptureLease.Release(_captureOwner);
        }
    }

    internal static bool ShouldAttemptRecovery(bool requested, bool recording, long nowMs, long nextRecoveryMs)
        => requested && !recording && nowMs >= nextRecoveryMs;

    internal static bool ShouldRecoverDestroyedClip(bool recording, bool clipAvailable)
        => recording && !clipAvailable;

    internal static int RecoveryDelayMilliseconds(int attempt, int initialDelayMs, int maximumDelayMs)
    {
        var initial = Math.Max(1, initialDelayMs);
        var maximum = Math.Max(initial, maximumDelayMs);
        var shift = Math.Clamp(attempt - 1, 0, 20);
        var delay = (long)initial << shift;
        return (int)Math.Min(delay, maximum);
    }

    internal static int RecoveryDelayMilliseconds(
        int attempt,
        int initialDelayMs,
        int maximumDelayMs,
        int minimumDelayMs)
    {
        var effectiveMaximum = Math.Max(Math.Max(1, initialDelayMs), maximumDelayMs);
        var minimum = Math.Clamp(minimumDelayMs, 1, effectiveMaximum);
        return Math.Max(
            minimum,
            RecoveryDelayMilliseconds(attempt, initialDelayMs, maximumDelayMs));
    }

    private void ReadAndPublish(int start, int count)
    {
        if (_clip == null || count <= 0) return;

        // Reuse the IL2CPP buffer across frames to keep GC pressure off the render
        // thread; reallocate only when the per-Tick sample count changes (steady state
        // is a stable per-frame delta, so most frames hit the reuse path).
        if (_il2cppPollBuf == null || _il2cppPollBuf.Length != count)
            _il2cppPollBuf = new Il2CppStructArray<float>(count);
        var samples = _il2cppPollBuf;
        _clip.GetData(samples, start);

        float[] buf;
        if (ReuseBuffer)
        {
            if (_pollBuf.Length < count) _pollBuf = new float[count];
            buf = _pollBuf;
        }
        else
        {
            buf = new float[count];
        }

        samples.CopyTo(buf, 0);
        if (_volume != 1f)
            for (int i = 0; i < count; i++) buf[i] *= _volume;

        DataAvailable?.Invoke(buf, count);
        OnFrame?.Invoke(buf, count);
    }

    bool ICaptureSource.Start(string? deviceId)
    {
        return Start(deviceId ?? string.Empty);
    }

    public CaptureHealth Health
        => ClassifyPosition(_recording, System.Diagnostics.Stopwatch.GetTimestamp(), Volatile.Read(ref _lastAdvanceTicks), DeadAfterTicks);

    public static CaptureHealth ClassifyPosition(bool recording, long now, long lastAdvanceTicks, long deadAfterTicks)
    {
        if (!recording) return CaptureHealth.Dead;
        var since = now - lastAdvanceTicks;
        if (since >= deadAfterTicks) return CaptureHealth.Dead;
        return CaptureHealth.Healthy;
    }

    public void Dispose() => Stop();

    public static string[] GetDeviceNames()
    {
        try { return Microphone.devices; }
        catch { return Array.Empty<string>(); }
    }

    private string DescribeDevice() => VoiceDiagnostics.DescribeDevice(_device);

    private static string SafeDiagnostic(string value)
        => (value ?? string.Empty).Replace('"', '\'').Replace('\r', ' ').Replace('\n', ' ');

    private static string ResolveDevice(string name)
    {
        var devices = GetDeviceNames();
        if (!string.IsNullOrEmpty(name))
        {
            foreach (var device in devices)
                if (device == name) return name;
        }
        return devices.Length > 0 ? devices[0] : string.Empty;
    }

}
#endif
#endif

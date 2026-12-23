using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace VoiceChatPlugin.VoiceChat;

internal readonly record struct SidecarDiagnosticLogLine(string Category, string Details);

internal sealed class SidecarVoiceClient : ISidecarVoiceClient
{
    private sealed class HeartbeatState
    {
        internal long SentPingRound;
        internal long AcknowledgedPingRound;
        internal long LastInboundTick;
    }

    private readonly record struct ReaderLoopState(
        NetworkStream Stream,
        WriterSession Writer,
        int ManagedGeneration,
        HeartbeatState Heartbeat,
        bool LocalOnly);

    private sealed class WriteRequest
    {
        internal byte[] Frame = Array.Empty<byte>();
        internal byte[][]? Batch;
        internal readonly ManualResetEventSlim Completed = new();
        internal Exception? Error;
        internal bool Final;
    }

    private sealed class WriterSession
    {
        private readonly NetworkStream _stream;
        private readonly Action? _beforeWrite;
        private readonly object _gate = new();
        private readonly Queue<WriteRequest> _queue = new();
        private readonly AutoResetEvent _available = new(false);
        private readonly Thread _thread;
        private Exception? _failure;
        private bool _accepting = true;

        internal WriterSession(NetworkStream stream, int generation, Action? beforeWrite)
        {
            _stream = stream;
            _beforeWrite = beforeWrite;
            _thread = new Thread(Run)
            {
                IsBackground = true,
                Name = $"SidecarVoiceWriter-{generation}",
            };
            _thread.Start();
        }


        internal void Write(byte[] frame)
        {
            _beforeWrite?.Invoke();
            var request = new WriteRequest { Frame = frame };
            lock (_gate)
            {
                if (!_accepting)
                    throw new System.IO.IOException("sidecar writer closed");
                _queue.Enqueue(request);
                _available.Set();
            }
            request.Completed.Wait();
            if (request.Error != null)
                throw new System.IO.IOException("sidecar write failed", request.Error);
        }

        internal void WriteBatch(byte[][] frames)
        {
            _beforeWrite?.Invoke();
            var request = new WriteRequest { Batch = frames };
            lock (_gate)
            {
                if (!_accepting)
                    throw new System.IO.IOException("sidecar writer closed");
                _queue.Enqueue(request);
                _available.Set();
            }
            request.Completed.Wait();
            if (request.Error != null)
                throw new System.IO.IOException("sidecar write batch failed", request.Error);
        }

        internal void WriteFinalAndStop(byte[] frame)
        {
            var request = new WriteRequest { Frame = frame, Final = true };
            lock (_gate)
            {
                if (!_accepting) return;
                _accepting = false;
                _queue.Enqueue(request);
                _available.Set();
            }
            request.Completed.Wait();
            if (request.Error != null)
                throw new System.IO.IOException("sidecar final write failed", request.Error);
        }

        internal void Join()
        {
            if (_thread == Thread.CurrentThread) return;
            try { _thread.Join(2000); } catch { }
        }

        private void Run()
        {
            while (true)
            {
                WriteRequest? request = null;
                lock (_gate)
                {
                    if (_queue.Count != 0)
                        request = _queue.Dequeue();
                }
                if (request == null)
                {
                    _available.WaitOne();
                    continue;
                }
                try
                {
                    if (_failure != null)
                        request.Error = _failure;
                    else
                    {
                        if (request.Batch != null)
                        {
                            foreach (var frame in request.Batch)
                                _stream.Write(frame, 0, frame.Length);
                        }
                        else
                        {
                            _stream.Write(request.Frame, 0, request.Frame.Length);
                        }
                        _stream.Flush();
                    }
                }
                catch (Exception ex)
                {
                    _failure = ex;
                    request.Error = ex;
                }
                finally
                {
                    request.Completed.Set();
                }
                if (request.Final) return;
            }
        }
    }

    // Protocol 14 generation-scopes every peer operation so stale queued SDP/ICE work cannot
    // mutate a replacement peer. Protocol 13 adds local microphone monitoring with optional
    // delayed playback. Protocol 12 adds coordinated logical ICE restart for network-interface
    // changes. Protocol 11 adds selectable high/very-high WebRTC noise suppression. Protocol 10
    // sends stable audio device IDs separately from display names.
    // Protocol 9 adds the speech-safe native noise-gate threshold and complete receive/path
    // telemetry. Protocol 8 requires AUDIO_OUT playback injection plus lifecycle acknowledgement
    // for the first-run selected-speaker test; older protocol-7 helpers accepted those frames but
    // discarded their samples silently.
    // Protocol 7 introduced native input gain/VAD, runtime synthetic capture, and remote levels.
    public const int Proto = 18;
    private const int HandshakeTimeoutMs = 10_000;
    private const int WriteTimeoutMs = 250;
    private const int GameStateLogIntervalMs = 5000;
    private const ulong SupportedMediaDiagnosticsSchema = 1;
    private static readonly IReadOnlyList<string> InitialConfigurationWithoutIce =
        Array.AsReadOnly(new[]
        {
            "set-dsp",
            "set-diagnostics",
            "set-input",
            "set-monitor",
            "configure-audio-route",
        });
    private static readonly IReadOnlyList<string> InitialConfigurationWithIce =
        Array.AsReadOnly(new[]
        {
            "set-dsp",
            "set-diagnostics",
            "set-input",
            "set-monitor",
            "set-ice-servers",
            "configure-audio-route",
        });

    internal static IReadOnlyList<string> InitialConfigurationCommandOrder(bool includesIceServers)
        => includesIceServers ? InitialConfigurationWithIce : InitialConfigurationWithoutIce;


    private readonly Func<string, bool, SidecarLaunchResult> _launch;
    private readonly Action? _beforeWrite;
    private readonly object _gate = new();
    private WriterSession? _writer;
    private TcpClient? _client;
    private NetworkStream? _stream;
    private SidecarLaunchResult? _launchResult;
    private int _health = (int)CaptureHealth.Dead;
    private volatile bool _running;
    private readonly float[] _frameScratch = new float[SidecarProtocol.AudioSamples];
    private volatile VoiceDeviceInfo[] _outputDevices = Array.Empty<VoiceDeviceInfo>();
    private Thread? _reader;
    internal int PingIntervalMs = 1000;
    internal int MissedPongLimit = 6;
    private const int HardMissedPongLimit = 10;
    private Thread? _heartbeat;
    private int _startGeneration;
    private long _lastGameStateLogTick;
    private int _suppressedGameStateLogs;
    private int _lastDiagnosticsEnabled = -1;
    private object _pathSession = new();
    private ulong _cachedGameStateFingerprint;
    private byte[]? _cachedGameStateFrame;
    private int _cleanupComplete = 1;

    public event Action<float[], int>? OnFrame;
    public event Action<string>? OnDead;
    public event Action<string, string>? OnRecoverableError;
    public event Action<string, int, string, string>? OnLocalSdp;
    public event Action<string, int, string>? OnLocalCandidate;
    public event Action<string, int, string>? OnPeerState;
    public event Action<float, bool>? OnLevel;
    public event Action<IReadOnlyList<SidecarProtocol.PeerLevel>>? OnPeerLevels;
    public event Action<SidecarPlaybackState>? OnPlaybackState;
    public event Action<SidecarCaptureState>? OnCaptureState;
    public event Action<VoiceObsRecordingStatus>? OnObsRecordingStatus;
    private long _deadNotificationState;
    public CaptureHealth Health => (CaptureHealth)Volatile.Read(ref _health);
    public IReadOnlyList<VoiceDeviceInfo> OutputDevices => _outputDevices;
    public bool CleanupComplete => Volatile.Read(ref _cleanupComplete) != 0;

    public SidecarVoiceClient(
        Func<string, bool, SidecarLaunchResult> launch,
        Action? beforeWrite = null)
    {
        _launch = launch;
        _beforeWrite = beforeWrite;
    }

    public bool Start(string? micDevice, string? spkDevice, bool localOnly = false)
    {
        Stop();
        Volatile.Write(ref _lastDiagnosticsEnabled, -1);
        _running = false;
        var generation = Volatile.Read(ref _startGeneration);
        VoiceDiagnostics.Log(
            "sidecar.lifecycle",
            $"event=start-request proto={Proto} generation={generation} localOnly={localOnly} input={DescribeDeviceForDiagnostics(micDevice)} output={DescribeDeviceForDiagnostics(spkDevice)}");
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        SidecarLaunchResult launch;
        try
        {
            launch = _launch(token, localOnly);
        }
        catch (Exception ex)
        {
            VoiceDiagnostics.Log("sidecar", "launch threw: " + ex.Message);
            SetHealth(CaptureHealth.Dead);
            return false;
        }
        if (launch == null || !launch.Success)
        {
            VoiceDiagnostics.Log("sidecar", "launch failed: " + (launch?.FailureReason ?? "null"));
            SetHealth(CaptureHealth.Dead);
            return false;
        }
        Volatile.Write(ref _launchResult, launch);
        VoiceDiagnostics.Log(
            "sidecar.lifecycle",
            $"event=launch-ready proto={Proto} pid={launch.Pid} port={launch.Port} handshake=\"{SafeDiagnosticText(launch.HandshakePath, 320)}\"");

        TcpClient client;
        NetworkStream stream;
        try
        {
            VoiceDiagnostics.Log("sidecar.lifecycle", $"event=connect-begin pid={launch.Pid} port={launch.Port}");
            client = new TcpClient();
            client.Connect(System.Net.IPAddress.Loopback, launch.Port);
            stream = client.GetStream();
            stream.ReadTimeout = HandshakeTimeoutMs;
            stream.WriteTimeout = WriteTimeoutMs;
            VoiceDiagnostics.Log("sidecar.lifecycle", $"event=connect-ok pid={launch.Pid} port={launch.Port}");
        }
        catch (Exception ex)
        {
            VoiceDiagnostics.Log("sidecar", "connect failed: " + ex.Message);
            KillLaunch();
            SetHealth(CaptureHealth.Dead);
            return false;
        }

        try
        {
            var started = Environment.TickCount64;
            var hello = SidecarProtocol.HelloFrame(Proto, token, localOnly);
            WriteHandshakeCommand(stream, hello, "hello", $"proto={Proto} localOnly={localOnly}");

            if (!ReadReady(stream, localOnly, out var outputDevices, out var error))
            {
                VoiceDiagnostics.Log("sidecar", $"handshake failed: {error} pid={launch.Pid} localOnly={localOnly} elapsedMs={Environment.TickCount64 - started}");
                try { client.Close(); } catch { }
                KillLaunch();
                SetHealth(CaptureHealth.Dead);
                return false;
            }
            _outputDevices = outputDevices;
            VoiceDiagnostics.Log(
                "sidecar.lifecycle",
                $"event=protocol-ready proto={Proto} rate=48000 sample=f32 outputDevices={outputDevices.Length} pid={launch.Pid} localOnly={localOnly} elapsedMs={Environment.TickCount64 - started}");

            // The authenticated control/media engine is useful even when this client is muted or
            // has no microphone. Device/output selection and capture start are applied exactly once
            // by TryConfigureInitialCapture after current policy is known; doing any of them during
            // the handshake could block control readiness on a wedged host audio API.
        }
        catch (Exception ex)
        {
            VoiceDiagnostics.Log("sidecar", "handshake exception: " + ex.Message);
            try { client.Close(); } catch { }
            KillLaunch();
            SetHealth(CaptureHealth.Dead);
            return false;
        }

        var writer = new WriterSession(stream, generation, _beforeWrite);
        var reader = new Thread(ReadLoop) { IsBackground = true, Name = "SidecarVoiceReader" };
        var heartbeat = new Thread(HeartbeatLoop) { IsBackground = true, Name = "SidecarVoiceHeartbeat" };
        lock (_gate)
        {
            if (Volatile.Read(ref _startGeneration) != generation)
            {
                try { writer.WriteFinalAndStop(SidecarProtocol.StopFrame()); } catch { }
                try { client.Close(); } catch { }
                writer.Join();
                KillLaunch();
                SetHealth(CaptureHealth.Dead);
                return false;
            }
            _client = client;
            _stream = stream;
            _writer = writer;
            _reader = reader;
            _heartbeat = heartbeat;
            ResetDeadNotification(ref _deadNotificationState, generation);
            _pathSession = new object();
            VoicePeerPaths.Start(_pathSession);
            _running = true;
            SetHealth(CaptureHealth.Healthy);
        }
        var heartbeatState = new HeartbeatState
        {
            LastInboundTick = Environment.TickCount64,
        };
        var workerState = new ReaderLoopState(stream, writer, generation, heartbeatState, localOnly);
        reader.Start(workerState);
        heartbeat.Start(workerState);
        if (localOnly) SynchronizeDiagnosticsSampling(VoiceDiagnostics.IsEnabled);
        VoiceDiagnostics.Log("sidecar.lifecycle", $"event=running proto={Proto} pid={launch.Pid}");
        return true;
    }

    private static void WriteHandshakeCommand(NetworkStream stream, byte[] frame, string op, string details)
    {
        try
        {
            stream.Write(frame, 0, frame.Length);
            stream.Flush();
            LogCommand(op, "written", frame.Length, details);
        }
        catch (Exception ex)
        {
            LogCommand(op, "failed", frame.Length, details + " error=" + ExceptionDiagnostic(ex));
            throw;
        }
    }

    private void Write(byte[] frame)
    {
        WriterSession? writer;
        lock (_gate) { writer = _writer; }
        if (writer == null) throw new System.IO.IOException("sidecar stream closed");
        writer.Write(frame);
    }

    private void WriteBatch(byte[][] frames)
    {
        WriterSession? writer;
        lock (_gate) { writer = _writer; }
        if (writer == null) throw new System.IO.IOException("sidecar stream closed");
        writer.WriteBatch(frames);
    }

    private bool SendCommand(
        string op,
        Func<byte[]> frameFactory,
        string details,
        bool logSuccess = true,
        bool logFailure = true)
    {
        if (!_running)
        {
            if (logFailure)
                LogCommand(op, "rejected", 0, details + " reason=not-running");
            return false;
        }

        byte[] frame;
        try
        {
            frame = frameFactory();
        }
        catch (Exception ex)
        {
            if (logFailure)
                LogCommand(op, "failed", 0, details + " error=" + ExceptionDiagnostic(ex));
            return false;
        }

        try
        {
            Write(frame);
            if (logSuccess)
                LogCommand(op, "written", frame.Length, details);
            return true;
        }
        catch (Exception ex)
        {
            if (logFailure)
                LogCommand(op, "failed", frame.Length, details + " error=" + ExceptionDiagnostic(ex));
            RaiseDead(op + " write failed", Volatile.Read(ref _startGeneration));
            return false;
        }
    }

    public void SetDsp(bool aec, bool agc, bool ns, bool nsVeryHigh, bool hpf)
    {
        SendCommand(
            "set-dsp",
            () => SidecarProtocol.SetDspFrame(aec, agc, ns, nsVeryHigh, hpf),
            $"aec={aec} agc={agc} ns={ns} nsVeryHigh={ns && nsVeryHigh} hpf={hpf}");
    }

    public void SetObsCompatibilityMode(bool enabled)
    {
        SendCommand(
            "set-obs-compatibility",
            () => SidecarProtocol.SetObsCompatibilityFrame(enabled),
            $"enabled={enabled}");
    }

    public void SetObsRecording(bool enabled, VoiceObsRecordingMode mode)
    {
        var sent = SendCommand(
            "set-obs-recording",
            () => SidecarProtocol.SetObsRecordingFrame(enabled, mode),
            $"enabled={enabled} mode={mode}");
        if (!sent && Health == CaptureHealth.Healthy)
            PublishObsRecordingStatus(new VoiceObsRecordingStatus("error", "Could not apply OBS recording settings."));
    }

    public void SetSynthetic(bool enabled)
    {
        SendCommand("set-synthetic", () => SidecarProtocol.SetSyntheticFrame(enabled), $"enabled={enabled}");
    }

    public void SetMonitor(bool enabled, bool delayed, float gain)
    {
        SendCommand(
            "set-monitor",
            () => SidecarProtocol.SetMonitorFrame(enabled, delayed, gain),
            $"enabled={enabled} delayed={delayed} gain={FormatFloat(gain)}");
    }

    public void SetInput(float gain, float vadThreshold, float noiseGateThreshold)
    {
        SendCommand(
            "set-input",
            () => SidecarProtocol.SetInputFrame(gain, vadThreshold, noiseGateThreshold),
            $"gain={FormatFloat(gain)} vadThreshold={FormatFloat(vadThreshold)} noiseGateThreshold={FormatFloat(noiseGateThreshold)}");
    }

    public bool TryConfigureInitialCapture(
        string micDevice,
        string outputDevice,
        bool aec,
        bool agc,
        bool ns,
        bool nsVeryHigh,
        bool hpf,
        float gain,
        float vadThreshold,
        float noiseGateThreshold,
        bool synthetic,
        bool micActive,
        bool micWarm,
        bool monitorEnabled,
        bool monitorDelayed,
        float monitorGain,
        IEnumerable<IceServer>? iceServers)
    {
        if (!_running)
        {
            LogCommand("initial-config", "rejected", 0, "reason=not-running");
            return false;
        }

        var diagnosticsEnabled = VoiceDiagnostics.IsEnabled;
        var captureMode = micActive
            ? SidecarCaptureMode.Transmit
            : micWarm || monitorEnabled
                ? SidecarCaptureMode.Warm
                : SidecarCaptureMode.Stopped;
        var commands = new List<(string Op, byte[] Frame, string Details)>(6);
        try
        {
            commands.Add((
                "set-dsp",
                SidecarProtocol.SetDspFrame(aec, agc, ns, nsVeryHigh, hpf),
                $"aec={aec} agc={agc} ns={ns} nsVeryHigh={ns && nsVeryHigh} hpf={hpf}"));
            commands.Add((
                "set-diagnostics",
                SidecarProtocol.SetDiagnosticsFrame(diagnosticsEnabled),
                $"enabled={diagnosticsEnabled}"));
            commands.Add((
                "set-input",
                SidecarProtocol.SetInputFrame(gain, vadThreshold, noiseGateThreshold),
                $"gain={FormatFloat(gain)} vadThreshold={FormatFloat(vadThreshold)} noiseGateThreshold={FormatFloat(noiseGateThreshold)}"));
            commands.Add((
                "set-monitor",
                SidecarProtocol.SetMonitorFrame(monitorEnabled, monitorDelayed, monitorGain),
                $"enabled={monitorEnabled} delayed={monitorDelayed} gain={FormatFloat(monitorGain)}"));
            if (iceServers != null)
            {
                var snapshot = SnapshotIceServers(iceServers);
                commands.Add((
                    "set-ice-servers",
                    SidecarProtocol.SetIceServersFrame(snapshot),
                    DescribeIceServers(snapshot)));
            }
            commands.Add((
                "configure-audio-route",
                SidecarProtocol.ConfigureAudioRouteFrame(
                    micDevice ?? string.Empty,
                    outputDevice ?? string.Empty,
                    captureMode,
                    synthetic),
                $"captureMode={SidecarProtocol.CaptureModeValue(captureMode)} synthetic={synthetic} input={DescribeDeviceForDiagnostics(micDevice)} output={DescribeDeviceForDiagnostics(outputDevice)}"));
        }
        catch (Exception ex)
        {
            LogCommand("initial-config", "failed", 0, "error=" + ExceptionDiagnostic(ex));
            return false;
        }

        var frames = new byte[commands.Count][];
        for (var i = 0; i < commands.Count; i++)
            frames[i] = commands[i].Frame;
        try
        {
            WriteBatch(frames);
        }
        catch (Exception ex)
        {
            LogCommand(
                "initial-config",
                "failed",
                frames.Length == 0 ? 0 : frames[0].Length,
                "error=" + ExceptionDiagnostic(ex));
            RaiseDead("initial-config write failed", Volatile.Read(ref _startGeneration));
            return false;
        }

        foreach (var command in commands)
            LogCommand(command.Op, "written", command.Frame.Length, command.Details);
        Volatile.Write(ref _lastDiagnosticsEnabled, diagnosticsEnabled ? 1 : 0);
        VoiceDiagnostics.Log(
            "sidecar.command",
            $"op=initial-config result=complete captureMode={SidecarProtocol.CaptureModeValue(captureMode)} input={DescribeDeviceForDiagnostics(micDevice)} output={DescribeDeviceForDiagnostics(outputDevice)}");
        return true;
    }

    public bool ConfigureAudioRoute(
        string inputDevice,
        string outputDevice,
        SidecarCaptureMode captureMode,
        bool synthetic)
        => SendCommand(
            "configure-audio-route",
            () => SidecarProtocol.ConfigureAudioRouteFrame(
                inputDevice ?? string.Empty,
                outputDevice ?? string.Empty,
                captureMode,
                synthetic),
            $"captureMode={SidecarProtocol.CaptureModeValue(captureMode)} synthetic={synthetic} input={DescribeDeviceForDiagnostics(inputDevice)} output={DescribeDeviceForDiagnostics(outputDevice)}");

    public void SetMicActive(bool active)
    {
        SendCommand(active ? "start" : "stop", active ? SidecarProtocol.StartFrame : SidecarProtocol.StopFrame, $"micActive={active}");
    }

    public void SetMicWarm()
    {
        SendCommand("warm", SidecarProtocol.WarmFrame, "micWarm=true");
    }

    public bool ConfigurePrivateRadio(bool active, IReadOnlyList<string> receivers)
        => SendCommand(
            "private-radio",
            () => SidecarProtocol.PrivateRadioFrame(active, receivers),
            $"active={active} receivers={receivers.Count}");

    public void SelectMicDevice(string deviceId)
    {
        SendCommand(
            "select-device",
            () => SidecarProtocol.SelectDeviceFrame(deviceId ?? string.Empty),
            DescribeDeviceForDiagnostics(deviceId));
    }

    public bool SelectOutputDevice(string deviceId)
    {
        return SendCommand(
            "select-output-device",
            () => SidecarProtocol.SelectOutputDeviceFrame(deviceId ?? string.Empty),
            DescribeDeviceForDiagnostics(deviceId));
    }

    public void SendOutputTestFrame(float[] interleavedStereo)
        => SendOutputTestFrameAndWait(interleavedStereo);

    public bool SendOutputTestFrameAndWait(float[] interleavedStereo)
    {
        if (interleavedStereo == null) throw new ArgumentNullException(nameof(interleavedStereo));
        return SendCommand(
            "output-test-audio",
            () => SidecarProtocol.OutputAudioFrame(interleavedStereo),
            $"samples={interleavedStereo.Length}",
            logSuccess: false);
    }

    public bool AddPeer(string peerId, bool isOfferer, int generation)
    {
        if (string.IsNullOrEmpty(peerId))
        {
            LogCommand("peer-add", "rejected", 0, $"generation={generation} reason=missing-peer");
            return false;
        }
        var session = _pathSession;
        if (!SendCommand(
            "peer-add",
            () => SidecarProtocol.AddPeerFrame(peerId, isOfferer, generation),
            $"{DescribePeer(peerId)} generation={generation} offerer={isOfferer} policy=automatic-mixed"))
            return false;
        VoicePeerPaths.Add(session, peerId, generation);
        SynchronizeDiagnosticsSampling(true);
        return true;
    }

    public bool RemovePeer(string peerId, int generation)
    {
        if (string.IsNullOrEmpty(peerId))
        {
            LogCommand("peer-remove", "rejected", 0, $"generation={generation} reason=missing-peer");
            return false;
        }
        VoicePeerPaths.Remove(_pathSession, peerId, generation);
        return SendCommand(
            "peer-remove",
            () => SidecarProtocol.RemovePeerFrame(peerId, generation),
            $"{DescribePeer(peerId)} generation={generation}");
    }

    public bool RestartIce(string peerId, int generation, bool createOffer)
    {
        if (string.IsNullOrEmpty(peerId))
        {
            LogCommand("restart-ice", "rejected", 0, $"generation={generation} reason=missing-peer");
            return false;
        }
        return SendCommand(
            "restart-ice",
            () => SidecarProtocol.RestartIceFrame(peerId, generation, createOffer),
            $"{DescribePeer(peerId)} generation={generation} policy=automatic-mixed createOffer={createOffer}");
    }

    public bool SetRemoteSdp(string peerId, int generation, string sdpType, string sdp)
    {
        if (string.IsNullOrEmpty(peerId))
        {
            LogCommand("set-remote-sdp", "rejected", 0, $"generation={generation} type=\"{SafeDiagnosticText(sdpType, 32)}\" sdpBytes={Utf8Bytes(sdp)} reason=missing-peer");
            return false;
        }
        return SendCommand(
            "set-remote-sdp",
            () => SidecarProtocol.SetRemoteSdpFrame(peerId, generation, sdpType, sdp),
            $"{DescribePeer(peerId)} generation={generation} type=\"{SafeDiagnosticText(sdpType, 32)}\" sdpBytes={Utf8Bytes(sdp)}");
    }

    public bool AddIceCandidate(string peerId, int generation, string candidate)
    {
        if (string.IsNullOrEmpty(peerId))
        {
            LogCommand("add-ice-candidate", "rejected", 0, $"generation={generation} candidateBytes={Utf8Bytes(candidate)} reason=missing-peer");
            return false;
        }
        return SendCommand(
            "add-ice-candidate",
            () => SidecarProtocol.AddIceCandidateFrame(peerId, generation, candidate),
            $"{DescribePeer(peerId)} generation={generation} candidateBytes={Utf8Bytes(candidate)}");
    }

    public void SetIceServers(IEnumerable<IceServer> servers)
    {
        if (servers == null)
        {
            LogCommand("set-ice-servers", "rejected", 0, "reason=null-servers");
            return;
        }
        var snapshot = SnapshotIceServers(servers);
        SendCommand(
            "set-ice-servers",
            () => SidecarProtocol.SetIceServersFrame(snapshot),
            DescribeIceServers(snapshot));
    }

    public void SendGameState(
        bool deaf,
        float master,
        IReadOnlyList<SidecarProtocol.GameStatePeerInput> peers)
    {
        var diagnosticsEnabled = VoiceDiagnostics.IsEnabled;
        SynchronizeDiagnosticsSampling(diagnosticsEnabled || VoicePeerPaths.HasPeers(_pathSession));
        if (!_running)
        {
            if (diagnosticsEnabled && ShouldLogGameState(out var notRunningSuppressed))
                LogCommand(
                    "game-state",
                    "rejected",
                    0,
                    $"reason=not-running suppressedSinceLast={notRunningSuppressed} rateLimitMs={GameStateLogIntervalMs}");
            return;
        }

        var suppressed = 0;
        var shouldLog = diagnosticsEnabled && ShouldLogGameState(out suppressed);
        var details = shouldLog ? DescribeGameState(deaf, master, peers) : string.Empty;
        byte[] frame;
        try
        {
            var fingerprint = SidecarProtocol.GameStateFingerprint(deaf, master, peers);
            if (_cachedGameStateFrame != null && fingerprint == _cachedGameStateFingerprint)
            {
                frame = _cachedGameStateFrame;
            }
            else
            {
                frame = SidecarProtocol.GameStateFrame(deaf, master, peers);
                _cachedGameStateFingerprint = fingerprint;
                _cachedGameStateFrame = frame;
            }
        }
        catch (Exception ex)
        {
            if (shouldLog)
                LogCommand("game-state", "failed", 0, details + " error=" + ExceptionDiagnostic(ex));
            return;
        }
        if (!SendCommand(
                "game-state",
                () => frame,
                details,
                logSuccess: false,
                logFailure: shouldLog)) return;
        if (shouldLog)
            LogCommand("game-state", "written", frame.Length, details + $" suppressedSinceLast={suppressed} rateLimitMs={GameStateLogIntervalMs}");
    }

    private bool ShouldLogGameState(out int suppressed)
    {
        suppressed = 0;
        var now = Environment.TickCount64;
        while (true)
        {
            var last = Volatile.Read(ref _lastGameStateLogTick);
            if (last != 0 && now - last < GameStateLogIntervalMs)
            {
                Interlocked.Increment(ref _suppressedGameStateLogs);
                return false;
            }
            if (Interlocked.CompareExchange(ref _lastGameStateLogTick, now, last) == last)
            {
                suppressed = Interlocked.Exchange(ref _suppressedGameStateLogs, 0);
                return true;
            }
        }
    }

    private static string DescribeGameState(
        bool deaf,
        float master,
        IReadOnlyList<SidecarProtocol.GameStatePeerInput> peers)
    {
        var audible = 0;
        var muted = 0;
        for (var i = 0; i < peers.Count; i++)
        {
            if (peers[i].Gain > 0f) audible++;
            else muted++;
        }
        return $"deaf={deaf} master={FormatFloat(master)} peers={peers.Count} audible={audible} muted={muted}";
    }

    private static List<IceServer> SnapshotIceServers(IEnumerable<IceServer> servers)
    {
        var snapshot = new List<IceServer>();
        foreach (var server in servers)
            snapshot.Add(server);
        return snapshot;
    }

    private static string DescribeIceServers(IReadOnlyList<IceServer> servers)
    {
        var usable = 0;
        var authenticated = 0;
        for (var i = 0; i < servers.Count; i++)
        {
            if (string.IsNullOrEmpty(servers[i].Urls)) continue;
            usable++;
            if (!string.IsNullOrEmpty(servers[i].Username) || !string.IsNullOrEmpty(servers[i].Credential))
                authenticated++;
        }
        return $"servers={usable} authenticated={authenticated}";
    }

    internal static string DescribeDeviceForDiagnostics(string? deviceId)
        => VoiceDiagnostics.DescribeDevice(deviceId);

    private static string DescribePeer(string peerId)
        => $"peer=\"{SafeDiagnosticText(peerId, 64)}\"";

    private static string DescribeControlMetadata(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var result = string.Empty;
            if (root.TryGetProperty("peer_id", out var peer) && peer.ValueKind == JsonValueKind.String)
                result += " " + DescribePeer(peer.GetString() ?? string.Empty);
            if (root.TryGetProperty("generation", out var generation) && generation.TryGetInt32(out var generationValue))
                result += $" generation={generationValue}";
            if (root.TryGetProperty("sdp_type", out var sdpType) && sdpType.ValueKind == JsonValueKind.String)
                result += $" type=\"{SafeDiagnosticText(sdpType.GetString(), 32)}\"";
            return result;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static void LogCommand(string op, string result, int frameBytes, string details)
        => VoiceDiagnostics.Log(
            "sidecar.command",
            $"op={SafeDiagnosticText(op, 48)} result={SafeDiagnosticText(result, 24)} frameBytes={frameBytes} {details}");

    private static int Utf8Bytes(string? value)
        => string.IsNullOrEmpty(value) ? 0 : Encoding.UTF8.GetByteCount(value);

    private static string FormatFloat(float value)
        => value.ToString("R", CultureInfo.InvariantCulture);

    private static string ExceptionDiagnostic(Exception ex)
        => $"{SafeDiagnosticText(ex.GetType().Name, 80)}:\"{SafeDiagnosticText(ex.Message, 240)}\"";

    private static string SafeDiagnosticText(string? value, int maxChars)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        var length = Math.Min(value.Length, maxChars);
        var builder = new StringBuilder(length);
        for (var i = 0; i < length; i++)
        {
            var c = value[i];
            builder.Append(char.IsControl(c) || c == '"' ? ' ' : c);
        }
        if (value.Length > maxChars)
            builder.Append("...");
        return builder.ToString();
    }

    private static bool ReadReady(NetworkStream stream, bool localOnly, out VoiceDeviceInfo[] outputDevices, out string error)
    {
        outputDevices = Array.Empty<VoiceDeviceInfo>();
        error = "";
        var buffer = new byte[8192];
        var have = 0;
        var startedAt = Environment.TickCount64;
        while (IsHandshakePending(startedAt, Environment.TickCount64))
        {
            if (have == buffer.Length)
            {
                if (buffer.Length >= SidecarProtocol.HeaderBytes + SidecarProtocol.MaxPayloadBytes)
                { error = "ready frame too large"; return false; }
                Array.Resize(ref buffer, buffer.Length * 2);
            }
            int read;
            try { read = stream.Read(buffer, have, buffer.Length - have); }
            catch (Exception ex) { error = "read: " + ex.Message; return false; }
            if (read <= 0) { error = "stream closed before ready"; return false; }
            have += read;

            if (SidecarProtocol.TryParseFrame(buffer, have, out var type, out var off, out var len, out _))
            {
                if (type != SidecarProtocol.TypeControl) { error = "expected control frame"; return false; }
                var json = Encoding.UTF8.GetString(buffer, off, len);
                if (SidecarProtocol.ReadOp(json) == "error")
                {
                    SidecarProtocol.TryReadError(json, out var code, out var msg);
                    error = $"helper error {code}: {msg}";
                    return false;
                }
                if (!SidecarProtocol.TryReadReady(json, out var proto, out var rate, out _, out var sample, out var helperLocalOnly))
                {
                    error = "first frame was not ready";
                    return false;
                }
                if (proto != Proto) { error = $"proto mismatch helper={proto} mod={Proto}"; return false; }
                if (helperLocalOnly.GetValueOrDefault() != localOnly)
                { error = $"session mode mismatch helperLocalOnly={helperLocalOnly?.ToString() ?? "missing"}"; return false; }
                if (rate != 48000 || sample != "f32") { error = $"format mismatch rate={rate} sample={sample}"; return false; }
                if (SidecarProtocol.TryReadOutputDevices(json, out var devs))
                    outputDevices = devs.ToArray();
                return true;
            }
        }
        error = "ready timeout";
        return false;
    }

    public void Stop()
    {
        TcpClient? client;
        NetworkStream? stream;
        WriterSession? writer;
        Thread? reader;
        Thread? heartbeat;
        bool wasRunning;
        lock (_gate)
        {
            Interlocked.Increment(ref _startGeneration);
            wasRunning = _running;
            VoicePeerPaths.Stop(_pathSession);
            _running = false;
            client = _client;
            stream = _stream;
            writer = _writer;
            reader = _reader;
            heartbeat = _heartbeat;
            _client = null;
            _stream = null;
            _writer = null;
            _reader = null;
            _heartbeat = null;
            SetHealth(CaptureHealth.Dead);
        }
        var launch = Interlocked.Exchange(ref _launchResult, null);
        if (wasRunning || stream != null)
        {
            PublishObsRecordingStatus(VoiceObsRecordingStatus.WaitingForVoice);
            VoiceDiagnostics.Log("sidecar.lifecycle", "event=stop-detached health=Dead cleanup=background");
        }

        if (stream == null && client == null && launch == null)
            return;
        Volatile.Write(ref _cleanupComplete, 0);

        void Cleanup()
        {
            try
            {
                if (writer != null)
                {
                    try
                    {
                        var stop = SidecarProtocol.StopFrame();
                        writer.WriteFinalAndStop(stop);
                        LogCommand("stop", "written", stop.Length, "phase=shutdown");
                    }
                    catch (Exception ex)
                    {
                        LogCommand("stop", "failed", 0, "phase=shutdown error=" + ExceptionDiagnostic(ex));
                    }
                    writer.Join();
                }
                try { client?.Close(); } catch { }
                KillLaunch(launch);
                JoinWorker(reader);
                JoinWorker(heartbeat);
            }
            finally
            {
                Volatile.Write(ref _cleanupComplete, 1);
                VoiceDiagnostics.Log("sidecar.lifecycle", "event=stopped health=Dead cleanup=complete");
            }
        }

        try
        {
            new Thread(Cleanup)
            {
                IsBackground = true,
                Name = "SidecarVoiceCleanup",
            }.Start();
        }
        catch
        {
            Cleanup();
        }
    }

    private static void JoinWorker(Thread? thread)
    {
        if (thread == null || thread == Thread.CurrentThread) return;
        try { thread.Join(2000); } catch { }
    }

    internal bool AnyWorkerAlive()
    {
        Thread? reader;
        Thread? heartbeat;
        lock (_gate)
        {
            reader = _reader;
            heartbeat = _heartbeat;
        }
        return (reader != null && reader.IsAlive) || (heartbeat != null && heartbeat.IsAlive);
    }

    private void KillLaunch()
    {
        var launch = Interlocked.Exchange(ref _launchResult, null);
        if (launch == null) return;
        Volatile.Write(ref _cleanupComplete, 0);

        void CleanupFailedLaunch()
        {
            try
            {
                if (launch.Wine && launch.WineControl is { } control)
                    SidecarLauncher.RequestWineLaunchCancellation(control);
                KillLaunch(launch);
            }
            finally
            {
                Volatile.Write(ref _cleanupComplete, 1);
                VoiceDiagnostics.Log(
                    "sidecar.lifecycle",
                    $"event=failed-launch-cleanup-complete pid={launch.Pid}");
            }
        }

        try
        {
            new Thread(CleanupFailedLaunch)
            {
                IsBackground = true,
                Name = "SidecarFailedLaunchCleanup",
            }.Start();
            VoiceDiagnostics.Log(
                "sidecar.lifecycle",
                $"event=failed-launch-cleanup-detached pid={launch.Pid}");
        }
        catch
        {
            CleanupFailedLaunch();
        }
    }

    private void SynchronizeDiagnosticsSampling(bool enabled)
    {
        var requested = enabled ? 1 : 0;
        if (Volatile.Read(ref _lastDiagnosticsEnabled) == requested) return;
        if (SendCommand(
                "set-diagnostics",
                () => SidecarProtocol.SetDiagnosticsFrame(enabled),
                $"enabled={enabled}",
                logSuccess: enabled,
                logFailure: enabled))
            Volatile.Write(ref _lastDiagnosticsEnabled, requested);
    }

    private static void KillLaunch(SidecarLaunchResult? launch)
    {
        if (launch == null) return;
        var killed = false;
        var exited = false;
        var helperExitVerified = false;
        var helperExitCode = 0;
        var cancellationRequested = false;
        try
        {
            if (!launch.Wine && launch.Process != null && !launch.Process.HasExited)
            {
                launch.Process.Kill();
                killed = true;
                try { exited = launch.Process.WaitForExit(2000); } catch { }
            }
            else
                exited = launch.Process?.HasExited ?? true;

            if (launch.Wine && launch.WineControl is { } control)
            {
                // The authenticated StopFrame and TCP EOF are the primary lifetime boundary.
                // The host shell owns and waits for this exact child, then publishes a
                // nonce-bound exit receipt. Waiting beyond the native bounded EOF fail-safe avoids
                // sending SIGTERM to a PID that may already have been reused.
                helperExitVerified = SidecarLauncher.WaitForWineHelperExit(
                    control,
                    launch.Pid,
                    SidecarLauncher.WineHelperExitWaitMs,
                    out helperExitCode);
                if (!helperExitVerified)
                    cancellationRequested = SidecarLauncher.RequestWineLaunchCancellation(control);
                SidecarLauncher.LogHelperStderrFile(launch);
            }
            if (launch.Wine && launch.Process != null)
            {
                // launch.Process is only the Wine start.exe proxy. Host ownership/cancellation is
                // nonce-bound above, so keeping a wedged proxy alive serves no purpose and leaks a
                // process on every reconnect attempt.
                if (!launch.Process.HasExited)
                {
                    launch.Process.Kill();
                    killed = true;
                }
                exited = launch.Process.WaitForExit(500) || launch.Process.HasExited;
            }
        }
        catch (Exception ex)
        {
            VoiceDiagnostics.Log("sidecar.lifecycle", $"event=process-kill-failed pid={launch.Pid} error={ExceptionDiagnostic(ex)}");
        }
        finally
        {
            launch.Diagnostics?.Complete("client-stop");
            try { launch.Process?.Dispose(); } catch { }
        }
        var cleanupAllowed = !launch.Wine || helperExitVerified || !launch.WineSupervisorOwned;
        if (cleanupAllowed)
        {
            try
            {
                SidecarLauncher.CleanupTemporaryPaths(
                    launch.HandshakePath,
                    launch.TemporaryDirectory,
                    launch.TemporaryRoot);
            }
            catch (Exception ex)
            {
                VoiceDiagnostics.Log("sidecar.lifecycle", $"event=handshake-cleanup-failed pid={launch.Pid} error={ExceptionDiagnostic(ex)}");
            }
        }
        VoiceDiagnostics.Log(
            "sidecar.lifecycle",
            $"event=process-release pid={launch.Pid} wine={launch.Wine.ToString().ToLowerInvariant()} launcherKilled={killed} launcherExited={exited} helperExitVerified={helperExitVerified.ToString().ToLowerInvariant()} helperExitCode={(helperExitVerified ? helperExitCode : -1)} cancellationRequested={cancellationRequested.ToString().ToLowerInvariant()} cleanupDeferred={(!cleanupAllowed).ToString().ToLowerInvariant()}");
    }

    private void ReadLoop(object? state)
    {
        var readerState = (ReaderLoopState)state!;
        var stream = readerState.Stream;
        var managedGeneration = readerState.ManagedGeneration;
        var heartbeatState = readerState.Heartbeat;
        try { stream.ReadTimeout = Timeout.Infinite; } catch { }
        var buffer = new byte[1 << 16];
        var have = 0;
        var exitReason = "stopped";
        while (IsWorkerGenerationCurrent(
                   _running,
                   Volatile.Read(ref _startGeneration),
                   managedGeneration))
        {
            int read;
            try { read = stream.Read(buffer, have, buffer.Length - have); }
            catch (Exception ex)
            {
                exitReason = "read-exception";
                if (IsWorkerGenerationCurrent(
                        _running,
                        Volatile.Read(ref _startGeneration),
                        managedGeneration))
                    VoiceDiagnostics.Log("sidecar.reader", $"event=read-failed bufferedBytes={have} error={ExceptionDiagnostic(ex)}");
                break;
            }
            if (!IsWorkerGenerationCurrent(
                    _running,
                    Volatile.Read(ref _startGeneration),
                    managedGeneration))
                break;
            if (read <= 0)
            {
                exitReason = "end-of-stream";
                VoiceDiagnostics.Log("sidecar.reader", $"event=stream-closed bufferedBytes={have}");
                break;
            }
            have += read;

            if (have >= SidecarProtocol.HeaderBytes)
            {
                var declaredPayloadBytes = (uint)(buffer[1] | (buffer[2] << 8) | (buffer[3] << 16) | (buffer[4] << 24));
                if (declaredPayloadBytes > SidecarProtocol.MaxPayloadBytes)
                {
                    exitReason = "payload-too-large";
                    VoiceDiagnostics.Log(
                        "sidecar.frame.reject",
                        $"reason=payload-too-large type={buffer[0]} declaredPayloadBytes={declaredPayloadBytes} bufferedBytes={have} cap={SidecarProtocol.MaxPayloadBytes}");
                    break;
                }
            }

            while (SidecarProtocol.TryParseFrame(buffer, have, out var type, out var off, out var len, out var flen))
            {
                if (type == SidecarProtocol.TypeAudio)
                {
                    if (SidecarProtocol.TryDecodeAudio(buffer, off, len, _frameScratch, out _, out var count))
                    {
                        Volatile.Write(ref heartbeatState.LastInboundTick, Environment.TickCount64);
                        try { OnFrame?.Invoke(_frameScratch, count); }
                        catch (Exception ex)
                        {
                            VoiceDiagnostics.Log("sidecar.event", $"op=audio event=handler-failed samples={count} error={ExceptionDiagnostic(ex)}");
                        }
                    }
                    else
                        VoiceDiagnostics.Log("sidecar.frame.reject", $"reason=invalid-audio payloadBytes={len}");
                }
                else if (type == SidecarProtocol.TypeControl)
                {
                    var json = Encoding.UTF8.GetString(buffer, off, len);
                    HandleStreamingControl(json, len, managedGeneration, heartbeatState);
                }
                else
                    VoiceDiagnostics.Log("sidecar.frame.reject", $"reason=unknown-type type={type} payloadBytes={len}");
                var remaining = have - flen;
                if (remaining > 0)
                    Buffer.BlockCopy(buffer, flen, buffer, 0, remaining);
                have = remaining;
            }

            if (have == buffer.Length)
            {

                var cap = SidecarProtocol.HeaderBytes + SidecarProtocol.MaxPayloadBytes;
                if (buffer.Length >= cap)
                {
                    exitReason = "frame-buffer-cap";
                    VoiceDiagnostics.Log(
                        "sidecar.frame.reject",
                        $"reason=incomplete-frame-at-cap bufferedBytes={have} cap={cap} type={buffer[0]}");
                    break;
                }
                Array.Resize(ref buffer, Math.Min(buffer.Length * 2, cap));
            }
        }
        if (IsWorkerGenerationCurrent(
                _running,
                Volatile.Read(ref _startGeneration),
                managedGeneration))
        {
            VoiceDiagnostics.Log("sidecar.lifecycle", $"event=reader-ended reason={exitReason} health=Dead bufferedBytes={have}");
            SetHealth(CaptureHealth.Dead);
            PublishObsRecordingStatus(VoiceObsRecordingStatus.WaitingForVoice);
        }
    }

    private void HandleStreamingControl(
        string json,
        int payloadBytes,
        int managedGeneration,
        HeartbeatState heartbeatState)
    {
        if (!IsWorkerGenerationCurrent(
                _running,
                Volatile.Read(ref _startGeneration),
                managedGeneration))
            return;

        var op = SidecarProtocol.ReadOp(json);
        if (string.IsNullOrEmpty(op))
        {
            VoiceDiagnostics.Log(
                "sidecar.control.reject",
                $"reason=invalid-json-or-missing-op payloadBytes={payloadBytes}{DescribeControlMetadata(json)}");
            return;
        }
        if (IsKnownStreamingControlOp(op))
            Volatile.Write(ref heartbeatState.LastInboundTick, Environment.TickCount64);
        if (op == "error")
        {
            if (!SidecarProtocol.TryReadError(json, out var code, out var msg))
            {
                VoiceDiagnostics.Log("sidecar.control.reject", $"op=error reason=invalid-fields payloadBytes={payloadBytes}");
                return;
            }
            VoiceDiagnostics.Log(
                "sidecar.helper-error",
                $"code=\"{SafeDiagnosticText(code, 64)}\" message=\"{SafeDiagnosticText(msg, 240)}\" payloadBytes={payloadBytes}{DescribeControlMetadata(json)}");
            if (string.Equals(code, "obs-window", StringComparison.OrdinalIgnoreCase))
                return;
            if (string.Equals(code, "obs-recording", StringComparison.OrdinalIgnoreCase))
            {
                PublishObsRecordingStatus(new VoiceObsRecordingStatus("error", msg));
                return;
            }
            // The native capture loop reports mic-error once per outage, then keeps retrying the
            // input device while the WebRTC/control connection and speaker remain healthy. Treating
            // that recoverable device outage as transport death poisoned Health without raising the
            // restart callback, permanently stopping managed signaling even after capture recovered.
            if (IsRecoverableHelperError(code))
            {
                VoiceDiagnostics.Log(
                    "sidecar.helper-error.recoverable",
                    $"code=\"{SafeDiagnosticText(code, 64)}\" action=keep-control-transport-alive nativeRetry=true");
                try { OnRecoverableError?.Invoke(code, msg); }
                catch (Exception ex)
                {
                    VoiceDiagnostics.Log(
                        "sidecar.event",
                        $"op=recoverable-error event=handler-failed error={ExceptionDiagnostic(ex)}");
                }
                return;
            }

            // Unknown streaming errors are fatal unless the protocol explicitly classifies them as
            // recoverable. RaiseDead (rather than merely changing Health) gives the host/backend one
            // coherent restart path and preserves the exactly-once dead notification contract.
            RaiseDead($"helper error code={SafeDiagnosticText(code, 64)}", managedGeneration);
        }
        else if (op == "obs-recording-status")
        {
            if (SidecarProtocol.TryReadObsRecordingStatus(json, out var recording))
                PublishObsRecordingStatus(recording);
            else
                VoiceDiagnostics.Log("sidecar.control.reject", "op=obs-recording-status reason=invalid-fields");
        }
        else if (op == "pong")
        {
            Volatile.Write(
                ref heartbeatState.AcknowledgedPingRound,
                Volatile.Read(ref heartbeatState.SentPingRound));
        }
        else if (op == "local-sdp")
        {
            if (SidecarProtocol.TryReadLocalSdp(json, out var peerId, out var generation, out var sdpType, out var sdp))
            {
                VoiceDiagnostics.Log(
                    "sidecar.control.rx",
                    $"op=local-sdp result=parsed {DescribePeer(peerId)} generation={generation} type=\"{SafeDiagnosticText(sdpType, 32)}\" sdpBytes={Utf8Bytes(sdp)} payloadBytes={payloadBytes}");
                try { OnLocalSdp?.Invoke(peerId, generation, sdpType, sdp); }
                catch (Exception ex)
                {
                    VoiceDiagnostics.Log(
                        "sidecar.event",
                        $"op=local-sdp event=handler-failed {DescribePeer(peerId)} generation={generation} error={ExceptionDiagnostic(ex)}");
                }
            }
            else
                VoiceDiagnostics.Log(
                    "sidecar.control.reject",
                    $"op=local-sdp reason=invalid-fields payloadBytes={payloadBytes}{DescribeControlMetadata(json)}");
        }
        else if (op == "local-candidate")
        {
            if (SidecarProtocol.TryReadLocalCandidate(json, out var peerId, out var generation, out var candidate))
            {
                VoiceDiagnostics.Log(
                    "sidecar.control.rx",
                    $"op=local-candidate result=parsed {DescribePeer(peerId)} generation={generation} candidateBytes={Utf8Bytes(candidate)} payloadBytes={payloadBytes}");
                try { OnLocalCandidate?.Invoke(peerId, generation, candidate); }
                catch (Exception ex)
                {
                    VoiceDiagnostics.Log(
                        "sidecar.event",
                        $"op=local-candidate event=handler-failed {DescribePeer(peerId)} generation={generation} error={ExceptionDiagnostic(ex)}");
                }
            }
            else
                VoiceDiagnostics.Log(
                    "sidecar.control.reject",
                    $"op=local-candidate reason=invalid-fields payloadBytes={payloadBytes}{DescribeControlMetadata(json)}");
        }
        else if (op == "peer-state")
        {
            if (SidecarProtocol.TryReadPeerState(json, out var peerId, out var generation, out var state))
            {
                VoiceDiagnostics.Log(
                    "sidecar.control.rx",
                    $"op=peer-state result=parsed {DescribePeer(peerId)} generation={generation} state=\"{SafeDiagnosticText(state, 48)}\" payloadBytes={payloadBytes}");
                lock (_gate)
                    if (IsWorkerGenerationCurrent(_running, _startGeneration, managedGeneration))
                        VoicePeerPaths.State(_pathSession, peerId, generation, state);
                try { OnPeerState?.Invoke(peerId, generation, state); }
                catch (Exception ex)
                {
                    VoiceDiagnostics.Log(
                        "sidecar.event",
                        $"op=peer-state event=handler-failed {DescribePeer(peerId)} generation={generation} state=\"{SafeDiagnosticText(state, 48)}\" error={ExceptionDiagnostic(ex)}");
                }
            }
            else
                VoiceDiagnostics.Log(
                    "sidecar.control.reject",
                    $"op=peer-state reason=invalid-fields payloadBytes={payloadBytes}{DescribeControlMetadata(json)}");
        }
        else if (op == "level")
        {
            if (SidecarProtocol.TryReadLevel(json, out var peak, out var speaking))
            {
                try { OnLevel?.Invoke(peak, speaking); }
                catch (Exception ex)
                {
                    VoiceDiagnostics.Log("sidecar.event", $"op=level event=handler-failed error={ExceptionDiagnostic(ex)}");
                }
            }
            else
                VoiceDiagnostics.Log("sidecar.control.reject", $"op=level reason=invalid-fields payloadBytes={payloadBytes}");
        }
        else if (op == "peer-levels")
        {
            if (SidecarProtocol.TryReadPeerLevels(json, out var levels))
            {
                try { OnPeerLevels?.Invoke(levels); }
                catch (Exception ex)
                {
                    VoiceDiagnostics.Log("sidecar.event", $"op=peer-levels event=handler-failed peers={levels.Count} error={ExceptionDiagnostic(ex)}");
                }
            }
            else
                VoiceDiagnostics.Log("sidecar.control.reject", $"op=peer-levels reason=invalid-fields payloadBytes={payloadBytes}");
        }
        else if (op == "devices")
        {
            if (!TryReadDeviceUpdate(json, out var inputDevices, out var outputDevices))
            {
                VoiceDiagnostics.Log(
                    "sidecar.control.reject",
                    $"op=devices reason=invalid-fields payloadBytes={payloadBytes}{DescribeControlMetadata(json)}");
                return;
            }

            _outputDevices = outputDevices;
#if WINDOWS
            // Device-selection and synthetic-capture changes can alter the live lists. Publish the
            // helper's authoritative response instead of leaving the settings UI on its startup probe.
            VoiceChatLocalSettings.SetMicDevicesFromSidecar(inputDevices);
            VoiceChatLocalSettings.SetSpkDevicesFromSidecar(outputDevices);
#endif
            VoiceDiagnostics.Log(
                "sidecar.control.rx",
                $"op=devices result=parsed inputs={inputDevices.Length} outputs={outputDevices.Length} payloadBytes={payloadBytes}");
        }
        else if (op == "media-state")
        {
            HandleMediaState(json, payloadBytes, managedGeneration);
        }
        else if (op == "stats")
        {
            HandleNativeStats(json, payloadBytes, managedGeneration);
        }
        else
            VoiceDiagnostics.Log(
                "sidecar.control.reject",
                $"op=\"{SafeDiagnosticText(op, 64)}\" reason=unknown-op payloadBytes={payloadBytes}{DescribeControlMetadata(json)}");
    }

    internal static bool TryReadDeviceUpdate(string json, out VoiceDeviceInfo[] inputDevices, out VoiceDeviceInfo[] outputDevices)
    {
        inputDevices = Array.Empty<VoiceDeviceInfo>();
        outputDevices = Array.Empty<VoiceDeviceInfo>();
        if (!SidecarProtocol.TryReadDevices(json, out var inputs)
            || !SidecarProtocol.TryReadOutputDevices(json, out var outputs))
            return false;

        inputDevices = inputs.ToArray();
        outputDevices = outputs.ToArray();
        return true;
    }

    internal static void ReadSelectedPaths(object session, JsonElement root)
    {
        if (!root.TryGetProperty("network_paths", out var paths) || paths.ValueKind != JsonValueKind.Array) return;
        foreach (var path in paths.EnumerateArray())
        {
            if (path.ValueKind != JsonValueKind.Object ||
                !TryReadU64(path, "generation", out var generation) || generation > int.MaxValue) continue;
            bool selected = ReadString(path, "ice_connection_state") is "connected" or "completed" &&
                ReadString(path, "candidate_state") is "" or "succeeded" &&
                !string.IsNullOrEmpty(ReadString(path, "candidate_pair_id"));
            VoicePeerPaths.Selected(session, ReadString(path, "peer_id"), (int)generation,
                selected ? ReadString(path, "local_candidate_type") : null,
                selected ? ReadString(path, "remote_candidate_type") : null);
        }
    }

    private void HandleNativeStats(string json, int payloadBytes, int managedGeneration)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!TryReadU64(root, "capture_frames", out var captureFrames) ||
                !TryReadU64(root, "opus_encoded", out var opusEncoded) ||
                !TryReadU64(root, "rtp_tx_ok", out var rtpTxOk) ||
                !TryReadU64(root, "rtp_rx_packets", out var rtpRxPackets) ||
                !TryReadU64(root, "decode_frames", out var decodeFrames) ||
                !TryReadU64(root, "mix_rounds", out var mixRounds) ||
                !TryReadU64(root, "playback_queued_pairs", out var playbackQueuedPairs))
            {
                VoiceDiagnostics.Log("sidecar.control.reject", $"op=stats reason=missing-required-fields payloadBytes={payloadBytes}");
                return;
            }

            var session = _pathSession;
            if (!IsWorkerGenerationCurrent(_running, Volatile.Read(ref _startGeneration), managedGeneration)) return;
            ReadSelectedPaths(session, root);
            if (!VoiceDiagnostics.IsEnabled) return;
            var hasMediaDiagnostics = root.TryGetProperty("diagnostics", out var mediaDiagnostics) &&
                                      mediaDiagnostics.ValueKind == JsonValueKind.Object;
            var mediaDiagnosticsSchema = hasMediaDiagnostics
                ? FormatOptionalU64(mediaDiagnostics, "schema")
                : "na";
            var mediaDiagnosticsSchemaSupported = hasMediaDiagnostics
                ? FormatSchemaSupport(mediaDiagnostics)
                : "na";
            VoiceDiagnostics.Log(
                "sidecar.native.stats",
                $"managedGeneration={managedGeneration} captureFrames={captureFrames} captureDropped={ReadU64(root, "capture_ring_dropped")} captureMediaGapFrames={ReadU64(root, "capture_media_gap_frames")} " +
                $"opusEncoded={opusEncoded} opusGapPlaceholders={ReadU64(root, "opus_gap_placeholders")} opusDiscontinuityResets={ReadU64(root, "opus_discontinuity_resets")} opusEmpty={ReadU64(root, "opus_empty")} opusErrors={ReadU64(root, "opus_errors")} " +
                $"rtpTxAttempts={ReadU64(root, "rtp_tx_attempts")} rtpTxOk={rtpTxOk} rtpTxErrors={ReadU64(root, "rtp_tx_errors")} " +
                $"rtpTxQueueDropped={ReadU64(root, "rtp_tx_queue_dropped")} rtpTxStaleEpochDropped={ReadU64(root, "rtp_tx_stale_epoch_dropped")} rtpTxWriteTimeouts={ReadU64(root, "rtp_tx_write_timeouts")} rtpTxQueueDepthMax={ReadU64(root, "rtp_tx_queue_depth_max")} " +
                $"rtcControlDepth={ReadU64(root, "rtc_control_queue_depth")} rtcControlDepthMax={ReadU64(root, "rtc_control_queue_depth_max")} rtcControlOldestMs={ReadU64(root, "rtc_control_oldest_age_ms")} rtcControlStaleDiscarded={ReadU64(root, "rtc_control_stale_discarded")} rtcControlCoalesced={ReadU64(root, "rtc_control_coalesced")} rtcControlCandidateDuplicates={ReadU64(root, "rtc_control_candidate_duplicates")} rtcControlOverflows={ReadU64(root, "rtc_control_overflows")} rtcControlDesiredGenerationMax={ReadU64(root, "rtc_control_desired_generation_max")} rtcControlAppliedGenerationMax={ReadU64(root, "rtc_control_applied_generation_max")} rtcControlGenerationLagMax={ReadU64(root, "rtc_control_generation_lag_max")} " +
                $"rtpRxPackets={rtpRxPackets} rtpRxBytes={ReadU64(root, "rtp_rx_bytes")} staleRtpDropped={ReadU64(root, "stale_rtp_rx_dropped")} " +
                $"decodePackets={ReadU64(root, "decode_packets")} decodeFrames={decodeFrames} decodeEmpty={ReadU64(root, "decode_empty")} decodeErrors={ReadU64(root, "decode_errors")} " +
                $"peerLevelBatches={ReadU64(root, "peer_level_batches")} mixRounds={mixRounds} mixedPeerFrames={ReadU64(root, "mixed_peer_frames")} " +
                $"mixNonzeroRounds={ReadU64(root, "mix_nonzero_rounds")} mixSilentRounds={ReadU64(root, "mix_silent_rounds")} mixSamples={ReadU64(root, "mix_samples")} mixNonzeroSamples={ReadU64(root, "mix_nonzero_samples")} mixPeak={ReadDouble(root, "mix_peak"):0.000000} mixRms={ReadDouble(root, "mix_rms"):0.000000} " +
                $"mixControlPeers={ReadU64(root, "mix_control_peers")} mixControlAttenuatedPeers={ReadU64(root, "mix_control_attenuated_peers")} mixControlBoostedPeers={ReadU64(root, "mix_control_boosted_peers")} mixControlOverloadPeers={ReadU64(root, "mix_control_overload_peers")} mixControlClippingPeers={ReadU64(root, "mix_control_clipping_confident_peers")} mixControlMaxAttenuationDb={ReadDouble(root, "mix_control_max_attenuation_db"):0.00} mixControlMaxMakeupDb={ReadDouble(root, "mix_control_max_makeup_db"):0.00} mixControlPeakReductionDb={ReadDouble(root, "mix_control_max_peer_peak_reduction_db"):0.00} mixControlActiveLevelDb={ReadDouble(root, "mix_control_loudest_active_level_db"):0.00} mixControlNoiseLevelDb={ReadDouble(root, "mix_control_highest_noise_level_db"):0.00} " +
                $"mixLimiterReductionDb={ReadDouble(root, "mix_control_output_limiter_reduction_db"):0.00} mixLimiterDetectedPeak={ReadDouble(root, "mix_control_output_limiter_detected_peak"):0.000000} mixLimiterLimitedSamples={ReadU64(root, "mix_control_output_limiter_limited_samples")} mixLimiterEvents={ReadU64(root, "mix_control_output_limiter_reduction_events")} jitterIdleTicks={ReadU64(root, "jitter_idle_ticks")} " +
                DescribeNativeDspInputForDiagnostics(root) + " " +
                DescribeNativeMediaReceiveForDiagnostics(root) + " " +
                $"encoderLossPercent={FormatOptionalU64(root, "encoder_packet_loss_percent")} encoderBitrate={FormatOptionalU64(root, "encoder_bitrate")} " +
                DescribeNativeAecTimingForDiagnostics(root) + " " +
                $"gameStateUpdates={ReadU64(root, "game_state_updates")} appliedDeaf={ReadBool(root, "applied_deaf").ToString().ToLowerInvariant()} appliedMaster={ReadDouble(root, "applied_master"):0.000} appliedPeers={ReadU64(root, "applied_peer_count")} appliedNonzeroGainPeers={ReadU64(root, "applied_nonzero_gain_peers")} " +
                $"playbackQueuedPairs={playbackQueuedPairs} playbackSpawnAttempts={ReadU64(root, "playback_spawn_attempts")} playbackStarts={ReadU64(root, "playback_starts")} playbackStops={ReadU64(root, "playback_stops")} playbackErrors={ReadU64(root, "playback_errors")} playbackCallbackErrors={ReadU64(root, "playback_callback_errors")} " +
                $"playbackCallbacks={ReadU64(root, "playback_callbacks")} playbackRequestedPairs={ReadU64(root, "playback_requested_pairs")} playbackConsumedPairs={ReadU64(root, "playback_consumed_pairs")} playbackUnderrunPairs={ReadU64(root, "playback_underrun_pairs")} " +
                $"playbackLockContentionCallbacks={ReadU64(root, "playback_lock_contention_callbacks")} playbackLockContentionSilencePairs={ReadU64(root, "playback_lock_contention_silence_pairs")} playbackOutputNonzeroSamples={ReadU64(root, "playback_output_nonzero_samples")} playbackOutputPeak={ReadDouble(root, "playback_output_peak"):0.000000} " +
                $"playbackRingLen={ReadU64(root, "playback_ring_len")} playbackDropped={ReadU64(root, "playback_ring_dropped")} mediaDiagnosticsPresent={hasMediaDiagnostics.ToString().ToLowerInvariant()} mediaDiagnosticsSchema={mediaDiagnosticsSchema} mediaDiagnosticsSchemaSupported={mediaDiagnosticsSchemaSupported} payloadBytes={payloadBytes}");
            LogNativeRtcControlPeers(root, payloadBytes, managedGeneration);
            LogNativeNetworkPaths(root, payloadBytes, managedGeneration);
            LogNativeMediaDiagnostics(root, payloadBytes, managedGeneration);
        }
        catch (Exception ex)
        {
            VoiceDiagnostics.Log("sidecar.control.reject", $"op=stats reason=invalid-json payloadBytes={payloadBytes} error={ExceptionDiagnostic(ex)}");
        }
    }

    private void HandleMediaState(string json, int payloadBytes, int managedGeneration)
    {
        if (!TryDescribeMediaStateForDiagnostics(json, payloadBytes, out var details))
        {
            VoiceDiagnostics.Log(
                "sidecar.control.reject",
                $"op=media-state reason=invalid-json-or-missing-required-fields payloadBytes={payloadBytes}");
            return;
        }
        VoiceDiagnostics.Log(
            "sidecar.native.media-state",
            $"managedGeneration={managedGeneration} {details}");
        if (TryReadCaptureState(json, out var captureState))
        {
            try { OnCaptureState?.Invoke(captureState); }
            catch (Exception ex)
            {
                VoiceDiagnostics.Log(
                    "sidecar.event",
                    $"op=media-state event=handler-failed direction=capture error={ExceptionDiagnostic(ex)}");
            }
        }
        if (TryReadPlaybackState(json, out var playbackState))
        {
            try { OnPlaybackState?.Invoke(playbackState); }
            catch (Exception ex)
            {
                VoiceDiagnostics.Log(
                    "sidecar.event",
                    $"op=media-state event=handler-failed direction=playback error={ExceptionDiagnostic(ex)}");
            }
        }
    }

    internal static bool TryReadCaptureState(string json, out SidecarCaptureState state)
    {
        state = default;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!string.Equals(ReadString(root, "direction"), "capture", StringComparison.Ordinal) ||
                !TryReadU64(root, "stream_generation", out ulong streamGeneration))
                return false;
            string eventState = ReadString(root, "state");
            if (string.IsNullOrEmpty(eventState)) return false;
            state = new SidecarCaptureState(
                eventState,
                ReadString(root, "action"),
                streamGeneration,
                ReadBool(root, "running"),
                ReadBool(root, "changed"));
            return true;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    internal static bool TryReadPlaybackState(string json, out SidecarPlaybackState state)
    {
        state = default;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!string.Equals(ReadString(root, "direction"), "playback", StringComparison.Ordinal) ||
                !TryReadU64(root, "stream_generation", out ulong streamGeneration))
                return false;
            string eventState = ReadString(root, "state");
            if (string.IsNullOrEmpty(eventState)) return false;
            state = new SidecarPlaybackState(
                eventState,
                ReadString(root, "action"),
                streamGeneration,
                ReadString(root, "requested_device"),
                ReadString(root, "resolved_device"),
                ReadBool(root, "requested_default"),
                ReadBool(root, "requested_matched"),
                ReadBool(root, "fell_back_to_default"),
                ReadBool(root, "running"),
                ReadString(root, "error"),
                ReadString(root, "error_code"),
                ReadBool(root, "changed"));
            return true;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    internal static bool TryDescribeMediaStateForDiagnostics(string json, int payloadBytes, out string details)
    {
        details = string.Empty;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var direction = ReadString(root, "direction");
            var state = ReadString(root, "state");
            if (string.IsNullOrEmpty(direction) || string.IsNullOrEmpty(state)) return false;

            var builder = new StringBuilder();
            builder.Append("schema=").Append(FormatOptionalU64(root, "schema"));
            builder.Append(" schemaSupported=").Append(FormatSchemaSupport(root));
            builder.Append(" direction=").Append(SafeDiagnosticText(direction, 24));
            builder.Append(" state=").Append(SafeDiagnosticText(state, 32));
            builder.Append(" streamGeneration=").Append(FormatOptionalU64(root, "stream_generation"));
            builder.Append(" running=").Append(FormatOptionalBool(root, "running"));

            switch (state)
            {
                case "command-accepted":
                    builder.Append(" action=").Append(FormatOptionalText(root, "action", 32));
                    builder.Append(" commandSeq=").Append(FormatOptionalU64(root, "command_seq"));
                    builder.Append(" changed=").Append(FormatOptionalBool(root, "changed"));
                    if (direction == "capture")
                        builder.Append(" openAttempt=").Append(FormatOptionalU64(root, "open_attempt"));
                    break;
                case "starting":
                    builder.Append(" commandSeq=").Append(FormatOptionalU64(root, "command_seq"));
                    builder.Append(" requested=").Append(DescribeOptionalRequestedDevice(root));
                    builder.Append(" requestedDefault=").Append(FormatOptionalBool(root, "requested_default"));
                    builder.Append(" openAttempt=").Append(FormatOptionalU64(root, "open_attempt"));
                    break;
                case "stream-started":
                    if (direction == "capture")
                        builder.Append(" commandSeq=").Append(FormatOptionalU64(root, "command_seq"));
                    builder.Append(" requested=").Append(DescribeOptionalRequestedDevice(root));
                    builder.Append(" resolved=").Append(DescribeOptionalResolvedDevice(root));
                    builder.Append(" requestedDefault=").Append(FormatOptionalBool(root, "requested_default"));
                    builder.Append(" requestedMatched=").Append(FormatOptionalBool(root, "requested_matched"));
                    builder.Append(" fellBackToDefault=").Append(FormatOptionalBool(root, "fell_back_to_default"));
                    builder.Append(" rate=").Append(FormatOptionalU64(root, "sample_rate"));
                    builder.Append(" channels=").Append(FormatOptionalU64(root, "channels"));
                    builder.Append(" sampleFormat=").Append(FormatOptionalText(root, "sample_format", 24));
                    builder.Append(" bufferMode=").Append(FormatOptionalText(root, "buffer_mode", 48));
                    if (direction == "capture")
                        builder.Append(" openAttempt=").Append(FormatOptionalU64(root, "open_attempt"));
                    break;
                case "first-callback":
                    if (direction == "capture")
                        builder.Append(" commandSeq=").Append(FormatOptionalU64(root, "command_seq"));
                    builder.Append(" callbackFrames=").Append(FormatOptionalU64(root, "callback_frames"));
                    builder.Append(" elapsedMs=").Append(FormatOptionalU64(root, "elapsed_ms"));
                    if (direction == "capture")
                        builder.Append(" openAttempt=").Append(FormatOptionalU64(root, "open_attempt"));
                    break;
                case "retrying":
                    builder.Append(" commandSeq=").Append(FormatOptionalU64(root, "command_seq"));
                    builder.Append(" retryAttempt=").Append(FormatOptionalU64(root, "retry_attempt"));
                    builder.Append(" retryDelayMs=").Append(FormatOptionalU64(root, "retry_delay_ms"));
                    builder.Append(" openAttempt=").Append(FormatOptionalU64(root, "open_attempt"));
                    break;
                case "stopped":
                    if (direction == "capture")
                    {
                        builder.Append(" commandSeq=").Append(FormatOptionalU64(root, "command_seq"));
                        builder.Append(" openAttempt=").Append(FormatOptionalU64(root, "open_attempt"));
                        builder.Append(" elapsedMs=").Append(FormatOptionalU64(root, "elapsed_ms"));
                        if (root.TryGetProperty("final_window", out var finalWindow) &&
                            finalWindow.ValueKind == JsonValueKind.Object)
                        {
                            builder.Append(" finalWindowPresent=true finalCallbacks=")
                                .Append(FormatOptionalU64(finalWindow, "callbacks"));
                            builder.Append(' ').Append(DescribeSignalWindow(finalWindow, "raw_input", "finalRaw"));
                            builder.Append(' ').Append(DescribeSignalWindow(finalWindow, "pre_dsp", "finalPreDsp"));
                            builder.Append(' ').Append(DescribeSignalWindow(finalWindow, "post_dsp", "finalPostDsp"));
                            builder.Append(' ').Append(DescribeSignalWindow(finalWindow, "post_gain", "finalPostGain"));
                        }
                        else
                        {
                            builder.Append(" finalWindowPresent=false");
                        }
                    }
                    break;
                case "stop-failed" when direction == "capture":
                    builder.Append(" commandSeq=").Append(FormatOptionalU64(root, "command_seq"));
                    builder.Append(" openAttempt=").Append(FormatOptionalU64(root, "open_attempt"));
                    builder.Append(" elapsedMs=").Append(FormatOptionalU64(root, "elapsed_ms"));
                    break;
                case "error" when direction == "playback":
                    builder.Append(" requested=").Append(DescribeOptionalRequestedDevice(root));
                    builder.Append(" requestedDefault=").Append(FormatOptionalBool(root, "requested_default"));
                    builder.Append(" errorCode=").Append(FormatOptionalText(root, "error_code", 48));
                    builder.Append(" error=").Append(FormatOptionalText(root, "error", 160));
                    break;
                default:
                    builder.Append(" extensionFieldsIgnored=true");
                    break;
            }

            builder.Append(" payloadBytes=").Append(payloadBytes);
            details = builder.ToString();
            return true;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    private static void LogNativeMediaDiagnostics(
        JsonElement root,
        int payloadBytes,
        int managedGeneration)
    {
        foreach (var line in DescribeNativeMediaDiagnosticsForDiagnostics(root, payloadBytes))
            VoiceDiagnostics.Log(line.Category, $"managedGeneration={managedGeneration} {line.Details}");
    }

    internal static bool TryDescribeNativeDspInputForDiagnostics(string json, out string details)
    {
        details = string.Empty;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            details = DescribeNativeDspInputForDiagnostics(doc.RootElement);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    private static string DescribeNativeDspInputForDiagnostics(JsonElement root)
        => $"dspConfigGeneration={FormatOptionalU64(root, "dsp_config_generation")} " +
           $"dspRequestedAec={FormatOptionalBool(root, "dsp_requested_aec")} dspRequestedAgc={FormatOptionalBool(root, "dsp_requested_agc")} dspRequestedNs={FormatOptionalBool(root, "dsp_requested_ns")} dspRequestedNsVeryHigh={FormatOptionalBool(root, "dsp_requested_ns_very_high")} dspRequestedHpf={FormatOptionalBool(root, "dsp_requested_hpf")} " +
           $"dspApmLoaded={FormatOptionalBool(root, "dsp_apm_loaded")} dspConfigFullyApplied={FormatOptionalBool(root, "dsp_config_fully_applied")} " +
           $"dspAppliedAec={FormatOptionalBool(root, "dsp_applied_aec")} dspAppliedAgc={FormatOptionalBool(root, "dsp_applied_agc")} dspAppliedNs={FormatOptionalBool(root, "dsp_applied_ns")} dspAppliedNsVeryHigh={FormatOptionalBool(root, "dsp_applied_ns_very_high")} dspAppliedHpf={FormatOptionalBool(root, "dsp_applied_hpf")} " +
           $"inputGain={FormatOptionalDouble(root, "input_gain", "0.#########")} vadThreshold={FormatOptionalDouble(root, "input_vad_threshold", "0.#########")} noiseGateThreshold={FormatOptionalDouble(root, "input_noise_gate_threshold", "0.#########")}";

    internal static bool TryDescribeNativeMediaReceiveForDiagnostics(string json, out string details)
    {
        details = string.Empty;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            details = DescribeNativeMediaReceiveForDiagnostics(doc.RootElement);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    private static string DescribeNativeMediaReceiveForDiagnostics(JsonElement root)
    {
        if (!root.TryGetProperty("media_receive", out var receive) ||
            receive.ValueKind != JsonValueKind.Object)
            return "mediaReceivePresent=false";
        return "mediaReceivePresent=true " +
               $"mediaPeers={FormatOptionalU64(receive, "active_peers")} ingressOverflow={FormatOptionalU64(receive, "ingress_queue_overflow")} ingressDepth={FormatOptionalU64(receive, "ingress_queue_depth_current")} ingressDepthMax={FormatOptionalU64(receive, "ingress_queue_depth_max")} ingressPeerDepthMax={FormatOptionalU64(receive, "ingress_peer_queue_depth_max")} " +
               $"sequenceGaps={FormatOptionalU64(receive, "sequence_gaps")} localMediaGapFrames={FormatOptionalU64(receive, "local_media_gap_frames")} reorderedRecovered={FormatOptionalU64(receive, "reordered_recovered")} lateDrops={FormatOptionalU64(receive, "late_drops")} duplicateDrops={FormatOptionalU64(receive, "duplicate_drops")} encodedOverflowDrops={FormatOptionalU64(receive, "encoded_overflow_drops")} deadlineLosses={FormatOptionalU64(receive, "deadline_losses")} " +
               $"dredFrames={FormatOptionalU64(receive, "dred_frames")} fecFrames={FormatOptionalU64(receive, "fec_frames")} plcFrames={FormatOptionalU64(receive, "plc_frames")} decoderResets={FormatOptionalU64(receive, "decoder_resets")} talkspurtResets={FormatOptionalU64(receive, "talkspurt_resets")} underruns={FormatOptionalU64(receive, "underruns")} rebuffers={FormatOptionalU64(receive, "rebuffers")} latencyCatchupDrops={FormatOptionalU64(receive, "latency_catchup_drops")} " +
               $"targetFramesMax={FormatOptionalU64(receive, "target_frames_max")} targetFramesCurrentMax={FormatOptionalU64(receive, "target_frames_current_max")} depthFramesMax={FormatOptionalU64(receive, "depth_frames_max")} depthFramesCurrent={FormatOptionalU64(receive, "depth_frames_current")} rtpJitterMsMax={FormatOptionalDouble(receive, "rtp_jitter_ms_max", "0.###")}";
    }

    private static void LogNativeRtcControlPeers(JsonElement root, int payloadBytes, int managedGeneration)
    {
        if (!root.TryGetProperty("rtc_control_peers", out var peers) ||
            peers.ValueKind != JsonValueKind.Array)
            return;
        var count = 0;
        foreach (var peer in peers.EnumerateArray())
        {
            if (peer.ValueKind != JsonValueKind.Object ||
                count++ >= SidecarProtocol.MaxPeerLevelsPerBatch)
                continue;
            VoiceDiagnostics.Log(
                "sidecar.native.rtc-control-peer",
                $"managedGeneration={managedGeneration} peer=\"{FormatOptionalText(peer, "peer_id", 64)}\" desiredGeneration={FormatOptionalU64(peer, "desired_generation")} appliedGeneration={FormatOptionalU64(peer, "applied_generation")} payloadBytes={payloadBytes}");
        }
    }

    private static void LogNativeNetworkPaths(JsonElement root, int payloadBytes, int managedGeneration)
    {
        foreach (var line in DescribeNativeNetworkPathsForDiagnostics(root, payloadBytes))
            VoiceDiagnostics.Log(line.Category, $"managedGeneration={managedGeneration} {line.Details}");
    }

    internal static bool TryDescribeNativeNetworkPathsForDiagnostics(
        string json,
        int payloadBytes,
        out SidecarDiagnosticLogLine[] lines)
    {
        lines = Array.Empty<SidecarDiagnosticLogLine>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            lines = DescribeNativeNetworkPathsForDiagnostics(doc.RootElement, payloadBytes);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    private static SidecarDiagnosticLogLine[] DescribeNativeNetworkPathsForDiagnostics(
        JsonElement root,
        int payloadBytes)
    {
        if (!root.TryGetProperty("network_paths", out var paths) ||
            paths.ValueKind != JsonValueKind.Array)
            return Array.Empty<SidecarDiagnosticLogLine>();
        var lines = new List<SidecarDiagnosticLogLine>();
        foreach (var path in paths.EnumerateArray())
        {
            if (path.ValueKind != JsonValueKind.Object || lines.Count >= SidecarProtocol.MaxPeerLevelsPerBatch)
                continue;
            lines.Add(new SidecarDiagnosticLogLine(
                "sidecar.native.network-path",
                $"peer=\"{FormatOptionalText(path, "peer_id", 64)}\" generation={FormatOptionalU64(path, "generation")} state={FormatOptionalText(path, "candidate_state", 32)} iceState={FormatOptionalText(path, "ice_connection_state", 32)} localType={FormatOptionalText(path, "local_candidate_type", 24)} remoteType={FormatOptionalText(path, "remote_candidate_type", 24)} localProtocol={FormatOptionalText(path, "local_candidate_protocol", 12)} remoteProtocol={FormatOptionalText(path, "remote_candidate_protocol", 12)} relay={FormatOptionalBool(path, "relay")} selectedPairChanges={FormatOptionalU64(path, "selected_pair_changes")} " +
                $"currentRttMs={FormatOptionalDouble(path, "current_rtt_ms", "0.###")} bandwidthEstimateValid={FormatOptionalBool(path, "bandwidth_estimate_valid")} availableOutgoingBitrate={FormatOptionalDouble(path, "available_outgoing_bitrate", "0.###")} availableIncomingBitrate={FormatOptionalDouble(path, "available_incoming_bitrate", "0.###")} " +
                $"remotePacketsReceived={FormatOptionalU64(path, "remote_packets_received")} remotePacketsLost={FormatOptionalI64(path, "remote_packets_lost")} remoteFractionLost={FormatOptionalDouble(path, "remote_fraction_lost", "0.######")} remoteReportRttMs={FormatOptionalDouble(path, "remote_report_rtt_ms", "0.###")} remoteRttMeasurements={FormatOptionalU64(path, "remote_rtt_measurements")} payloadBytes={payloadBytes}"));
        }
        return lines.ToArray();
    }

    internal static bool TryDescribeNativeAecAvailabilityForDiagnostics(string json, out string details)
    {
        details = string.Empty;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            details = DescribeNativeAecAvailabilityForDiagnostics(doc.RootElement);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    private static string DescribeNativeAecAvailabilityForDiagnostics(JsonElement root)
        => $"aecTimingComplete={FormatOptionalBool(root, "aec_timing_complete")} " +
           $"aecInputTimingPresent={FormatOptionalBool(root, "aec_input_timing_present")} aecOutputTimingPresent={FormatOptionalBool(root, "aec_output_timing_present")} " +
           $"aecRenderTimingPresent={FormatOptionalBool(root, "aec_render_timing_present")} aecCapturePathPresent={FormatOptionalBool(root, "aec_capture_path_present")} " +
           $"aecFallbackReason={FormatOptionalText(root, "aec_fallback_reason", 48)}";

    internal static bool TryDescribeNativeAecTimingForDiagnostics(string json, out string details)
    {
        details = string.Empty;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            details = DescribeNativeAecTimingForDiagnostics(doc.RootElement);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    private static string DescribeNativeAecTimingForDiagnostics(JsonElement root)
        => $"aecDelayMs={ReadU64(root, "aec_delay_ms")} aecRecommendedDelayMs={FormatOptionalU64(root, "aec_recommended_delay_ms")} aecMeasuredDelayMs={ReadU64(root, "aec_measured_delay_ms")} " +
           $"aecInputLatencyMs={FormatOptionalU64WhenPresent(root, "aec_input_latency_ms", "aec_input_timing_present")} aecOutputLatencyMs={FormatOptionalU64WhenPresent(root, "aec_output_latency_ms", "aec_output_timing_present")} " +
           $"aecRenderQueueMs={FormatOptionalU64WhenPresent(root, "aec_render_queue_ms", "aec_render_timing_present")} aecCaptureProcessingMs={FormatOptionalU64WhenPresent(root, "aec_capture_processing_ms", "aec_capture_path_present")} aecCapturePathMs={FormatOptionalU64WhenPresent(root, "aec_capture_path_ms", "aec_capture_path_present")} " +
           DescribeNativeAecAvailabilityForDiagnostics(root) + " " +
           $"aecFrameTimestampValid={FormatOptionalBoolWhenPresent(root, "aec_frame_timestamp_valid", "aec_last_frame_processed_present")} aecLastFrameProcessedAgeMs={FormatOptionalU64WhenPresent(root, "aec_last_frame_processed_age_ms", "aec_last_frame_processed_present")} " +
           $"aecRenderObservations={ReadU64(root, "aec_render_observations")} aecInvalidTimestampSamples={ReadU64(root, "aec_invalid_timestamp_samples")} aecInvalidFrameTimestampSamples={FormatOptionalU64(root, "aec_invalid_frame_timestamp_samples")} aecDelayFrames={ReadU64(root, "aec_delay_frames")}";

    internal static bool TryDescribeNativeMediaDiagnosticsForDiagnostics(
        string json,
        int payloadBytes,
        out SidecarDiagnosticLogLine[] lines)
    {
        lines = Array.Empty<SidecarDiagnosticLogLine>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            lines = DescribeNativeMediaDiagnosticsForDiagnostics(doc.RootElement, payloadBytes);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    private static SidecarDiagnosticLogLine[] DescribeNativeMediaDiagnosticsForDiagnostics(
        JsonElement root,
        int payloadBytes)
    {
        if (!root.TryGetProperty("diagnostics", out var diagnostics) ||
            diagnostics.ValueKind != JsonValueKind.Object)
            return Array.Empty<SidecarDiagnosticLogLine>();

        var lines = new List<SidecarDiagnosticLogLine>(3);
        var schema = FormatOptionalU64(diagnostics, "schema");
        var schemaSupported = FormatSchemaSupport(diagnostics);
        var windowSeq = FormatOptionalU64(diagnostics, "window_seq");
        var windowMs = FormatOptionalU64(diagnostics, "window_ms");
        var mediaStateEventsDropped = FormatOptionalU64(diagnostics, "media_state_events_dropped");
        if (diagnostics.TryGetProperty("capture", out var capture) && capture.ValueKind == JsonValueKind.Object)
        {
            lines.Add(new SidecarDiagnosticLogLine(
                "sidecar.native.capture",
                $"schema={schema} schemaSupported={schemaSupported} windowSeq={windowSeq} windowMs={windowMs} mediaStateEventsDropped={mediaStateEventsDropped} commandSeq={FormatOptionalU64(capture, "command_seq")} streamGeneration={FormatOptionalU64(capture, "stream_generation")} state={FormatOptionalText(capture, "state", 32)} running={FormatOptionalBool(capture, "running")} healthy={FormatOptionalBool(capture, "healthy")} synthetic={FormatOptionalBool(capture, "synthetic")} staleGenerationFrames={FormatOptionalU64(capture, "stale_generation_frames")} " +
                $"requested={DescribeOptionalRequestedDevice(capture)} resolved={DescribeOptionalResolvedDevice(capture)} requestedDefault={FormatOptionalBool(capture, "requested_default")} requestedMatched={FormatOptionalBool(capture, "requested_matched")} fellBackToDefault={FormatOptionalBool(capture, "fell_back_to_default")} " +
                $"rate={FormatOptionalU64(capture, "sample_rate")} channels={FormatOptionalU64(capture, "channels")} sampleFormat={FormatOptionalText(capture, "sample_format", 24)} bufferMode={FormatOptionalText(capture, "buffer_mode", 48)} bufferMinFrames={FormatOptionalU64(capture, "buffer_min_frames")} bufferMaxFrames={FormatOptionalU64(capture, "buffer_max_frames")} " +
                $"openAttempts={FormatOptionalU64(capture, "open_attempts")} streamErrors={FormatOptionalU64(capture, "stream_errors")} retryAttempt={FormatOptionalU64(capture, "retry_attempt")} startToOpenMs={FormatOptionalU64WhenPresent(capture, "start_to_open_ms", "stream_started")} openToFirstCallbackMs={FormatOptionalU64WhenPresent(capture, "open_to_first_callback_ms", "first_callback_seen")} streamAgeMs={FormatOptionalU64WhenPresent(capture, "stream_age_ms", "stream_started")} " +
                $"callbacksTotal={FormatOptionalU64(capture, "callbacks_total")} callbacksWindow={FormatOptionalU64(capture, "callbacks_window")} callbackAgeMs={FormatOptionalU64WhenPresent(capture, "callback_age_ms", "callback_seen")} callbackFramesLast={FormatOptionalU64WhenPresent(capture, "callback_frames_last", "callback_seen")} callbackFramesMin={FormatOptionalU64WhenPresent(capture, "callback_frames_min", "callback_window_seen")} callbackFramesMax={FormatOptionalU64WhenPresent(capture, "callback_frames_max", "callback_window_seen")} callbackIntervalLastUs={FormatOptionalU64WhenPresent(capture, "callback_interval_last_us", "callback_interval_seen")} callbackIntervalMaxUs={FormatOptionalU64WhenPresent(capture, "callback_interval_max_us", "callback_interval_window_seen")} lateCallbacks={FormatOptionalU64(capture, "late_callbacks")} " +
                $"inputFramesTotal={FormatOptionalU64(capture, "input_samples_total")} resampledSamplesTotal={FormatOptionalU64(capture, "resampled_samples_total")} framesProducedTotal={FormatOptionalU64(capture, "frames_produced_total")} accumulatorPending={FormatOptionalU64(capture, "accumulator_pending_samples")} invalidTimestamps={FormatOptionalU64(capture, "invalid_timestamps")} timestampDiscontinuities={FormatOptionalU64(capture, "timestamp_discontinuities")} backendPrerollCallbacks={FormatOptionalU64(capture, "backend_preroll_callbacks")} backendPrerollFrames={FormatOptionalU64(capture, "backend_preroll_frames")} prerollPendingDiscarded={FormatOptionalU64(capture, "preroll_pending_samples_discarded")} egressStaleFrames={FormatOptionalU64(capture, "egress_stale_frames")} egressStaleRecoveries={FormatOptionalU64(capture, "egress_stale_recoveries")} egressStaleDiscardedFrames={FormatOptionalU64(capture, "egress_stale_discarded_frames")} " +
                $"captureClockDeltaSeen={FormatOptionalBool(capture, "capture_clock_delta_seen")} captureClockDeltaLastUs={FormatOptionalU64WhenPresent(capture, "capture_clock_delta_last_us", "capture_clock_delta_seen")} captureClockExpectedDeltaUs={FormatOptionalU64WhenPresent(capture, "capture_clock_expected_delta_us", "capture_clock_delta_seen")} captureClockDeltaErrorUs={FormatOptionalI64WhenPresent(capture, "capture_clock_delta_error_us", "capture_clock_delta_seen")} captureClockBridgeResidualSeen={FormatOptionalBool(capture, "capture_clock_bridge_residual_seen")} captureClockBridgeResidualUs={FormatOptionalI64WhenPresent(capture, "capture_clock_bridge_residual_us", "capture_clock_bridge_residual_seen")} captureClockStatus={FormatOptionalText(capture, "capture_clock_status", 64)} lastTimestampDiscontinuityReason={FormatOptionalText(capture, "last_timestamp_discontinuity_reason", 64)} " +
                $"ringLen={FormatOptionalU64(capture, "ring_len")} ringCapacity={FormatOptionalU64(capture, "ring_capacity")} ringHighWater={FormatOptionalU64(capture, "ring_high_water")} ringDropped={FormatOptionalU64(capture, "ring_dropped")} ringOldestAgeMs={FormatOptionalU64WhenPresent(capture, "ring_oldest_frame_age_ms", "ring_has_frames")} encoderPopAgeLastMs={FormatOptionalU64WhenPresent(capture, "encoder_pop_age_last_ms", "encoder_frame_seen")} encoderPopAgeMaxMs={FormatOptionalU64WhenPresent(capture, "encoder_pop_age_max_ms", "encoder_window_seen")} payloadBytes={payloadBytes}"));

            lines.Add(new SidecarDiagnosticLogLine(
                "sidecar.native.capture-signal",
                $"schema={schema} schemaSupported={schemaSupported} windowSeq={windowSeq} windowMs={windowMs} mediaStateEventsDropped={mediaStateEventsDropped} " +
                DescribeSignalWindow(capture, "raw_input", "raw") + " " +
                DescribeSignalWindow(capture, "pre_dsp", "preDsp") + " " +
                DescribeSignalWindow(capture, "post_dsp", "postDsp") + " " +
                DescribeSignalWindow(capture, "post_gain", "postGain") +
                $" payloadBytes={payloadBytes}"));
        }

        if (diagnostics.TryGetProperty("playback", out var playback) && playback.ValueKind == JsonValueKind.Object)
        {
            lines.Add(new SidecarDiagnosticLogLine(
                "sidecar.native.playback",
                $"schema={schema} schemaSupported={schemaSupported} windowSeq={windowSeq} windowMs={windowMs} mediaStateEventsDropped={mediaStateEventsDropped} streamGeneration={FormatOptionalU64(playback, "stream_generation")} state={FormatOptionalText(playback, "state", 32)} running={FormatOptionalBool(playback, "running")} " +
                $"requested={DescribeOptionalRequestedDevice(playback)} resolved={DescribeOptionalResolvedDevice(playback)} requestedDefault={FormatOptionalBool(playback, "requested_default")} requestedMatched={FormatOptionalBool(playback, "requested_matched")} fellBackToDefault={FormatOptionalBool(playback, "fell_back_to_default")} " +
                $"rate={FormatOptionalU64(playback, "sample_rate")} channels={FormatOptionalU64(playback, "channels")} sampleFormat={FormatOptionalText(playback, "sample_format", 24)} bufferMode={FormatOptionalText(playback, "buffer_mode", 48)} bufferMinFrames={FormatOptionalU64(playback, "buffer_min_frames")} bufferMaxFrames={FormatOptionalU64(playback, "buffer_max_frames")} " +
                $"callbacksTotal={FormatOptionalU64(playback, "callbacks_total")} callbackAgeMs={FormatOptionalU64WhenPresent(playback, "callback_age_ms", "callback_seen")} callbackFramesLast={FormatOptionalU64WhenPresent(playback, "callback_frames_last", "callback_seen")} callbackIntervalLastUs={FormatOptionalU64WhenPresent(playback, "callback_interval_last_us", "callback_interval_seen")} callbackIntervalMaxUs={FormatOptionalU64WhenPresent(playback, "callback_interval_max_us", "callback_interval_window_seen")} streamErrors={FormatOptionalU64(playback, "stream_errors")} ringLen={FormatOptionalU64(playback, "ring_len")} ringDropped={FormatOptionalU64(playback, "ring_dropped")} payloadBytes={payloadBytes}"));
        }

        return lines.ToArray();
    }

    private static string DescribeSignalWindow(JsonElement parent, string propertyName, string prefix)
    {
        if (!parent.TryGetProperty(propertyName, out var signal) || signal.ValueKind != JsonValueKind.Object)
            return $"{prefix}Present=false";
        return $"{prefix}Present=true {prefix}Samples={FormatOptionalU64(signal, "samples")} {prefix}DroppedRecords={FormatOptionalU64(signal, "dropped_records")} {prefix}Nonfinite={FormatOptionalU64(signal, "nonfinite_samples")} {prefix}NearClip={FormatOptionalU64(signal, "near_clip_samples")} {prefix}HardClip={FormatOptionalU64(signal, "hard_clip_samples")} {prefix}SilentFrames={FormatOptionalU64(signal, "silent_frames")} {prefix}Peak={FormatOptionalDouble(signal, "peak", "0.000000")} {prefix}Rms={FormatOptionalDouble(signal, "rms", "0.000000")} {prefix}Dc={FormatOptionalDouble(signal, "dc", "0.000000")}";
    }

    private static string FormatSchemaSupport(JsonElement root)
        => TryReadU64(root, "schema", out var schema)
            ? (schema == SupportedMediaDiagnosticsSchema).ToString().ToLowerInvariant()
            : "na";

    private static string FormatOptionalU64(JsonElement root, string name)
        => TryReadU64(root, name, out var value)
            ? value.ToString(CultureInfo.InvariantCulture)
            : "na";

    private static string FormatOptionalU64WhenPresent(
        JsonElement root,
        string valueName,
        string presenceName)
        => TryReadBool(root, presenceName, out var present) && present
            ? FormatOptionalU64(root, valueName)
            : "na";

    private static string FormatOptionalI64(JsonElement root, string name)
        => TryReadI64(root, name, out var value)
            ? value.ToString(CultureInfo.InvariantCulture)
            : "na";

    private static string FormatOptionalI64WhenPresent(
        JsonElement root,
        string valueName,
        string presenceName)
        => TryReadBool(root, presenceName, out var present) && present
            ? FormatOptionalI64(root, valueName)
            : "na";

    private static string FormatOptionalDouble(JsonElement root, string name, string format)
        => TryReadDouble(root, name, out var value)
            ? value.ToString(format, CultureInfo.InvariantCulture)
            : "na";

    private static string FormatOptionalBool(JsonElement root, string name)
        => TryReadBool(root, name, out var value)
            ? value.ToString().ToLowerInvariant()
            : "na";

    private static string FormatOptionalBoolWhenPresent(
        JsonElement root,
        string valueName,
        string presenceName)
        => TryReadBool(root, presenceName, out var present) && present
            ? FormatOptionalBool(root, valueName)
            : "na";

    private static string FormatOptionalText(JsonElement root, string name, int maxChars)
    {
        var value = ReadString(root, name);
        return string.IsNullOrEmpty(value) ? "na" : SafeDiagnosticText(value, maxChars);
    }

    private static string DescribeOptionalRequestedDevice(JsonElement root)
    {
        var value = ReadString(root, "requested_device");
        if (!string.IsNullOrEmpty(value)) return DescribeDeviceForDiagnostics(value);
        return TryReadBool(root, "requested_default", out var requestedDefault) && requestedDefault
            ? "default=true"
            : "na";
    }

    private static string DescribeOptionalResolvedDevice(JsonElement root)
    {
        var value = ReadString(root, "resolved_device");
        return string.IsNullOrEmpty(value) ? "na" : DescribeDeviceForDiagnostics(value);
    }

    private static bool TryReadU64(JsonElement root, string name, out ulong value)
    {
        value = 0;
        return root.TryGetProperty(name, out var property) && property.TryGetUInt64(out value);
    }

    private static bool TryReadI64(JsonElement root, string name, out long value)
    {
        value = 0;
        return root.TryGetProperty(name, out var property) && property.TryGetInt64(out value);
    }

    private static ulong ReadU64(JsonElement root, string name)
        => TryReadU64(root, name, out var value) ? value : 0;

    private static double ReadDouble(JsonElement root, string name)
        => root.TryGetProperty(name, out var property) && property.TryGetDouble(out var value) && double.IsFinite(value)
            ? value
            : 0;

    private static bool TryReadDouble(JsonElement root, string name, out double value)
    {
        value = 0;
        return root.TryGetProperty(name, out var property) &&
               property.TryGetDouble(out value) &&
               double.IsFinite(value);
    }

    private static bool ReadBool(JsonElement root, string name)
        => root.TryGetProperty(name, out var property) &&
           (property.ValueKind == JsonValueKind.True ||
            (property.ValueKind == JsonValueKind.Number && property.TryGetInt32(out var value) && value != 0));

    private static bool TryReadBool(JsonElement root, string name, out bool value)
    {
        value = false;
        if (!root.TryGetProperty(name, out var property)) return false;
        if (property.ValueKind == JsonValueKind.True)
        {
            value = true;
            return true;
        }
        if (property.ValueKind == JsonValueKind.False)
            return true;
        if (property.ValueKind != JsonValueKind.Number || !property.TryGetInt32(out var numeric))
            return false;
        value = numeric != 0;
        return true;
    }

    private static string ReadString(JsonElement root, string name)
        => root.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString() ?? string.Empty
            : string.Empty;

    private void HeartbeatLoop(object? state)
    {
        var workerState = (ReaderLoopState)state!;
        var writer = workerState.Writer;
        var managedGeneration = workerState.ManagedGeneration;
        var heartbeatState = workerState.Heartbeat;
        var ping = SidecarProtocol.PingFrame();
        while (IsWorkerGenerationCurrent(
                   _running,
                   Volatile.Read(ref _startGeneration),
                   managedGeneration))
        {
            Thread.Sleep(PingIntervalMs);
            if (!IsWorkerGenerationCurrent(
                    _running,
                    Volatile.Read(ref _startGeneration),
                    managedGeneration))
                break;
            var sentPingRound = Volatile.Read(ref heartbeatState.SentPingRound);
            var acknowledgedPingRound = Volatile.Read(ref heartbeatState.AcknowledgedPingRound);
            var lastInboundTick = Volatile.Read(ref heartbeatState.LastInboundTick);
            var nowTick = Environment.TickCount64;
            if (IsHeartbeatUnresponsive(
                    sentPingRound,
                    acknowledgedPingRound,
                    lastInboundTick,
                    nowTick))
            {
                var unansweredPings = Math.Max(0, sentPingRound - acknowledgedPingRound);
                var sinceInbound = Math.Max(0, nowTick - lastInboundTick);
                VoiceDiagnostics.Log(
                    "sidecar",
                    $"heartbeat: unansweredPings={unansweredPings} sinceInbound={sinceInbound}ms -> Dead");
                RaiseDead("heartbeat pong timeout", managedGeneration);
                break;
            }
            try
            {
                Interlocked.Increment(ref heartbeatState.SentPingRound);
                writer.Write(ping);
                if (workerState.LocalOnly)
                    SynchronizeDiagnosticsSampling(VoiceDiagnostics.IsEnabled);
            }
            catch (Exception ex)
            {
                VoiceDiagnostics.Log("sidecar.heartbeat", $"event=write-failed error={ExceptionDiagnostic(ex)}");
                RaiseDead("heartbeat write failed", managedGeneration);
                break;
            }
        }
    }

    private void SetHealth(CaptureHealth health) => Volatile.Write(ref _health, (int)health);

    internal static bool IsRecoverableHelperError(string? code)
        => string.Equals(code, "mic-error", StringComparison.OrdinalIgnoreCase);

    internal static bool IsHandshakePending(long startedAt, long now)
        => now >= startedAt && now - startedAt < HandshakeTimeoutMs;

    internal bool IsHeartbeatUnresponsive(
        long sentPingRound,
        long acknowledgedPingRound,
        long lastInboundTick,
        long nowTick)
    {
        var unansweredPings = Math.Max(0, sentPingRound - acknowledgedPingRound);
        if (unansweredPings >= HardMissedPongLimit)
            return true;
        return unansweredPings >= MissedPongLimit
            && nowTick >= lastInboundTick
            && nowTick - lastInboundTick > (long)PingIntervalMs * MissedPongLimit;
    }

    private static bool IsKnownStreamingControlOp(string op)
        => op is "error"
            or "pong"
            or "local-sdp"
            or "local-candidate"
            or "peer-state"
            or "level"
            or "peer-levels"
            or "devices"
            or "media-state"
            or "stats"
            or "obs-recording-status";

    internal static bool IsWorkerGenerationCurrent(bool running, int currentGeneration, int workerGeneration)
        => running && currentGeneration == workerGeneration;

    private static long DeadNotificationState(int generation, bool raised)
        => unchecked(((long)generation << 1) | (raised ? 1L : 0L));

    internal static void ResetDeadNotification(ref long state, int generation)
        => Volatile.Write(ref state, DeadNotificationState(generation, raised: false));

    internal static bool TryBeginDeadNotification(ref long state, int generation)
    {
        var expected = DeadNotificationState(generation, raised: false);
        return Interlocked.CompareExchange(
            ref state,
            DeadNotificationState(generation, raised: true),
            expected) == expected;
    }

    internal static bool TryBeginCurrentGenerationDeath(
        ref long state,
        bool running,
        int currentGeneration,
        int failingGeneration)
        => IsWorkerGenerationCurrent(running, currentGeneration, failingGeneration)
           && TryBeginDeadNotification(ref state, failingGeneration);

    private void PublishObsRecordingStatus(VoiceObsRecordingStatus status)
    {
        try { OnObsRecordingStatus?.Invoke(status); }
        catch (Exception ex)
        {
            VoiceDiagnostics.Log("sidecar.event",
                $"op=obs-recording-status event=handler-failed error={ExceptionDiagnostic(ex)}");
        }
    }

    private void RaiseDead(string reason, int managedGeneration)
    {
        lock (_gate)
        {
            if (!TryBeginCurrentGenerationDeath(
                    ref _deadNotificationState,
                    _running,
                    Volatile.Read(ref _startGeneration),
                    managedGeneration))
                return;

            VoicePeerPaths.Stop(_pathSession);
            SetHealth(CaptureHealth.Dead);
        }
        PublishObsRecordingStatus(VoiceObsRecordingStatus.WaitingForVoice);
        VoiceDiagnostics.Log("sidecar.lifecycle", $"event=dead reason=\"{SafeDiagnosticText(reason, 160)}\"");
        try { OnDead?.Invoke(reason); }
        catch (Exception ex)
        {
            VoiceDiagnostics.Log("sidecar.event", $"op=dead event=handler-failed error={ExceptionDiagnostic(ex)}");
        }
    }

    public void Dispose() => Stop();
}

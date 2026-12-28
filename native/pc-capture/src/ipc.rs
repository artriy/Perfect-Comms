use crate::audio::{
    monotonic_ns, now_ns, peak, plan_hfp_audio_route, spawn_cubeb_capture, spawn_cubeb_playback,
    AecTiming, HfpRoutePlan, MicrophoneMonitorState, PlaybackProgress, ToneSource,
};
use crate::codec::{EncodedPacketBuffer, EncodedRtpPacket, OpusCodec, MAX_CONCEAL_FRAMES};
use crate::diagnostics::{
    media_state_json, send_media_state, CaptureDiagnostics, MediaDiagnostics, MediaStateEvent,
    StreamDescriptor,
};
use crate::engine::reset_decoded_peer_timeline;
use crate::gamestate::{GameState, LocalState, PeerState};
use crate::input::{
    InputConfig, LevelCadence, NoiseGate, PeerLevelCadence, TelemetryMailbox, TELEMETRY_INTERVAL,
};
use crate::mix::{Mixer, PeerJitter};
use crate::proto;
use crate::proto::{
    capture_frame_ring, encode_control, error_json, level_json, local_candidate_json,
    local_sdp_json, parse_inbound, peer_levels_json, peer_state_json, pong_json, ready_json,
    stats_json_with_diagnostics, AudioFrame, AudioOutFrame, CaptureFrameConsumer,
    CaptureFrameMetadata, CaptureFrameProducer, CaptureMode, DeviceInfo, Frame, InboundOp,
    MediaReceiveStats, NetworkPathStats, PlaybackRing, PROTO_VERSION, RING_CAPACITY,
};
use crate::rtc::{LocalSignal, NativeCounters, RtcEngine};
use parking_lot::{Condvar as ParkingCondvar, Mutex as ParkingMutex};
use std::collections::{HashMap, VecDeque};
use std::io::{BufRead, BufReader, Write};
use std::net::{Shutdown, TcpListener, TcpStream};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::mpsc::{Receiver, Sender, SyncSender};
use std::sync::{Arc, Condvar, Mutex};
use std::time::{Duration, Instant};

pub const MAX_FRAME_LEN: usize = 1 << 20;
const CONTROL_EOF_CLEANUP_DEADLINE: Duration = Duration::from_secs(8);
const PLAYBACK_SPAWN_THROTTLE: Duration = Duration::from_secs(1);
const PLAYBACK_START_TIMEOUT: Duration = Duration::from_secs(5);
const PLAYBACK_START_CAPTURE_WAIT: Duration = Duration::from_secs(60);
pub(crate) const PLAYBACK_CALLBACK_STALL_TIMEOUT: Duration = Duration::from_secs(3);
const PLAYBACK_STOP_TIMEOUT: Duration = Duration::from_millis(750);
const CAPTURE_STOP_TIMEOUT: Duration = Duration::from_secs(3);
const ENCODER_PRIVACY_EPOCH_TIMEOUT: Duration = Duration::from_secs(3);
const PLAYBACK_WATCHDOG_INTERVAL: Duration = Duration::from_millis(100);
const CRITICAL_FAILURE_POLL_INTERVAL: Duration = Duration::from_millis(100);
const MONITOR_RING_CAPACITY_PAIRS: usize = proto::SAMPLE_RATE as usize * 2;
const MAX_MONITOR_DELAY_MS: u32 = 1500;
const MAX_PLAYBACK_ERROR_CHARS: usize = 512;
const CAPTURE_EGRESS_INTERVAL: Duration = Duration::from_millis(20);
const CAPTURE_EGRESS_MAX_CALLBACK_AGE_NS: u64 = 100_000_000;
const RECEIVE_INGRESS_DRAIN_BUDGET: Duration = Duration::from_millis(2);
const HFP_CAPTURE_CALLBACK_TIMEOUT: Duration = Duration::from_secs(2);
const HFP_CAPTURE_CALLBACK_POLL_INTERVAL: Duration = Duration::from_millis(10);

fn duration_ns(duration: Duration) -> u64 {
    duration.as_nanos().min(u64::MAX as u128) as u64
}

fn playback_error_code(error: &str) -> &'static str {
    let normalized = error.to_ascii_lowercase();
    if normalized.contains("permission")
        || normalized.contains("access denied")
        || normalized.contains("access is denied")
    {
        "permission-denied"
    } else if normalized.contains("device busy")
        || normalized.contains("devicebusy")
        || normalized.contains("in use")
    {
        "device-busy"
    } else if normalized.contains("unavailable")
        || normalized.contains("not available")
        || normalized.contains("no output device")
        || normalized.contains("disconnected")
        || normalized.contains("invalidated")
    {
        "device-unavailable"
    } else if normalized.contains("unsupported")
        || normalized.contains("not supported")
        || normalized.contains("notsupported")
        || normalized.contains("invalidformat")
        || normalized.contains("invalid format")
        || normalized.contains("invalidparameter")
        || normalized.contains("invalid parameter")
        || normalized.contains("sample format")
        || normalized.contains("sample rate")
        || normalized.contains("stream configuration")
    {
        "unsupported-config"
    } else if normalized.contains("timed out") || normalized.contains("timeout") {
        "timeout"
    } else if normalized.contains("callback") {
        "stream-error"
    } else {
        "open-failed"
    }
}

fn compact_playback_error(error: &str) -> String {
    let mut compact = String::with_capacity(error.len().min(MAX_PLAYBACK_ERROR_CHARS));
    let mut previous_space = false;
    for character in error.chars().take(MAX_PLAYBACK_ERROR_CHARS) {
        let character = if character.is_control() {
            ' '
        } else {
            character
        };
        if character.is_whitespace() {
            if previous_space {
                continue;
            }
            compact.push(' ');
            previous_space = true;
        } else {
            compact.push(character);
            previous_space = false;
        }
    }
    compact.trim().to_string()
}

#[derive(Clone)]
struct SessionSupervisor {
    stopping: Arc<AtomicBool>,
    failures: Sender<String>,
}

impl SessionSupervisor {
    fn report(&self, worker: &str, detail: &str) {
        if !self.stopping.load(Ordering::Acquire) {
            let _ = self.failures.send(format!("{worker}: {detail}"));
        }
    }
}

#[derive(Clone)]
struct PlaybackSupervision {
    progress: Arc<PlaybackProgress>,
    aec_timing: Arc<AecTiming>,
    media_diagnostics: Arc<MediaDiagnostics>,
    media_events: SyncSender<MediaStateEvent>,
    session: SessionSupervisor,
}

#[derive(Clone)]
struct TelemetrySources {
    counters: Arc<NativeCounters>,
    capture_ring: CaptureFrameConsumer,
    playback_ring: Arc<Mutex<PlaybackRing>>,
    dsp: Arc<Mutex<crate::dsp::Dsp>>,
    input: Arc<Mutex<InputConfig>>,
    aec_timing: Arc<AecTiming>,
    media_diagnostics: Arc<MediaDiagnostics>,
    rtc: Option<Arc<RtcEngine>>,
    rtc_scheduler: Arc<RtcOpScheduler>,
    #[cfg(windows)]
    obs_recording: Arc<crate::obs_recording::Shared>,
}

fn panic_detail(payload: &(dyn std::any::Any + Send)) -> &str {
    if let Some(message) = payload.downcast_ref::<&str>() {
        message
    } else if let Some(message) = payload.downcast_ref::<String>() {
        message.as_str()
    } else {
        "unknown panic payload"
    }
}

fn spawn_critical_worker<F>(
    worker: &'static str,
    supervisor: SessionSupervisor,
    run: F,
) -> std::thread::JoinHandle<()>
where
    F: FnOnce() + Send + 'static,
{
    std::thread::Builder::new()
        .name(format!("pc-capture-{worker}"))
        .spawn(move || {
            let outcome = std::panic::catch_unwind(std::panic::AssertUnwindSafe(run));
            if supervisor.stopping.load(Ordering::Acquire) {
                return;
            }
            let detail = match &outcome {
                Ok(()) => "exited unexpectedly".to_string(),
                Err(payload) => format!("panicked: {}", panic_detail(payload.as_ref())),
            };
            supervisor.report(worker, &detail);
        })
        .unwrap_or_else(|error| panic!("cannot spawn critical worker {worker}: {error}"))
}

fn spawn_rtc<F>(
    name: &'static str,
    supervisor: &SessionSupervisor,
    rtc: Option<Arc<RtcEngine>>,
    run: F,
) -> Option<std::thread::JoinHandle<()>>
where
    F: FnOnce(Arc<RtcEngine>) + Send + 'static,
{
    rtc.map(|rtc| spawn_critical_worker(name, supervisor.clone(), move || run(rtc)))
}

fn spawn_critical_failure_monitor(
    shutdown_stream: TcpStream,
    session_stopping: Arc<AtomicBool>,
    failures: Receiver<String>,
) -> std::thread::JoinHandle<()> {
    std::thread::Builder::new()
        .name("pc-capture-critical-monitor".to_string())
        .spawn(move || loop {
            match failures.recv_timeout(CRITICAL_FAILURE_POLL_INTERVAL) {
                Ok(reason) => {
                    if session_stopping.swap(true, Ordering::AcqRel) {
                        break;
                    }
                    eprintln!("pc-capture: critical media failure: {reason}; closing session");
                    let _ = shutdown_stream.shutdown(Shutdown::Both);
                    break;
                }
                Err(std::sync::mpsc::RecvTimeoutError::Timeout) => {
                    if session_stopping.load(Ordering::Acquire) {
                        break;
                    }
                }
                Err(std::sync::mpsc::RecvTimeoutError::Disconnected) => break,
            }
        })
        .unwrap_or_else(|error| panic!("cannot spawn critical failure monitor: {error}"))
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum PlaybackWatchdogFailure {
    StartupTimedOut,
    CallbackStalled,
}

impl PlaybackWatchdogFailure {
    fn detail(self) -> &'static str {
        match self {
            Self::StartupTimedOut => "output stream startup timed out",
            Self::CallbackStalled => "output callback stalled with queued audio",
        }
    }
}

#[derive(Default)]
struct PlaybackWatchdog {
    observed_callback_ns: u64,
    stalled_since_ns: Option<u64>,
    startup_origin_ns: u64,
}

impl PlaybackWatchdog {
    fn defer_startup_while_capture_opens(&mut self, now_ns: u64, capture_opening_since_ns: u64) {
        if capture_opening_since_ns != 0
            && now_ns.saturating_sub(capture_opening_since_ns)
                < duration_ns(PLAYBACK_START_CAPTURE_WAIT)
        {
            self.startup_origin_ns = now_ns;
        }
    }

    fn observe(
        &mut self,
        now_ns: u64,
        worker_running: bool,
        spawned_ns: u64,
        started_ns: u64,
        callback_ns: u64,
        queued_pairs: usize,
    ) -> Option<PlaybackWatchdogFailure> {
        if !worker_running {
            self.observed_callback_ns = 0;
            self.stalled_since_ns = None;
            return None;
        }

        if started_ns == 0 {
            self.observed_callback_ns = 0;
            self.stalled_since_ns = None;
            if spawned_ns != 0
                && now_ns.saturating_sub(spawned_ns.max(self.startup_origin_ns))
                    >= duration_ns(PLAYBACK_START_TIMEOUT)
            {
                return Some(PlaybackWatchdogFailure::StartupTimedOut);
            }
            return None;
        }

        if queued_pairs == 0 {
            self.observed_callback_ns = callback_ns;
            self.stalled_since_ns = None;
            return None;
        }

        if callback_ns != self.observed_callback_ns {
            self.observed_callback_ns = callback_ns;
            self.stalled_since_ns = None;
            return None;
        }

        match self.stalled_since_ns {
            None => self.stalled_since_ns = Some(now_ns),
            Some(stalled_since)
                if now_ns.saturating_sub(stalled_since)
                    >= duration_ns(PLAYBACK_CALLBACK_STALL_TIMEOUT) =>
            {
                return Some(PlaybackWatchdogFailure::CallbackStalled);
            }
            Some(_) => {}
        }
        None
    }
}

/// Arms a fail-safe for teardown work that can block inside platform audio/RTC code.
/// Completion wakes and joins the watchdog immediately; a healthy shutdown never waits
/// for the deadline to elapse.
struct CleanupDeadline {
    state: Arc<(Mutex<bool>, Condvar)>,
    handle: std::thread::JoinHandle<()>,
}

impl CleanupDeadline {
    fn arm<F>(timeout: Duration, on_timeout: F) -> std::io::Result<Self>
    where
        F: FnOnce() + Send + 'static,
    {
        let state = Arc::new((Mutex::new(false), Condvar::new()));
        let thread_state = state.clone();
        let handle = std::thread::Builder::new()
            .name("pc-capture-cleanup-deadline".to_string())
            .spawn(move || {
                let (complete, wake) = &*thread_state;
                let should_fire = match complete.lock() {
                    Ok(complete) => match wake.wait_timeout_while(complete, timeout, |done| !*done)
                    {
                        Ok((complete, wait)) => wait.timed_out() && !*complete,
                        Err(_) => true,
                    },
                    Err(_) => true,
                };
                if should_fire {
                    on_timeout();
                }
            })?;
        Ok(Self { state, handle })
    }

    fn complete(self) {
        let Self { state, handle } = self;
        let (complete, wake) = &*state;
        let mut complete = complete.lock().unwrap_or_else(|poison| poison.into_inner());
        *complete = true;
        wake.notify_all();
        drop(complete);
        let _ = handle.join();
    }
}

pub struct ServerConfig {
    pub handshake_path: PathBuf,
    pub token: String,
    pub synthetic: bool,
    pub owner_pid: Option<u32>,
    /// Production helpers use a hard deadline so device/RTC teardown cannot leave an orphan.
    /// Tests disable it to keep a failed cleanup assertion inside the test process.
    pub hard_exit_on_disconnect: bool,
}

pub fn bind_loopback() -> std::io::Result<TcpListener> {
    TcpListener::bind(("127.0.0.1", 0))
}

pub fn write_handshake_file(path: &Path, port: u16, pid: u32) -> std::io::Result<()> {
    let body = format!("{{\"port\":{port},\"pid\":{pid}}}");
    let temp = path.with_extension(format!("tmp.{pid}"));
    {
        let mut f = std::fs::File::create(&temp)?;
        f.write_all(body.as_bytes())?;
        f.flush()?;
    }
    std::fs::rename(&temp, path)?;
    Ok(())
}

pub fn write_devices_file(path: &Path, json: &str) -> std::io::Result<()> {
    let temp = path.with_extension(format!("tmp.{}", std::process::id()));
    {
        let mut f = std::fs::File::create(&temp)?;
        f.write_all(json.as_bytes())?;
        f.flush()?;
    }
    std::fs::rename(&temp, path)?;
    Ok(())
}

pub fn accept_single(listener: &TcpListener) -> std::io::Result<TcpStream> {
    let (stream, _addr) = listener.accept()?;
    stream.set_nodelay(true).ok();
    Ok(stream)
}

pub fn reject_extra_client(stream: &mut TcpStream) -> std::io::Result<()> {
    let body = proto::encode_control(&proto::error_json("busy", "single client only"));
    stream.write_all(&body).ok();
    stream.shutdown(std::net::Shutdown::Both)
}

pub fn read_token_line<R: BufRead>(r: &mut R) -> std::io::Result<String> {
    let mut line = String::new();
    r.read_line(&mut line)?;
    Ok(line.trim_end_matches(['\r', '\n']).to_string())
}

pub fn check_frame_len(len: usize) -> Result<(), proto::DecodeError> {
    if len > MAX_FRAME_LEN {
        return Err(proto::DecodeError::BadLen(len));
    }
    Ok(())
}

pub fn read_frame_checked<R: BufRead>(r: &mut R) -> Result<Frame, proto::DecodeError> {
    let mut header = [0u8; 5];
    r.read_exact(&mut header)?;
    let ftype = header[0];
    let len = u32::from_le_bytes([header[1], header[2], header[3], header[4]]) as usize;
    check_frame_len(len)?;
    match ftype {
        proto::TYPE_CONTROL => {
            let mut body = vec![0u8; len];
            r.read_exact(&mut body)?;
            let s = String::from_utf8(body).map_err(proto::DecodeError::Utf8)?;
            Ok(Frame::Control(s))
        }
        proto::TYPE_AUDIO => {
            if len != proto::FRAME_BYTES {
                return Err(proto::DecodeError::BadLen(len));
            }
            let mut body = vec![0u8; proto::FRAME_BYTES];
            r.read_exact(&mut body)?;
            let ts = u64::from_le_bytes(body[0..8].try_into().unwrap());
            let mut samples = Vec::with_capacity(proto::FRAME_SAMPLES);
            for chunk in body[8..].as_chunks::<4>().0 {
                samples.push(f32::from_le_bytes(*chunk));
            }
            Ok(Frame::Audio(AudioFrame {
                encoder_epoch: 0,
                capture_generation: 0,
                capture_open_attempt: 0,
                capture_ts_ns: ts,
                capture_callback_ts_ns: ts,
                capture_timestamp_valid: false,
                samples,
            }))
        }
        proto::TYPE_AUDIO_OUT => {
            if len != proto::AUDIO_OUT_BYTES {
                return Err(proto::DecodeError::BadLen(len));
            }
            let mut body = vec![0u8; proto::AUDIO_OUT_BYTES];
            r.read_exact(&mut body)?;
            let mut samples = Vec::with_capacity(proto::AUDIO_OUT_SAMPLES);
            for chunk in body.as_chunks::<4>().0 {
                samples.push(f32::from_le_bytes(*chunk));
            }
            Ok(Frame::AudioOut(AudioOutFrame { samples }))
        }
        other => Err(proto::DecodeError::BadType(other)),
    }
}

fn enqueue_audio_out(playback: &Arc<Mutex<PlaybackRing>>, samples: &[f32]) -> bool {
    playback.lock().unwrap().push(samples)
}

#[derive(Debug, PartialEq)]
pub enum HelloResult {
    Accept,
    RejectToken,
    RejectProto,
}

pub fn validate_hello(op: &InboundOp, expected_token: &str) -> HelloResult {
    match op {
        InboundOp::Hello { proto, token, .. } => {
            if *proto != PROTO_VERSION {
                HelloResult::RejectProto
            } else if !ct_eq(token.as_bytes(), expected_token.as_bytes()) {
                HelloResult::RejectToken
            } else {
                HelloResult::Accept
            }
        }
        _ => HelloResult::RejectToken,
    }
}

fn ct_eq(a: &[u8], b: &[u8]) -> bool {
    if a.len() != b.len() {
        return false;
    }
    let mut diff = 0u8;
    for (x, y) in a.iter().zip(b.iter()) {
        diff |= x ^ y;
    }
    diff == 0
}

fn synthetic_devices() -> Vec<DeviceInfo> {
    vec![DeviceInfo {
        id: "synthetic-tone".to_string(),
        name: "Synthetic Tone (220 Hz)".to_string(),
        default: true,
    }]
}

// Session readiness and control must never depend on a host device API returning. Real device
// discovery is performed by the short-lived `--enumerate` helper, which has a process-level hard
// deadline. Keeping it out of the long-lived media session means a missing mic, denied permission,
// or a Wine/CoreAudio enumeration hang cannot block signaling or receive-only playback.
fn session_devices(synthetic: bool) -> Vec<DeviceInfo> {
    if synthetic {
        synthetic_devices()
    } else {
        Vec::new()
    }
}

fn join_thread_bounded(
    handle: std::thread::JoinHandle<()>,
    worker: &str,
    timeout: Duration,
) -> Result<(), String> {
    let deadline = Instant::now() + timeout;
    while !handle.is_finished() && Instant::now() < deadline {
        std::thread::sleep(Duration::from_millis(10));
    }
    if !handle.is_finished() {
        // Dropping a JoinHandle detaches the wedged worker. The caller must terminate the
        // isolated helper session; production run_session has a process-level cleanup deadline.
        return Err(format!(
            "{worker} did not stop within {}ms",
            timeout.as_millis()
        ));
    }
    handle
        .join()
        .map_err(|_| format!("{worker} panicked while stopping"))
}

fn spawn_synthetic_producer(
    ring: CaptureFrameProducer,
    encoder_epoch: Arc<AtomicU64>,
    stop: Arc<AtomicBool>,
    diagnostics: Arc<CaptureDiagnostics>,
    stream_generation: u64,
    media_events: SyncSender<MediaStateEvent>,
) -> std::thread::JoinHandle<()> {
    std::thread::spawn(move || {
        let mut src = ToneSource::new();
        let open_attempt = diagnostics.begin_open_attempt();
        let descriptor = StreamDescriptor {
            requested_device: "synthetic-tone".to_string(),
            resolved_device: "synthetic-tone".to_string(),
            requested_default: true,
            requested_matched: true,
            fell_back_to_default: false,
            sample_rate: proto::SAMPLE_RATE,
            channels: proto::CHANNELS,
            sample_format: "F32".to_string(),
            buffer_mode: "synthetic-fixed".to_string(),
            buffer_min_frames: proto::FRAME_SAMPLES as u32,
            buffer_max_frames: proto::FRAME_SAMPLES as u32,
        };
        let started_ns = monotonic_ns();
        diagnostics.mark_stream_started(started_ns, descriptor.clone());
        send_media_state(
            &media_events,
            MediaStateEvent {
                direction: "capture".to_string(),
                state: "stream-started".to_string(),
                command_seq: diagnostics.current_command_seq(),
                stream_generation,
                open_attempt,
                running: true,
                requested_device: descriptor.requested_device,
                resolved_device: descriptor.resolved_device,
                requested_default: descriptor.requested_default,
                requested_matched: descriptor.requested_matched,
                sample_rate: descriptor.sample_rate,
                channels: descriptor.channels,
                sample_format: descriptor.sample_format,
                buffer_mode: descriptor.buffer_mode,
                ..Default::default()
            },
        );
        while !stop.load(Ordering::Relaxed) {
            // Stamp the privacy epoch at capture-frame begin, before any PCM is generated.
            let frame_encoder_epoch = encoder_epoch.load(Ordering::Acquire);
            let callback_ns = monotonic_ns();
            let first =
                diagnostics.observe_callback(callback_ns, proto::FRAME_SAMPLES, proto::SAMPLE_RATE);
            let frame = src.fill_frame(callback_ns, callback_ns, true);
            if diagnostics.signal_windows_enabled() {
                diagnostics.raw_input.record(&frame.samples);
            }
            diagnostics.observe_resampled_samples(frame.samples.len());
            diagnostics.observe_frames_produced(1);
            let _ = ring.push(
                CaptureFrameMetadata {
                    encoder_epoch: frame_encoder_epoch,
                    capture_generation: stream_generation,
                    capture_open_attempt: open_attempt,
                    capture_ts_ns: frame.capture_ts_ns,
                    capture_callback_ts_ns: frame.capture_callback_ts_ns,
                    capture_timestamp_valid: frame.capture_timestamp_valid,
                },
                &frame.samples,
            );
            diagnostics.observe_ring_len(ring.len());
            if first {
                send_media_state(
                    &media_events,
                    MediaStateEvent {
                        direction: "capture".to_string(),
                        state: "first-callback".to_string(),
                        command_seq: diagnostics.current_command_seq(),
                        stream_generation,
                        open_attempt,
                        running: true,
                        callback_frames: proto::FRAME_SAMPLES as u64,
                        elapsed_ms: callback_ns.saturating_sub(started_ns) / 1_000_000,
                        ..Default::default()
                    },
                );
            }
            std::thread::sleep(Duration::from_millis(20));
        }
    })
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum ProducerAction {
    None,
    Start,
    Stop,
    Restart,
}

#[derive(Debug)]
struct ProducerLifecycle {
    running: bool,
    synthetic: bool,
    selected: Option<String>,
}

impl ProducerLifecycle {
    fn new(synthetic: bool) -> Self {
        Self {
            running: false,
            synthetic,
            selected: None,
        }
    }

    fn start(&mut self) -> ProducerAction {
        if self.running {
            ProducerAction::None
        } else {
            self.running = true;
            ProducerAction::Start
        }
    }

    fn stop(&mut self) -> ProducerAction {
        if self.running {
            self.running = false;
            ProducerAction::Stop
        } else {
            ProducerAction::None
        }
    }

    fn select(&mut self, selected: Option<String>) -> ProducerAction {
        if self.selected == selected {
            return ProducerAction::None;
        }
        self.selected = selected;
        if self.running {
            ProducerAction::Restart
        } else {
            ProducerAction::None
        }
    }

    fn set_synthetic(&mut self, enabled: bool) -> ProducerAction {
        if self.synthetic == enabled {
            return ProducerAction::None;
        }
        self.synthetic = enabled;
        if self.running {
            ProducerAction::Restart
        } else {
            ProducerAction::None
        }
    }

    fn configure(&mut self, selected: Option<String>, synthetic: bool) -> ProducerAction {
        let changed = self.selected != selected || self.synthetic != synthetic;
        self.selected = selected;
        self.synthetic = synthetic;
        if changed && self.running {
            ProducerAction::Restart
        } else {
            ProducerAction::None
        }
    }
}

struct CaptureProducer {
    lifecycle: ProducerLifecycle,
    ring_producer: CaptureFrameProducer,
    ring_consumer: CaptureFrameConsumer,
    encoder_epoch: Arc<AtomicU64>,
    conn: Arc<Mutex<TcpStream>>,
    aec_timing: Arc<AecTiming>,
    diagnostics: Arc<CaptureDiagnostics>,
    media_events: SyncSender<MediaStateEvent>,
    stream_generation: u64,
    stop: Option<Arc<AtomicBool>>,
    handle: Option<std::thread::JoinHandle<()>>,
}

impl CaptureProducer {
    // These are distinct preallocated callback resources and shared real-time state; grouping them
    // only to shorten this private constructor would obscure their ownership and lifecycle.
    #[allow(clippy::too_many_arguments)]
    fn new(
        synthetic: bool,
        ring_producer: CaptureFrameProducer,
        ring_consumer: CaptureFrameConsumer,
        encoder_epoch: Arc<AtomicU64>,
        conn: Arc<Mutex<TcpStream>>,
        aec_timing: Arc<AecTiming>,
        diagnostics: Arc<CaptureDiagnostics>,
        media_events: SyncSender<MediaStateEvent>,
    ) -> Self {
        Self {
            lifecycle: ProducerLifecycle::new(synthetic),
            ring_producer,
            ring_consumer,
            encoder_epoch,
            conn,
            aec_timing,
            diagnostics,
            media_events,
            stream_generation: 0,
            stop: None,
            handle: None,
        }
    }

    fn apply(&mut self, action: ProducerAction) -> Result<(), String> {
        match action {
            ProducerAction::None => self.reap_finished(),
            ProducerAction::Start => self.spawn(),
            ProducerAction::Stop => self.stop_join_clear(),
            ProducerAction::Restart => {
                self.stop_join_clear()?;
                self.spawn()
            }
        }
    }

    fn start(&mut self) -> Result<(), String> {
        self.ensure_running("start")
    }

    fn warm(&mut self) -> Result<(), String> {
        self.ensure_running("warm")
    }

    fn ensure_running(&mut self, action_name: &str) -> Result<(), String> {
        let command_seq = self.diagnostics.next_command();
        let action = self.lifecycle.start();
        let acknowledged_generation = if action == ProducerAction::Start {
            self.stream_generation.saturating_add(1)
        } else {
            self.stream_generation
        };
        send_media_state(
            &self.media_events,
            MediaStateEvent {
                direction: "capture".to_string(),
                state: "command-accepted".to_string(),
                action: action_name.to_string(),
                command_seq,
                stream_generation: acknowledged_generation,
                open_attempt: self.diagnostics.current_open_attempt(),
                changed: action != ProducerAction::None,
                running: self.lifecycle.running,
                ..Default::default()
            },
        );
        self.apply(action)?;
        if self.lifecycle.running && self.handle.is_none() {
            self.spawn()?;
        }
        Ok(())
    }

    fn stop(&mut self) -> Result<(), String> {
        let command_seq = self.diagnostics.next_command();
        let action = self.lifecycle.stop();
        send_media_state(
            &self.media_events,
            MediaStateEvent {
                direction: "capture".to_string(),
                state: "command-accepted".to_string(),
                action: "stop".to_string(),
                command_seq,
                stream_generation: self.stream_generation,
                open_attempt: self.diagnostics.current_open_attempt(),
                changed: action != ProducerAction::None,
                running: self.lifecycle.running,
                ..Default::default()
            },
        );
        self.apply(action)?;
        // A producer may have exited just before Stop; always clear any stale queued PCM.
        if !self.lifecycle.running {
            self.stop_join_clear()?;
        }
        Ok(())
    }

    fn select_device(&mut self, id: String) -> Result<(), String> {
        let selected = if id.is_empty() { None } else { Some(id) };
        let changed = self.lifecycle.selected != selected;
        let command_seq = self.diagnostics.next_command();
        let action = self.lifecycle.select(selected);
        send_media_state(
            &self.media_events,
            MediaStateEvent {
                direction: "capture".to_string(),
                state: "command-accepted".to_string(),
                action: "select-device".to_string(),
                command_seq,
                stream_generation: self.stream_generation,
                open_attempt: self.diagnostics.current_open_attempt(),
                changed,
                running: self.lifecycle.running,
                ..Default::default()
            },
        );
        self.apply(action)
    }

    fn set_synthetic(&mut self, enabled: bool) -> Result<(), String> {
        let changed = self.lifecycle.synthetic != enabled;
        let command_seq = self.diagnostics.next_command();
        let action = self.lifecycle.set_synthetic(enabled);
        send_media_state(
            &self.media_events,
            MediaStateEvent {
                direction: "capture".to_string(),
                state: "command-accepted".to_string(),
                action: "set-synthetic".to_string(),
                command_seq,
                stream_generation: self.stream_generation,
                open_attempt: self.diagnostics.current_open_attempt(),
                changed,
                running: self.lifecycle.running,
                ..Default::default()
            },
        );
        self.apply(action)
    }

    fn configure_source(&mut self, id: String, synthetic: bool) -> Result<(), String> {
        let selected = if id.is_empty() { None } else { Some(id) };
        let changed = self.lifecycle.selected != selected || self.lifecycle.synthetic != synthetic;
        let action = self.lifecycle.configure(selected, synthetic);
        let command_seq = self.diagnostics.next_command();
        send_media_state(
            &self.media_events,
            MediaStateEvent {
                direction: "capture".to_string(),
                state: "command-accepted".to_string(),
                action: "configure-audio-route".to_string(),
                command_seq,
                stream_generation: self.stream_generation,
                open_attempt: self.diagnostics.current_open_attempt(),
                changed,
                running: self.lifecycle.running,
                ..Default::default()
            },
        );
        self.apply(action)
    }

    fn reap_finished(&mut self) -> Result<(), String> {
        if self
            .handle
            .as_ref()
            .is_some_and(|handle| handle.is_finished())
        {
            if let Some(handle) = self.handle.take() {
                let result = handle
                    .join()
                    .map_err(|_| "capture worker panicked unexpectedly".to_string());
                self.stop = None;
                return result;
            }
            self.stop = None;
        }
        Ok(())
    }

    fn spawn(&mut self) -> Result<(), String> {
        self.reap_finished()?;
        if self.handle.is_some() || !self.lifecycle.running {
            return Ok(());
        }
        self.ring_consumer.reset();
        self.stream_generation = self.diagnostics.begin_stream(
            monotonic_ns(),
            self.lifecycle.synthetic,
            self.lifecycle.selected.as_deref(),
        );
        self.aec_timing.reset_capture_path();
        send_media_state(
            &self.media_events,
            MediaStateEvent {
                direction: "capture".to_string(),
                state: "starting".to_string(),
                command_seq: self.diagnostics.current_command_seq(),
                stream_generation: self.stream_generation,
                open_attempt: self.diagnostics.current_open_attempt().saturating_add(1),
                running: true,
                requested_device: self.lifecycle.selected.clone().unwrap_or_default(),
                requested_default: self.lifecycle.selected.as_deref().is_none_or(str::is_empty),
                ..Default::default()
            },
        );
        let stop = Arc::new(AtomicBool::new(false));
        self.handle = Some(if self.lifecycle.synthetic {
            spawn_synthetic_producer(
                self.ring_producer.clone(),
                self.encoder_epoch.clone(),
                stop.clone(),
                self.diagnostics.clone(),
                self.stream_generation,
                self.media_events.clone(),
            )
        } else {
            spawn_real_producer(
                self.lifecycle.selected.clone(),
                self.ring_producer.clone(),
                self.ring_consumer.clone(),
                self.encoder_epoch.clone(),
                stop.clone(),
                self.conn.clone(),
                self.aec_timing.clone(),
                self.diagnostics.clone(),
                self.stream_generation,
                self.media_events.clone(),
            )
        });
        self.stop = Some(stop);
        Ok(())
    }

    fn stop_join_clear(&mut self) -> Result<(), String> {
        let had_worker = self.stop.is_some() || self.handle.is_some();
        let stop_started = Instant::now();
        if had_worker {
            self.diagnostics.mark_stopping();
        }
        if let Some(stop) = self.stop.take() {
            stop.store(true, Ordering::Release);
        }
        let join_result = self.handle.take().map_or(Ok(()), |handle| {
            join_thread_bounded(handle, "capture worker", CAPTURE_STOP_TIMEOUT)
        });
        self.ring_consumer.reset();
        let result = join_result;
        if had_worker {
            let stopped = result.is_ok();
            let final_window = if stopped {
                Some(self.diagnostics.mark_stopped())
            } else {
                self.diagnostics.mark_stop_failed();
                None
            };
            send_media_state(
                &self.media_events,
                MediaStateEvent {
                    direction: "capture".to_string(),
                    state: if stopped { "stopped" } else { "stop-failed" }.to_string(),
                    command_seq: self.diagnostics.current_command_seq(),
                    stream_generation: self.stream_generation,
                    open_attempt: self.diagnostics.current_open_attempt(),
                    running: false,
                    elapsed_ms: stop_started.elapsed().as_millis() as u64,
                    final_window,
                    ..Default::default()
                },
            );
        }
        result
    }
}

impl Drop for CaptureProducer {
    fn drop(&mut self) {
        if let Err(error) = self.stop_join_clear() {
            eprintln!("pc-capture: critical media failure during capture teardown: {error}");
        }
    }
}

fn spawn_telemetry_writer(
    mailbox: Arc<TelemetryMailbox>,
    media_events: Receiver<MediaStateEvent>,
    stop: Arc<AtomicBool>,
    conn: Arc<Mutex<TcpStream>>,
    sources: TelemetrySources,
    supervisor: SessionSupervisor,
) -> std::thread::JoinHandle<()> {
    spawn_critical_worker("telemetry", supervisor, move || {
        const STATS_INTERVAL: Duration = Duration::from_secs(2);
        let mut last_stats = Instant::now() - STATS_INTERVAL;
        while !stop.load(Ordering::Acquire) {
            #[cfg(windows)]
            if let Some((state, message)) = sources.obs_recording.take_status() {
                let json = serde_json::json!({"op":"obs-recording-status","state":state,"message":message}).to_string();
                if write_frame(&conn, &encode_control(&json)).is_err() {
                    return;
                }
            }
            while let Ok(event) = media_events.try_recv() {
                let bytes = encode_control(&media_state_json(&event));
                if write_frame(&conn, &bytes).is_err() {
                    return;
                }
            }
            if let Some((peak, speaking)) = mailbox.take_local() {
                let bytes = encode_control(&level_json(peak, speaking));
                if write_frame(&conn, &bytes).is_err() {
                    break;
                }
            }
            if let Some(levels) = mailbox.take_peers() {
                sources
                    .counters
                    .peer_level_batches
                    .fetch_add(1, Ordering::Relaxed);
                let bytes = encode_control(&peer_levels_json(&levels));
                if write_frame(&conn, &bytes).is_err() {
                    break;
                }
            }
            if sources.media_diagnostics.is_enabled() && last_stats.elapsed() >= STATS_INTERVAL {
                let now_ns = monotonic_ns();
                let capture = sources.capture_ring.snapshot();
                let capture_len = capture.len as u64;
                let capture_capacity = capture.capacity as u64;
                let capture_dropped = capture.dropped;
                let capture_oldest_age_ms = capture
                    .oldest_capture_ts_ns
                    .map_or(0, |timestamp| now_ns.saturating_sub(timestamp) / 1_000_000);
                let (playback_len, playback_dropped) = {
                    let playback = sources.playback_ring.lock().unwrap();
                    (playback.len() as u64, playback.dropped())
                };
                let mut snapshot =
                    sources
                        .counters
                        .snapshot(capture_dropped, playback_len, playback_dropped);
                let rtc_control = sources.rtc_scheduler.snapshot();
                snapshot.rtc_control_queue_depth = rtc_control.depth;
                snapshot.rtc_control_queue_depth_max = rtc_control.max_depth;
                snapshot.rtc_control_oldest_age_ms = rtc_control.oldest_age_ms;
                snapshot.rtc_control_stale_discarded = rtc_control.stale_discarded;
                snapshot.rtc_control_coalesced = rtc_control.coalesced;
                snapshot.rtc_control_candidate_duplicates = rtc_control.candidate_duplicates;
                snapshot.rtc_control_overflows = rtc_control.overflows;
                snapshot.rtc_control_desired_generation_max =
                    u64::from(rtc_control.desired_generation_max);
                snapshot.rtc_control_applied_generation_max =
                    u64::from(rtc_control.applied_generation_max);
                snapshot.rtc_control_generation_lag_max = u64::from(rtc_control.generation_lag_max);
                snapshot.rtc_control_peers = rtc_control.peers;
                let dsp = sources.dsp.lock().unwrap().status();
                let input = *sources.input.lock().unwrap();
                snapshot.dsp_config_generation = dsp.config_generation;
                snapshot.dsp_requested_aec = dsp.requested.aec;
                snapshot.dsp_requested_agc = dsp.requested.agc;
                snapshot.dsp_requested_ns = dsp.requested.ns;
                snapshot.dsp_requested_ns_very_high =
                    dsp.requested.ns && dsp.requested.ns_very_high;
                snapshot.dsp_requested_hpf = dsp.requested.hpf;
                snapshot.dsp_apm_loaded = dsp.apm_loaded;
                snapshot.dsp_config_fully_applied = dsp.config_fully_applied;
                snapshot.dsp_applied_aec = dsp.applied_aec;
                snapshot.dsp_applied_agc = dsp.applied_agc;
                snapshot.dsp_applied_ns = dsp.applied_ns;
                snapshot.dsp_applied_ns_very_high = dsp.applied_ns_very_high;
                snapshot.dsp_applied_hpf = dsp.applied_hpf;
                snapshot.input_gain = input.gain;
                snapshot.input_vad_threshold = input.vad_threshold;
                snapshot.input_noise_gate_threshold = input.noise_gate_threshold;
                let receive = sources
                    .rtc
                    .as_deref()
                    .map(RtcEngine::media_receive_snapshot)
                    .unwrap_or_default();
                snapshot.media_receive = MediaReceiveStats {
                    active_peers: receive.active_peers,
                    ingress_queue_overflow: receive.ingress_queue_overflow,
                    ingress_queue_depth_current: receive.ingress_queue_depth_current,
                    ingress_queue_depth_max: receive.ingress_queue_depth_max,
                    ingress_peer_queue_depth_max: receive.ingress_peer_queue_depth_max,
                    sequence_gaps: receive.sequence_gaps,
                    local_media_gap_frames: receive.local_media_gap_frames,
                    reordered_recovered: receive.reordered_recovered,
                    late_drops: receive.late_drops,
                    duplicate_drops: receive.duplicate_drops,
                    encoded_overflow_drops: receive.encoded_overflow_drops,
                    latency_catchup_drops: receive.latency_catchup_drops,
                    deadline_losses: receive.deadline_losses,
                    dred_frames: receive.dred_frames,
                    fec_frames: receive.fec_frames,
                    plc_frames: receive.plc_frames,
                    decoder_resets: receive.decoder_resets,
                    talkspurt_resets: receive.talkspurt_resets,
                    underruns: receive.underruns,
                    rebuffers: receive.rebuffers,
                    target_frames_max: receive.target_frames_max,
                    target_frames_current_max: receive.target_frames_current_max,
                    depth_frames_max: receive.depth_frames_max,
                    depth_frames_current: receive.depth_frames_current,
                    rtp_jitter_ms_max: receive.rtp_jitter_ms_max,
                };
                snapshot.network_paths = sources
                    .rtc
                    .iter()
                    .flat_map(|rtc| rtc.network_path_snapshots())
                    .map(|path| NetworkPathStats {
                        peer_id: path.peer_id,
                        generation: path.generation,
                        candidate_pair_id: path.candidate_pair_id,
                        candidate_state: path.candidate_state,
                        local_candidate_type: path.local_candidate_type,
                        remote_candidate_type: path.remote_candidate_type,
                        relay: path.relay,
                        ice_connection_state: path.ice_connection_state,
                        local_candidate_protocol: path.local_candidate_protocol,
                        remote_candidate_protocol: path.remote_candidate_protocol,
                        selected_pair_changes: path.selected_pair_changes,
                        current_rtt_ms: path.current_rtt_ms,
                        bandwidth_estimate_valid: path.bandwidth_estimate_valid,
                        available_outgoing_bitrate: path.available_outgoing_bitrate,
                        available_incoming_bitrate: path.available_incoming_bitrate,
                        remote_packets_received: path.remote_packets_received,
                        remote_packets_lost: path.remote_packets_lost,
                        remote_fraction_lost: path.remote_fraction_lost,
                        remote_report_rtt_ms: path.remote_report_rtt_ms,
                        remote_rtt_measurements: path.remote_rtt_measurements,
                    })
                    .collect();
                if let Some(rtc) = &sources.rtc {
                    let encoder_policy = rtc.encoder_policy_snapshot();
                    snapshot.encoder_packet_loss_percent =
                        u64::from(encoder_policy.packet_loss_percent);
                    snapshot.encoder_bitrate = encoder_policy.bitrate.max(0) as u64;
                }
                let aec = sources.aec_timing.snapshot(now_ns);
                snapshot.aec_delay_ms = sources.aec_timing.applied_delay_ms().unwrap_or(0);
                snapshot.aec_recommended_delay_ms = aec.recommended_delay_ms.max(0) as u64;
                snapshot.aec_measured_delay_ms = aec.measured_delay_ms;
                snapshot.aec_input_latency_ms = aec.input_latency_ms;
                snapshot.aec_output_latency_ms = aec.output_latency_ms;
                snapshot.aec_render_queue_ms = aec.render_queue_ms;
                snapshot.aec_capture_processing_ms = aec.capture_processing_ms;
                snapshot.aec_capture_path_ms = aec.capture_path_ms;
                snapshot.aec_timing_complete = aec.timing_complete;
                snapshot.aec_input_timing_present = aec.input_timing_present;
                snapshot.aec_output_timing_present = aec.output_timing_present;
                snapshot.aec_render_timing_present = aec.render_timing_present;
                snapshot.aec_capture_path_present = aec.capture_path_present;
                snapshot.aec_fallback_reason = aec.fallback_reason.to_string();
                snapshot.aec_frame_timestamp_valid = aec.frame_timestamp_valid;
                snapshot.aec_render_observations = aec.render_observations;
                snapshot.aec_invalid_timestamp_samples = aec.invalid_timestamp_samples;
                snapshot.aec_invalid_frame_timestamp_samples = aec.invalid_frame_timestamp_samples;
                snapshot.aec_last_frame_processed_present = aec.last_frame_processed_present;
                snapshot.aec_last_frame_processed_age_ms = aec.last_frame_processed_age_ms;
                snapshot.aec_delay_frames = sources.aec_timing.applied_delay_frames();
                let media = sources.media_diagnostics.snapshot(
                    now_ns,
                    capture_len,
                    capture_capacity,
                    capture_dropped,
                    capture_oldest_age_ms,
                    playback_len,
                    playback_dropped,
                );
                let bytes = encode_control(&stats_json_with_diagnostics(&snapshot, &media));
                if write_frame(&conn, &bytes).is_err() {
                    break;
                }
                last_stats = Instant::now();
            }
            std::thread::sleep(TELEMETRY_INTERVAL / 5);
        }
    })
}

#[allow(clippy::too_many_arguments)]
fn spawn_real_producer(
    device_id: Option<String>,
    ring_producer: CaptureFrameProducer,
    ring_consumer: CaptureFrameConsumer,
    encoder_epoch: Arc<AtomicU64>,
    stop: Arc<AtomicBool>,
    conn: Arc<Mutex<TcpStream>>,
    aec_timing: Arc<AecTiming>,
    diagnostics: Arc<CaptureDiagnostics>,
    stream_generation: u64,
    media_events: SyncSender<MediaStateEvent>,
) -> std::thread::JoinHandle<()> {
    std::thread::spawn(move || {
        const ESCALATE_AFTER: Duration = Duration::from_secs(10);
        let healthy = Arc::new(AtomicBool::new(false));
        let mut ever_healthy = false;
        let mut outage_start: Option<Instant> = None;
        let mut escalated = false;
        let mut retry_attempt = 0u32;
        while !stop.load(Ordering::Relaxed) {
            healthy.store(false, Ordering::Relaxed);
            match spawn_cubeb_capture(
                device_id.clone(),
                ring_producer.clone(),
                encoder_epoch.clone(),
                stop.clone(),
                healthy.clone(),
                aec_timing.clone(),
                diagnostics.clone(),
                stream_generation,
                media_events.clone(),
            ) {
                Ok(()) => break,
                Err(e) => {
                    if healthy.load(Ordering::Relaxed) {
                        ever_healthy = true;
                        outage_start = None;
                        escalated = false;
                        retry_attempt = 0;
                    }
                    retry_attempt = retry_attempt.saturating_add(1);
                    let retry_delay = capture_retry_delay(retry_attempt);
                    diagnostics.mark_retrying(retry_attempt as u64);
                    ring_consumer.discard_all();
                    send_media_state(
                        &media_events,
                        MediaStateEvent {
                            direction: "capture".to_string(),
                            state: "retrying".to_string(),
                            command_seq: diagnostics.current_command_seq(),
                            stream_generation,
                            open_attempt: diagnostics.current_open_attempt(),
                            running: true,
                            retry_attempt: retry_attempt as u64,
                            retry_delay_ms: retry_delay.as_millis() as u64,
                            ..Default::default()
                        },
                    );
                    // A permanently absent/denied microphone is a supported listen-only state.
                    // Log the first failure and then only exponentially-sparse attempts so stderr
                    // diagnostics remain bounded while the speaker/signaling engine stays alive.
                    if retry_attempt == 1 || retry_attempt.is_power_of_two() {
                        eprintln!(
                            "capture unavailable: {e}; retry attempt={retry_attempt} delay_ms={}",
                            retry_delay.as_millis()
                        );
                    }
                    let grace = if ever_healthy {
                        ESCALATE_AFTER
                    } else {
                        Duration::ZERO
                    };
                    let started = *outage_start.get_or_insert_with(Instant::now);
                    if !escalated && started.elapsed() >= grace {
                        let _ = write_frame(&conn, &encode_control(&error_json("mic-error", &e)));
                        escalated = true;
                    }
                    if stop.load(Ordering::Relaxed) {
                        break;
                    }
                    sleep_until_stopped(&stop, retry_delay);
                }
            }
        }
    })
}

fn capture_retry_delay(attempt: u32) -> Duration {
    let shift = attempt.saturating_sub(1).min(6);
    Duration::from_millis((500u64 << shift).min(30_000))
}

fn sleep_until_stopped(stop: &AtomicBool, duration: Duration) {
    const POLL: Duration = Duration::from_millis(50);
    let deadline = Instant::now() + duration;
    while !stop.load(Ordering::Relaxed) {
        let remaining = deadline.saturating_duration_since(Instant::now());
        if remaining.is_zero() {
            break;
        }
        std::thread::sleep(remaining.min(POLL));
    }
}

fn write_frame(conn: &Arc<Mutex<TcpStream>>, bytes: &[u8]) -> std::io::Result<()> {
    let mut s = conn.lock().unwrap();
    s.write_all(bytes)?;
    s.flush()
}

struct PlaybackWorker {
    stop: Arc<AtomicBool>,
    handle: std::thread::JoinHandle<()>,
}

enum PlaybackLifecycleState {
    Idle,
    Running(PlaybackWorker),
    Stopping { generation: u64 },
    Replacing { generation: u64 },
    FailedClosed,
}

struct PlaybackLifecycle {
    generation: u64,
    state: PlaybackLifecycleState,
}

impl Default for PlaybackLifecycle {
    fn default() -> Self {
        Self {
            generation: 0,
            state: PlaybackLifecycleState::Idle,
        }
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
struct PlaybackReplacement {
    generation: u64,
}

impl PlaybackLifecycle {
    fn worker_running(&self) -> bool {
        matches!(
            &self.state,
            PlaybackLifecycleState::Running(worker) if !worker.handle.is_finished()
        )
    }

    fn worker_present(&self) -> bool {
        matches!(&self.state, PlaybackLifecycleState::Running(_))
    }

    fn worker_missing_or_finished(&self) -> bool {
        match &self.state {
            PlaybackLifecycleState::Running(worker) => worker.handle.is_finished(),
            PlaybackLifecycleState::Idle
            | PlaybackLifecycleState::Stopping { .. }
            | PlaybackLifecycleState::Replacing { .. }
            | PlaybackLifecycleState::FailedClosed => true,
        }
    }

    fn begin_replacement(
        &mut self,
    ) -> Result<(PlaybackReplacement, Option<PlaybackWorker>), String> {
        if matches!(
            &self.state,
            PlaybackLifecycleState::Stopping { .. } | PlaybackLifecycleState::FailedClosed
        ) {
            return Err("playback lifecycle is not replaceable".to_string());
        }
        self.generation = self.generation.saturating_add(1);
        let replacement = PlaybackReplacement {
            generation: self.generation,
        };
        let prior = std::mem::replace(&mut self.state, PlaybackLifecycleState::Idle);
        let worker = match prior {
            PlaybackLifecycleState::Running(worker) => {
                worker.stop.store(true, Ordering::Release);
                self.state = PlaybackLifecycleState::Stopping {
                    generation: replacement.generation,
                };
                Some(worker)
            }
            PlaybackLifecycleState::Idle | PlaybackLifecycleState::Replacing { .. } => {
                self.state = PlaybackLifecycleState::Replacing {
                    generation: replacement.generation,
                };
                None
            }
            PlaybackLifecycleState::Stopping { .. } | PlaybackLifecycleState::FailedClosed => {
                unreachable!()
            }
        };
        Ok((replacement, worker))
    }

    fn finish_stop(&mut self, replacement: PlaybackReplacement) -> bool {
        match &self.state {
            PlaybackLifecycleState::Stopping { generation }
                if *generation == replacement.generation =>
            {
                self.state = PlaybackLifecycleState::Replacing {
                    generation: replacement.generation,
                };
                true
            }
            PlaybackLifecycleState::Replacing { generation }
                if *generation == replacement.generation =>
            {
                true
            }
            _ => false,
        }
    }

    fn complete_replacement(&mut self, replacement: PlaybackReplacement) -> bool {
        match &self.state {
            PlaybackLifecycleState::Replacing { generation }
                if *generation == replacement.generation =>
            {
                self.state = PlaybackLifecycleState::Idle;
                true
            }
            _ => false,
        }
    }

    fn fail_replacement(&mut self, replacement: PlaybackReplacement) {
        if matches!(
            &self.state,
            PlaybackLifecycleState::Stopping { generation }
            | PlaybackLifecycleState::Replacing { generation }
                if *generation == replacement.generation
        ) {
            self.state = PlaybackLifecycleState::FailedClosed;
        }
    }

    fn can_admit_worker(&self) -> bool {
        matches!(&self.state, PlaybackLifecycleState::Idle)
    }

    fn install_worker(&mut self, stop: Arc<AtomicBool>, handle: std::thread::JoinHandle<()>) {
        assert!(self.can_admit_worker());
        self.generation = self.generation.saturating_add(1);
        self.state = PlaybackLifecycleState::Running(PlaybackWorker { stop, handle });
    }

    fn take_finished_worker(&mut self) -> Option<PlaybackWorker> {
        if !matches!(
            &self.state,
            PlaybackLifecycleState::Running(worker) if worker.handle.is_finished()
        ) {
            return None;
        }
        match std::mem::replace(&mut self.state, PlaybackLifecycleState::Idle) {
            PlaybackLifecycleState::Running(worker) => Some(worker),
            _ => unreachable!(),
        }
    }
}

fn spawn_playback_watchdog(
    lifecycle: Arc<Mutex<PlaybackLifecycle>>,
    playback: Arc<Mutex<PlaybackRing>>,
    spawned_ns: Arc<AtomicU64>,
    supervision: PlaybackSupervision,
) -> std::thread::JoinHandle<()> {
    std::thread::Builder::new()
        .name("pc-capture-playback-watchdog".to_string())
        .spawn(move || {
            let outcome = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
                let mut watchdog = PlaybackWatchdog::default();
                while !supervision.session.stopping.load(Ordering::Acquire) {
                    let worker_running = lifecycle.lock().unwrap().worker_running();
                    let queued_pairs = if worker_running {
                        playback.lock().unwrap().len()
                    } else {
                        0
                    };
                    let (started_ns, callback_ns) = supervision.progress.snapshot();
                    let now_ns = monotonic_ns();
                    if cfg!(target_os = "macos") {
                        watchdog.defer_startup_while_capture_opens(
                            now_ns,
                            supervision.media_diagnostics.capture.opening_since_ns(),
                        );
                    }
                    let failure = watchdog.observe(
                        now_ns,
                        worker_running,
                        spawned_ns.load(Ordering::Acquire),
                        started_ns,
                        callback_ns,
                        queued_pairs,
                    );
                    if let Some(failure) = failure {
                        supervision
                            .session
                            .report("playback watchdog", failure.detail());
                        return;
                    }
                    sleep_until_stopped(&supervision.session.stopping, PLAYBACK_WATCHDOG_INTERVAL);
                }
            }));
            if let Err(payload) = outcome {
                supervision.session.report(
                    "playback watchdog",
                    &format!("panicked: {}", panic_detail(payload.as_ref())),
                );
            }
        })
        .unwrap_or_else(|error| panic!("cannot spawn playback watchdog: {error}"))
}

fn stop_playback_bounded(
    lifecycle: &Mutex<PlaybackLifecycle>,
    progress: &PlaybackProgress,
    timeout: Duration,
) -> Result<PlaybackReplacement, String> {
    let (replacement, worker) = lifecycle.lock().unwrap().begin_replacement()?;
    if let Some(worker) = worker {
        if let Err(error) = join_thread_bounded(worker.handle, "output worker", timeout) {
            lifecycle.lock().unwrap().fail_replacement(replacement);
            return Err(error);
        }
    }
    if !lifecycle.lock().unwrap().finish_stop(replacement) {
        return Err("playback stop completion was stale".to_string());
    }
    progress.reset();
    Ok(replacement)
}

fn reap_finished_playback_worker(
    lifecycle: &mut PlaybackLifecycle,
    progress: &PlaybackProgress,
    aec_timing: &AecTiming,
) -> bool {
    let Some(worker) = lifecycle.take_finished_worker() else {
        return false;
    };
    worker.handle.join().ok();
    progress.reset();
    aec_timing.reset_playback_path();
    true
}

fn playback_route_selection(
    requested: &Option<String>,
    playback_override: &Option<String>,
) -> (Option<String>, Option<String>) {
    (
        playback_override.clone().or_else(|| requested.clone()),
        requested.clone(),
    )
}

fn playback_request_changed(
    current: &Option<String>,
    requested: &str,
    playback_override: &Option<String>,
) -> bool {
    current.is_none()
        || current.as_deref().unwrap_or_default() != requested
        || playback_override.is_some()
}

#[allow(clippy::too_many_arguments)]
fn ensure_playback(
    lifecycle: &Mutex<PlaybackLifecycle>,
    out_selected: &Mutex<Option<String>>,
    out_override: &Mutex<Option<String>>,
    transition: &Mutex<HfpTransitionState>,
    playback: &Arc<Mutex<PlaybackRing>>,
    monitor_playback: &Arc<Mutex<PlaybackRing>>,
    monitor_state: &Arc<MicrophoneMonitorState>,
    last_spawn_ns: &AtomicU64,
    counters: &Arc<NativeCounters>,
    supervision: &PlaybackSupervision,
) {
    if supervision.session.stopping.load(Ordering::Acquire) {
        return;
    }
    if transition.lock().unwrap().pending {
        return;
    }
    let mut guard = lifecycle.lock().unwrap();
    if supervision.session.stopping.load(Ordering::Acquire) {
        return;
    }
    let reaped_finished_worker =
        reap_finished_playback_worker(&mut guard, &supervision.progress, &supervision.aec_timing);
    if !guard.can_admit_worker() {
        return;
    }
    let now = monotonic_ns();
    let last = last_spawn_ns.load(Ordering::Relaxed);
    if last != 0 && now.saturating_sub(last) < duration_ns(PLAYBACK_SPAWN_THROTTLE) {
        return;
    }
    last_spawn_ns.store(now, Ordering::Release);
    let requested = out_selected.lock().unwrap().clone();
    let playback_override = out_override.lock().unwrap().clone();
    let (dev, requested) = playback_route_selection(&requested, &playback_override);
    let requested_device = requested.clone().unwrap_or_default();
    let requested_default = requested_device.is_empty();
    let pb = playback.clone();
    let monitor_pb = monitor_playback.clone();
    let monitor = monitor_state.clone();
    let stop = Arc::new(AtomicBool::new(false));
    let worker_stop = stop.clone();
    let stats = counters.clone();
    let playback_progress = supervision.progress.clone();
    let aec_timing = supervision.aec_timing.clone();
    if !reaped_finished_worker && last == 0 {
        aec_timing.reset_playback_path();
    } else {
        aec_timing.clear_playback_measurements();
    }
    let media_diagnostics = supervision.media_diagnostics.clone();
    let media_events = supervision.media_events.clone();
    let stream_generation = media_diagnostics
        .playback
        .begin_stream(requested.as_deref());
    let playback_diagnostics = media_diagnostics.playback.clone();
    let worker_supervisor = supervision.session.clone();
    supervision.progress.reset();
    counters
        .playback_spawn_attempts
        .fetch_add(1, Ordering::Relaxed);
    let handle = std::thread::spawn(move || {
        let outcome = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
            spawn_cubeb_playback(
                dev,
                requested,
                pb,
                monitor_pb,
                monitor,
                worker_stop,
                stats.clone(),
                playback_progress,
                aec_timing,
                playback_diagnostics.clone(),
                stream_generation,
                media_events.clone(),
            )
        }));
        match outcome {
            Ok(Ok(())) => {}
            Ok(Err(error)) => {
                stats.playback_errors.fetch_add(1, Ordering::Relaxed);
                playback_diagnostics.mark_error();
                let error_code = playback_error_code(&error).to_string();
                let error = compact_playback_error(&error);
                send_media_state(
                    &media_events,
                    MediaStateEvent {
                        direction: "playback".to_string(),
                        state: "error".to_string(),
                        error_code,
                        error: error.clone(),
                        stream_generation,
                        running: false,
                        requested_device: requested_device.clone(),
                        requested_default,
                        ..Default::default()
                    },
                );
                eprintln!("pc-capture: playback error: {error}");
            }
            Err(payload) => {
                playback_diagnostics.mark_error();
                let error = format!(
                    "playback worker panicked: {}",
                    panic_detail(payload.as_ref())
                );
                send_media_state(
                    &media_events,
                    MediaStateEvent {
                        direction: "playback".to_string(),
                        state: "error".to_string(),
                        error_code: "worker-panic".to_string(),
                        error: compact_playback_error(&error),
                        stream_generation,
                        running: false,
                        requested_device: requested_device.clone(),
                        requested_default,
                        ..Default::default()
                    },
                );
                worker_supervisor.report(
                    "playback worker",
                    &format!("panicked: {}", panic_detail(payload.as_ref())),
                );
            }
        }
    });
    guard.install_worker(stop, handle);
}

const RTC_MAX_PENDING_PEERS: usize = 64;
const RTC_MAX_TRACKED_PEERS: usize = 128;
const RTC_MAX_PENDING_CANDIDATES_PER_PEER: usize = 64;
const RTC_MAX_PENDING_CANDIDATE_BYTES_PER_PEER: usize = 64 * 1024;

enum RtcOp {
    AddPeer {
        peer_id: String,
        offerer: bool,
        relay_only: bool,
        generation: u32,
        min_encoder_epoch: u64,
    },
    RemovePeer {
        peer_id: String,
        generation: u32,
    },
    SetRemoteSdp {
        peer_id: String,
        generation: u32,
        sdp_type: String,
        sdp: String,
    },
    AddIce {
        peer_id: String,
        generation: u32,
        candidate: String,
    },
    RestartIce {
        peer_id: String,
        generation: u32,
        relay_only: bool,
        create_offer: bool,
    },
    SetIceServers {
        servers: Vec<crate::proto::IceServer>,
    },
}

struct PendingPeerRtcOps {
    generation: u32,
    queued_at: Instant,
    remove: bool,
    add: Option<(bool, bool, u64)>,
    remote_sdp: Option<(String, String)>,
    candidates: VecDeque<String>,
    candidate_bytes: usize,
    restart: Option<(bool, bool)>,
}

impl PendingPeerRtcOps {
    fn new(generation: u32) -> Self {
        Self {
            generation,
            queued_at: Instant::now(),
            remove: false,
            add: None,
            remote_sdp: None,
            candidates: VecDeque::new(),
            candidate_bytes: 0,
            restart: None,
        }
    }

    fn operation_count(&self) -> usize {
        usize::from(self.remove)
            + usize::from(self.add.is_some())
            + usize::from(self.remote_sdp.is_some())
            + self.candidates.len()
            + usize::from(self.restart.is_some())
    }
}

enum RtcWork {
    Peer(String, PendingPeerRtcOps),
    IceServers(Vec<crate::proto::IceServer>),
}

#[derive(Default)]
struct RtcSchedulerState {
    pending: HashMap<String, PendingPeerRtcOps>,
    ready: VecDeque<String>,
    latest_generations: HashMap<String, u32>,
    applied_generations: HashMap<String, u32>,
    pending_ice_servers: Option<Vec<crate::proto::IceServer>>,
    ice_servers_scheduled: bool,
    closed: bool,
}

#[derive(Default)]
struct RtcSchedulerCounters {
    stale_discarded: AtomicU64,
    coalesced: AtomicU64,
    candidate_duplicates: AtomicU64,
    overflows: AtomicU64,
    max_depth: AtomicU64,
}

#[derive(Clone, Default)]
struct RtcSchedulerSnapshot {
    depth: u64,
    max_depth: u64,
    oldest_age_ms: u64,
    stale_discarded: u64,
    coalesced: u64,
    candidate_duplicates: u64,
    overflows: u64,
    desired_generation_max: u32,
    applied_generation_max: u32,
    generation_lag_max: u32,
    peers: Vec<crate::proto::RtcControlPeerStats>,
}

struct RtcOpScheduler {
    state: ParkingMutex<RtcSchedulerState>,
    changed: ParkingCondvar,
    counters: RtcSchedulerCounters,
}

impl RtcOpScheduler {
    fn new() -> Self {
        Self {
            state: ParkingMutex::new(RtcSchedulerState::default()),
            changed: ParkingCondvar::new(),
            counters: RtcSchedulerCounters::default(),
        }
    }

    fn submit(&self, op: RtcOp) -> bool {
        let mut state = self.state.lock();
        if state.closed {
            return false;
        }
        if let RtcOp::SetIceServers { servers } = op {
            if state.pending_ice_servers.replace(servers).is_some() {
                self.counters.coalesced.fetch_add(1, Ordering::Relaxed);
            }
            state.ice_servers_scheduled = true;
            self.update_max_depth(&state);
            self.changed.notify_one();
            return true;
        }

        let (peer_id, generation) = match &op {
            RtcOp::AddPeer {
                peer_id,
                generation,
                ..
            }
            | RtcOp::RemovePeer {
                peer_id,
                generation,
            }
            | RtcOp::SetRemoteSdp {
                peer_id,
                generation,
                ..
            }
            | RtcOp::AddIce {
                peer_id,
                generation,
                ..
            }
            | RtcOp::RestartIce {
                peer_id,
                generation,
                ..
            } => (peer_id.clone(), *generation),
            RtcOp::SetIceServers { .. } => unreachable!(),
        };
        if generation == 0 {
            self.counters.overflows.fetch_add(1, Ordering::Relaxed);
            return false;
        }

        if !state.latest_generations.contains_key(&peer_id)
            && state.latest_generations.len() >= RTC_MAX_TRACKED_PEERS
        {
            self.counters.overflows.fetch_add(1, Ordering::Relaxed);
            return false;
        }
        let latest = state.latest_generations.get(&peer_id).copied().unwrap_or(0);
        if generation < latest {
            self.counters
                .stale_discarded
                .fetch_add(1, Ordering::Relaxed);
            return true;
        }

        let already_pending = state.pending.contains_key(&peer_id);
        if !already_pending && state.pending.len() >= RTC_MAX_PENDING_PEERS {
            self.counters.overflows.fetch_add(1, Ordering::Relaxed);
            return false;
        }
        if generation > latest {
            state.latest_generations.insert(peer_id.clone(), generation);
            if let Some(previous) = state.pending.remove(&peer_id) {
                self.counters
                    .stale_discarded
                    .fetch_add(previous.operation_count() as u64, Ordering::Relaxed);
            }
        }

        let needs_schedule = !already_pending;
        let pending = state
            .pending
            .entry(peer_id.clone())
            .or_insert_with(|| PendingPeerRtcOps::new(generation));
        if pending.generation != generation {
            self.counters
                .stale_discarded
                .fetch_add(pending.operation_count() as u64, Ordering::Relaxed);
            *pending = PendingPeerRtcOps::new(generation);
        }

        match op {
            RtcOp::AddPeer {
                offerer,
                relay_only,
                min_encoder_epoch,
                ..
            } => {
                if pending
                    .add
                    .replace((offerer, relay_only, min_encoder_epoch))
                    .is_some()
                {
                    self.counters.coalesced.fetch_add(1, Ordering::Relaxed);
                }
                pending.remove = false;
            }
            RtcOp::RemovePeer { .. } => {
                let discarded = pending.operation_count();
                pending.remove = true;
                pending.add = None;
                pending.remote_sdp = None;
                pending.candidates.clear();
                pending.candidate_bytes = 0;
                pending.restart = None;
                if discarded > 0 {
                    self.counters
                        .stale_discarded
                        .fetch_add(discarded as u64, Ordering::Relaxed);
                }
            }
            RtcOp::SetRemoteSdp { sdp_type, sdp, .. } => {
                if pending.remote_sdp.replace((sdp_type, sdp)).is_some() {
                    self.counters.coalesced.fetch_add(1, Ordering::Relaxed);
                }
            }
            RtcOp::AddIce { candidate, .. } => {
                if pending.candidates.iter().any(|queued| queued == &candidate) {
                    self.counters
                        .candidate_duplicates
                        .fetch_add(1, Ordering::Relaxed);
                } else if pending.candidates.len() >= RTC_MAX_PENDING_CANDIDATES_PER_PEER
                    || pending.candidate_bytes.saturating_add(candidate.len())
                        > RTC_MAX_PENDING_CANDIDATE_BYTES_PER_PEER
                {
                    self.counters.overflows.fetch_add(1, Ordering::Relaxed);
                    return false;
                } else {
                    pending.candidate_bytes += candidate.len();
                    pending.candidates.push_back(candidate);
                }
            }
            RtcOp::RestartIce {
                relay_only,
                create_offer,
                ..
            } => {
                if pending
                    .restart
                    .replace((relay_only, create_offer))
                    .is_some()
                {
                    self.counters.coalesced.fetch_add(1, Ordering::Relaxed);
                }
            }
            RtcOp::SetIceServers { .. } => unreachable!(),
        }

        if needs_schedule {
            state.ready.push_back(peer_id);
        }
        self.update_max_depth(&state);
        self.changed.notify_one();
        true
    }

    fn recv(&self) -> Option<RtcWork> {
        let mut state = self.state.lock();
        loop {
            if state.closed {
                return None;
            }
            if state.ice_servers_scheduled {
                state.ice_servers_scheduled = false;
                if let Some(servers) = state.pending_ice_servers.take() {
                    return Some(RtcWork::IceServers(servers));
                }
            }
            while let Some(peer_id) = state.ready.pop_front() {
                if let Some(pending) = state.pending.remove(&peer_id) {
                    return Some(RtcWork::Peer(peer_id, pending));
                }
            }
            self.changed.wait(&mut state);
        }
    }

    fn is_current(&self, peer_id: &str, generation: u32) -> bool {
        self.state
            .lock()
            .latest_generations
            .get(peer_id)
            .is_some_and(|current| *current == generation)
    }

    fn mark_applied(&self, peer_id: &str, generation: u32) {
        let mut state = self.state.lock();
        if state
            .latest_generations
            .get(peer_id)
            .is_some_and(|current| *current == generation)
        {
            state
                .applied_generations
                .insert(peer_id.to_string(), generation);
        }
    }

    fn close(&self) {
        let mut state = self.state.lock();
        state.closed = true;
        state.pending.clear();
        state.ready.clear();
        state.pending_ice_servers = None;
        self.changed.notify_all();
    }

    fn snapshot(&self) -> RtcSchedulerSnapshot {
        let state = self.state.lock();
        let depth = Self::depth(&state) as u64;
        let oldest_age_ms = state
            .pending
            .values()
            .map(|pending| {
                pending
                    .queued_at
                    .elapsed()
                    .as_millis()
                    .min(u64::MAX as u128) as u64
            })
            .max()
            .unwrap_or(0);
        let desired_generation_max = state
            .latest_generations
            .values()
            .copied()
            .max()
            .unwrap_or(0);
        let applied_generation_max = state
            .applied_generations
            .values()
            .copied()
            .max()
            .unwrap_or(0);
        let generation_lag_max = state
            .latest_generations
            .iter()
            .map(|(peer_id, desired)| {
                desired.saturating_sub(state.applied_generations.get(peer_id).copied().unwrap_or(0))
            })
            .max()
            .unwrap_or(0);
        let mut peers = state
            .latest_generations
            .iter()
            .map(
                |(peer_id, desired_generation)| crate::proto::RtcControlPeerStats {
                    peer_id: peer_id.clone(),
                    desired_generation: *desired_generation,
                    applied_generation: state
                        .applied_generations
                        .get(peer_id)
                        .copied()
                        .unwrap_or(0),
                },
            )
            .collect::<Vec<_>>();
        peers.sort_unstable_by(|left, right| left.peer_id.cmp(&right.peer_id));
        RtcSchedulerSnapshot {
            depth,
            max_depth: self.counters.max_depth.load(Ordering::Relaxed),
            oldest_age_ms,
            stale_discarded: self.counters.stale_discarded.load(Ordering::Relaxed),
            coalesced: self.counters.coalesced.load(Ordering::Relaxed),
            candidate_duplicates: self.counters.candidate_duplicates.load(Ordering::Relaxed),
            overflows: self.counters.overflows.load(Ordering::Relaxed),
            desired_generation_max,
            applied_generation_max,
            generation_lag_max,
            peers,
        }
    }

    fn update_max_depth(&self, state: &RtcSchedulerState) {
        self.counters
            .max_depth
            .fetch_max(Self::depth(state) as u64, Ordering::Relaxed);
    }

    fn depth(state: &RtcSchedulerState) -> usize {
        state
            .pending
            .values()
            .map(PendingPeerRtcOps::operation_count)
            .sum::<usize>()
            + usize::from(state.pending_ice_servers.is_some())
    }
}

#[derive(Default)]
struct EncoderPrivacyEpochState {
    applied: u64,
    failed: bool,
}

/// Coordinates privacy boundaries between the control thread and the encoder writer. Requests
/// are monotonic and may be coalesced by the writer; waiters only require that their requested
/// epoch (or a newer one) has been fully applied.
#[derive(Default)]
struct EncoderPrivacyEpoch {
    requested: Arc<AtomicU64>,
    reset_dsp: AtomicBool,
    state: Mutex<EncoderPrivacyEpochState>,
    changed: Condvar,
}

impl EncoderPrivacyEpoch {
    fn request(&self) -> Result<u64, String> {
        let mut current = self.requested.load(Ordering::Acquire);
        loop {
            let next = current
                .checked_add(1)
                .ok_or_else(|| "encoder privacy epoch exhausted".to_string())?;
            match self.requested.compare_exchange_weak(
                current,
                next,
                Ordering::AcqRel,
                Ordering::Acquire,
            ) {
                Ok(_) => return Ok(next),
                Err(observed) => current = observed,
            }
        }
    }

    fn request_dsp_reset(&self) -> Result<u64, String> {
        self.reset_dsp.store(true, Ordering::Release);
        self.request()
    }

    fn requested(&self) -> u64 {
        self.requested.load(Ordering::Acquire)
    }
    fn is_settled(&self) -> bool {
        let state = self.state.lock().unwrap();
        !state.failed && state.applied >= self.requested()
    }

    fn requested_source(&self) -> Arc<AtomicU64> {
        self.requested.clone()
    }

    fn publish_applied(&self, epoch: u64) {
        let mut state = self.state.lock().unwrap();
        state.applied = state.applied.max(epoch);
        self.changed.notify_all();
    }

    fn fail(&self) {
        let mut state = self.state.lock().unwrap();
        state.failed = true;
        self.changed.notify_all();
    }

    fn wait_applied(&self, epoch: u64, timeout: Duration) -> Result<(), String> {
        let deadline = Instant::now() + timeout;
        let mut state = self.state.lock().unwrap();
        while state.applied < epoch && !state.failed {
            let remaining = deadline.saturating_duration_since(Instant::now());
            if remaining.is_zero() {
                return Err(format!(
                    "encoder privacy epoch {epoch} was not applied within {}ms",
                    timeout.as_millis()
                ));
            }
            let (next, wait) = self.changed.wait_timeout(state, remaining).unwrap();
            state = next;
            if wait.timed_out() && state.applied < epoch {
                return Err(format!(
                    "encoder privacy epoch {epoch} was not applied within {}ms",
                    timeout.as_millis()
                ));
            }
        }
        if state.failed {
            Err("encoder privacy reset failed".to_string())
        } else {
            Ok(())
        }
    }
}

fn capture_frame_authorized(frame_epoch: u64, active_epoch: u64, requested_epoch: u64) -> bool {
    frame_epoch == active_epoch && requested_epoch == active_epoch
}

#[derive(Debug, Default)]
struct HfpTransitionState {
    generation: u64,
    pending: bool,
}

impl HfpTransitionState {
    fn begin(&mut self) -> u64 {
        self.generation = self.generation.saturating_add(1);
        self.pending = true;
        self.generation
    }

    fn cancel(&mut self) {
        self.generation = self.generation.saturating_add(1);
        self.pending = false;
    }

    fn complete(&mut self, generation: u64) -> bool {
        if self.generation != generation || !self.pending {
            return false;
        }
        self.pending = false;
        true
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum HfpResumeDecision {
    Pending,
    Stale,
    FirstCallback,
    Timeout,
}

fn hfp_resume_decision(
    current_generation: u64,
    expected_generation: u64,
    first_callback_seen: bool,
    now: Instant,
    deadline: Instant,
) -> HfpResumeDecision {
    if current_generation != expected_generation {
        HfpResumeDecision::Stale
    } else if first_callback_seen {
        HfpResumeDecision::FirstCallback
    } else if now >= deadline {
        HfpResumeDecision::Timeout
    } else {
        HfpResumeDecision::Pending
    }
}

fn stop_capture_before_clearing_override(was_qualified: bool, capture_mode: CaptureMode) -> bool {
    was_qualified && capture_mode == CaptureMode::Stopped
}
#[derive(Debug, Clone, PartialEq, Eq)]
struct HfpRouteRequest {
    input_id: String,
    output_id: String,
    synthetic: bool,
    capture_active: bool,
}

#[derive(Debug, Clone, Default)]
struct HfpRouteCache {
    request: Option<HfpRouteRequest>,
    plan: Option<HfpRoutePlan>,
}

impl HfpRouteCache {
    fn lookup(&self, request: &HfpRouteRequest) -> Option<Option<HfpRoutePlan>> {
        (self.request.as_ref() == Some(request)).then(|| self.plan.clone())
    }

    fn store(&mut self, request: HfpRouteRequest, plan: Option<HfpRoutePlan>) {
        self.request = Some(request);
        self.plan = plan;
    }

    fn clear(&mut self) {
        self.request = None;
        self.plan = None;
    }
}

fn close_capture_privacy(
    capture_transmit_enabled: &AtomicBool,
    encoder_privacy: &EncoderPrivacyEpoch,
    ring_consumer: &CaptureFrameConsumer,
) -> Result<(), String> {
    let was_transmitting = capture_transmit_enabled.swap(false, Ordering::AcqRel);
    ring_consumer.discard_all();
    if !was_transmitting && encoder_privacy.is_settled() {
        return Ok(());
    }
    let epoch = encoder_privacy.request()?;
    encoder_privacy.wait_applied(epoch, ENCODER_PRIVACY_EPOCH_TIMEOUT)
}

fn apply_private_radio_scope(
    capture_transmit_enabled: &AtomicBool,
    encoder_privacy: &EncoderPrivacyEpoch,
    ring_consumer: &CaptureFrameConsumer,
    apply: impl FnOnce(u64) -> bool,
) -> Result<(), String> {
    let was_transmitting = capture_transmit_enabled.load(Ordering::Acquire);
    let previous_epoch = encoder_privacy.requested();
    close_capture_privacy(capture_transmit_enabled, encoder_privacy, ring_consumer)?;
    if encoder_privacy.requested() == previous_epoch {
        let epoch = encoder_privacy.request()?;
        encoder_privacy.wait_applied(epoch, ENCODER_PRIVACY_EPOCH_TIMEOUT)?;
    }
    if !apply(encoder_privacy.requested()) {
        return Err("private radio RTP privacy fence failed".to_string());
    }
    // Reject callbacks begun while the audience transition was still in flight.
    let epoch = encoder_privacy.request_dsp_reset()?;
    encoder_privacy.wait_applied(epoch, ENCODER_PRIVACY_EPOCH_TIMEOUT)?;
    ring_consumer.discard_all();
    capture_transmit_enabled.store(was_transmitting, Ordering::Release);
    Ok(())
}

fn apply_capture_mode(
    mode: CaptureMode,
    producer: &mut CaptureProducer,
    capture_warm_enabled: &mut bool,
    capture_transmit_enabled: &AtomicBool,
    monitor_enabled: bool,
    encoder_privacy: &EncoderPrivacyEpoch,
    ring_consumer: &CaptureFrameConsumer,
) -> Result<(), String> {
    match mode {
        CaptureMode::Transmit => {
            capture_transmit_enabled.store(false, Ordering::Release);
            ring_consumer.discard_all();
            if !*capture_warm_enabled {
                let epoch = encoder_privacy.request()?;
                encoder_privacy.wait_applied(epoch, ENCODER_PRIVACY_EPOCH_TIMEOUT)?;
            }
            producer.start()?;
            capture_transmit_enabled.store(true, Ordering::Release);
        }
        CaptureMode::Warm => {
            close_capture_privacy(capture_transmit_enabled, encoder_privacy, ring_consumer)?;
            producer.warm()?;
            *capture_warm_enabled = true;
        }
        CaptureMode::Stopped => {
            close_capture_privacy(capture_transmit_enabled, encoder_privacy, ring_consumer)?;
            *capture_warm_enabled = false;
            if !monitor_enabled {
                producer.stop()?;
            }
        }
    }
    Ok(())
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
struct CapturePacerKey {
    encoder_epoch: u64,
    capture_generation: u64,
    capture_open_attempt: u64,
}

#[derive(Default)]
struct CaptureFramePacer {
    key: Option<CapturePacerKey>,
    next_deadline: Option<Instant>,
}

impl CaptureFramePacer {
    fn reset(&mut self) {
        self.key = None;
        self.next_deadline = None;
    }

    fn deadline(&mut self, key: CapturePacerKey, now: Instant) -> Instant {
        if self.key != Some(key) {
            self.key = Some(key);
            self.next_deadline = None;
        }
        // Rebase on lateness. A stalled encoder must never catch up by emitting multiple RTP
        // packets back-to-back; keeping the old deadline would recreate the Cubeb startup burst.
        let deadline = self.next_deadline.map_or(now, |old| old.max(now));
        self.next_deadline = Some(deadline + CAPTURE_EGRESS_INTERVAL);
        deadline
    }
}

fn capture_callback_is_stale(capture_callback_ts_ns: u64, now_ns: u64) -> bool {
    capture_callback_ts_ns != 0
        && now_ns.saturating_sub(capture_callback_ts_ns) > CAPTURE_EGRESS_MAX_CALLBACK_AGE_NS
}

fn recover_stale_capture_edge(
    capture_ring: &CaptureFrameConsumer,
    pacer: &mut CaptureFramePacer,
    diagnostics: &CaptureDiagnostics,
    monitor_state: &MicrophoneMonitorState,
    monitor_playback: &Mutex<PlaybackRing>,
) {
    let discarded = capture_ring.discard_all();
    pacer.reset();
    diagnostics.note_egress_stale_recovery(discarded);
    if monitor_state.enabled() {
        monitor_state.reset_playout(|| monitor_playback.lock().unwrap().discard_all());
    }
}

const CAPTURE_MEDIA_FRAME_NS: u64 = 20_000_000;

#[derive(Default)]
struct CaptureMediaTimeline {
    key: Option<CapturePacerKey>,
    last_sent_sequence: Option<u64>,
    last_sent_capture_ts_ns: Option<u64>,
}

impl CaptureMediaTimeline {
    fn reset(&mut self) {
        self.key = None;
        self.last_sent_sequence = None;
        self.last_sent_capture_ts_ns = None;
    }

    fn skipped_before(
        &mut self,
        key: CapturePacerKey,
        sequence: u64,
        capture_ts_ns: u64,
        capture_timestamp_valid: bool,
    ) -> u64 {
        if self.key != Some(key) {
            let restarted_live_stream = self.key.is_some() && self.last_sent_sequence.is_some();
            self.key = Some(key);
            self.last_sent_sequence = None;
            self.last_sent_capture_ts_ns = None;
            return if restarted_live_stream {
                MAX_CONCEAL_FRAMES as u64 + 1
            } else {
                0
            };
        }
        let sequence_gap = self
            .last_sent_sequence
            .and_then(|previous| sequence.checked_sub(previous))
            .map_or(0, |distance| distance.saturating_sub(1));
        let clock_gap = if capture_timestamp_valid {
            self.last_sent_capture_ts_ns
                .and_then(|previous| capture_ts_ns.checked_sub(previous))
                .map(|elapsed| {
                    elapsed
                        .saturating_add(CAPTURE_MEDIA_FRAME_NS / 2)
                        .checked_div(CAPTURE_MEDIA_FRAME_NS)
                        .unwrap_or(0)
                        .saturating_sub(1)
                })
                .unwrap_or(0)
        } else {
            0
        };
        sequence_gap.max(clock_gap)
    }

    fn note_sent(&mut self, sequence: u64, capture_ts_ns: u64, capture_timestamp_valid: bool) {
        self.last_sent_sequence = Some(sequence);
        self.last_sent_capture_ts_ns = capture_timestamp_valid.then_some(capture_ts_ns);
    }
}

pub fn run_session(stream: TcpStream, cfg: &ServerConfig) -> std::io::Result<()> {
    let Some((reader, local_only)) = authenticate_session(&stream, cfg)? else {
        return Ok(());
    };
    run_authenticated_session(stream, cfg, reader, local_only)
}

fn authenticate_session(
    stream: &TcpStream,
    cfg: &ServerConfig,
) -> std::io::Result<Option<(BufReader<TcpStream>, bool)>> {
    stream.set_nodelay(true).ok();
    stream
        .set_write_timeout(Some(Duration::from_millis(250)))
        .ok();
    let mut reader = BufReader::new(stream.try_clone()?);
    reader
        .get_ref()
        .set_read_timeout(Some(Duration::from_secs(10)))?;
    eprintln!("pc-capture: startup stage=hello-read");
    let first = match read_frame_checked(&mut reader) {
        Ok(Frame::Control(s)) => s,
        _ => {
            eprintln!("pc-capture: startup stage=hello-rejected reason=frame");
            return Ok(None);
        }
    };
    let op = match parse_inbound(&first) {
        Ok(op) => op,
        Err(_) => {
            eprintln!("pc-capture: startup stage=hello-rejected reason=parse");
            return Ok(None);
        }
    };
    let result = validate_hello(&op, &cfg.token);
    if result != HelloResult::Accept {
        eprintln!("pc-capture: startup stage=hello-rejected reason={result:?}");
        return Ok(None);
    }
    let local_only = matches!(
        op,
        InboundOp::Hello {
            local_only: true,
            ..
        }
    );
    eprintln!("pc-capture: startup stage=hello-accepted localOnly={local_only}");
    reader.get_ref().set_read_timeout(None)?;
    Ok(Some((reader, local_only)))
}

#[allow(clippy::while_let_loop)]
fn run_authenticated_session(
    stream: TcpStream,
    cfg: &ServerConfig,
    mut reader: BufReader<TcpStream>,
    local_only: bool,
) -> std::io::Result<()> {
    let started = Instant::now();
    // Establish the process-local monotonic epoch before either audio stream can callback.
    let _ = monotonic_ns();
    let conn = Arc::new(Mutex::new(stream.try_clone()?));
    #[cfg(windows)]
    let mut obs_window = crate::obs_window::ObsCaptureWindow::new();
    #[cfg(windows)]
    let mut obs_recording = crate::obs_recording::ObsRecording::new();

    let counters = Arc::new(NativeCounters::default());
    let (local_signal_tx, local_signal_rx) = std::sync::mpsc::channel::<LocalSignal>();
    let rtc_control_signal_tx = local_signal_tx.clone();
    let voice = if local_only {
        eprintln!("pc-capture: startup stage=local-preview transport=skipped");
        None
    } else {
        eprintln!("pc-capture: startup stage=opus");
        let encoder = OpusCodec::new().map_err(|error| {
            eprintln!("pc-capture: opus encoder init failed before ready: {error}");
            std::io::Error::other(format!("opus encoder init failed: {error}"))
        })?;
        let rtc = Arc::new(RtcEngine::new_with_counters(
            local_signal_tx,
            counters.clone(),
        ));
        if !rtc.transport_ready() {
            let detail = rtc
                .transport_error()
                .unwrap_or("Pion transport unavailable");
            eprintln!("pc-capture: startup stage=transport-failed error={detail}");
            write_frame(
                &conn,
                &encode_control(&error_json("transport-init", "Pion transport unavailable")),
            )?;
            return Err(std::io::Error::other(format!(
                "Pion transport init failed: {detail}"
            )));
        }
        eprintln!(
            "pc-capture: startup stage=transport-ready elapsedMs={}",
            started.elapsed().as_millis()
        );
        Some((encoder, rtc))
    };
    let rtc = voice.as_ref().map(|(_, rtc)| rtc.clone());
    let rtc_scheduler = Arc::new(RtcOpScheduler::new());
    eprintln!("pc-capture: startup stage=dsp");
    let dsp = Arc::new(Mutex::new(crate::dsp::Dsp::new(
        crate::dsp::DspConfig::default(),
    )));
    let devices = session_devices(cfg.synthetic);
    let output_devices = session_devices(cfg.synthetic);
    eprintln!("pc-capture: startup stage=ready-write");
    write_frame(
        &conn,
        &encode_control(&ready_json(&devices, &output_devices, local_only)),
    )?;
    eprintln!(
        "pc-capture: startup stage=ready-sent localOnly={local_only} elapsedMs={}",
        started.elapsed().as_millis()
    );

    let playback = Arc::new(Mutex::new(PlaybackRing::new(8 * proto::AUDIO_OUT_FRAMES)));
    let monitor_playback = Arc::new(Mutex::new(PlaybackRing::new(MONITOR_RING_CAPACITY_PAIRS)));
    let monitor_state = Arc::new(MicrophoneMonitorState::default());
    let playback_lifecycle = Arc::new(Mutex::new(PlaybackLifecycle::default()));
    let out_selected: Arc<Mutex<Option<String>>> = Arc::new(Mutex::new(None));
    let out_override: Arc<Mutex<Option<String>>> = Arc::new(Mutex::new(None));
    let hfp_transition = Arc::new(Mutex::new(HfpTransitionState::default()));
    let out_spawn_ns = Arc::new(AtomicU64::new(0));
    let out_progress = Arc::new(PlaybackProgress::default());
    let aec_timing = Arc::new(AecTiming::default());
    aec_timing.set_render_enabled(dsp.lock().unwrap().aec_active());
    let media_diagnostics = Arc::new(MediaDiagnostics::default());
    let (media_event_tx, media_event_rx) = std::sync::mpsc::sync_channel(64);

    let session_stopping = Arc::new(AtomicBool::new(false));
    let (critical_tx, critical_rx) = std::sync::mpsc::channel::<String>();
    let session_supervisor = SessionSupervisor {
        stopping: session_stopping.clone(),
        failures: critical_tx.clone(),
    };
    let playback_supervision = PlaybackSupervision {
        progress: out_progress.clone(),
        aec_timing: aec_timing.clone(),
        media_diagnostics: media_diagnostics.clone(),
        media_events: media_event_tx.clone(),
        session: session_supervisor.clone(),
    };
    let critical_monitor_handle =
        spawn_critical_failure_monitor(stream.try_clone()?, session_stopping.clone(), critical_rx);
    let playback_watchdog_handle = spawn_playback_watchdog(
        playback_lifecycle.clone(),
        playback.clone(),
        out_spawn_ns.clone(),
        playback_supervision.clone(),
    );

    let (ring_producer, ring_consumer) = capture_frame_ring(RING_CAPACITY);
    let encoder_privacy = Arc::new(EncoderPrivacyEpoch::default());
    let capture_transmit_enabled = Arc::new(AtomicBool::new(false));
    let mut private_radio_scope = proto::PrivateRadioScope::default();
    let stop = Arc::new(AtomicBool::new(false));
    let mut producer = CaptureProducer::new(
        cfg.synthetic,
        ring_producer,
        ring_consumer.clone(),
        encoder_privacy.requested_source(),
        conn.clone(),
        aec_timing.clone(),
        media_diagnostics.capture.clone(),
        media_event_tx.clone(),
    );
    let mut capture_warm_enabled = false;
    let input = Arc::new(Mutex::new(InputConfig::default()));
    let telemetry = Arc::new(TelemetryMailbox::default());
    let telemetry_stop = Arc::new(AtomicBool::new(false));
    let telemetry_handle = spawn_telemetry_writer(
        telemetry.clone(),
        media_event_rx,
        telemetry_stop.clone(),
        conn.clone(),
        TelemetrySources {
            counters: counters.clone(),
            capture_ring: ring_consumer.clone(),
            playback_ring: playback.clone(),
            dsp: dsp.clone(),
            input: input.clone(),
            aec_timing: aec_timing.clone(),
            media_diagnostics: media_diagnostics.clone(),
            rtc_scheduler: rtc_scheduler.clone(),
            rtc: rtc.clone(),
            #[cfg(windows)]
            obs_recording: obs_recording.shared.clone(),
        },
        session_supervisor.clone(),
    );
    let rtc_stop = Arc::new(AtomicBool::new(false));
    let ctrl_scheduler = rtc_scheduler.clone();
    let ctrl_signal_tx = rtc_control_signal_tx;
    let ctrl_handle = spawn_rtc(
        "rtc-control",
        &session_supervisor,
        rtc.clone(),
        move |ctrl_rtc| {
            while let Some(work) = ctrl_scheduler.recv() {
                match work {
                    RtcWork::IceServers(servers) => ctrl_rtc.set_ice_servers(&servers),
                    RtcWork::Peer(peer_id, mut pending) => {
                        let generation = pending.generation;
                        if !ctrl_scheduler.is_current(&peer_id, generation) {
                            continue;
                        }
                        let acknowledge = |state: &str| {
                            let _ = ctrl_signal_tx.send(LocalSignal::PeerState {
                                peer_id: peer_id.clone(),
                                generation,
                                state: state.to_string(),
                            });
                        };
                        if pending.remove {
                            if ctrl_rtc.remove_peer(&peer_id, generation)
                                && ctrl_scheduler.is_current(&peer_id, generation)
                            {
                                ctrl_scheduler.mark_applied(&peer_id, generation);
                                acknowledge("native-peer-removed");
                            }
                            continue;
                        }
                        if let Some((offerer, relay_only, min_encoder_epoch)) = pending.add.take() {
                            if !ctrl_rtc.add_peer(
                                peer_id.clone(),
                                offerer,
                                relay_only,
                                generation,
                                min_encoder_epoch,
                            ) {
                                continue;
                            }
                            if !ctrl_scheduler.is_current(&peer_id, generation) {
                                continue;
                            }
                            ctrl_scheduler.mark_applied(&peer_id, generation);
                            acknowledge("native-peer-added");
                        }
                        // A restart may carry a new ICE policy/server snapshot. Apply it before a
                        // coalesced remote offer so Pion gathers the answer from that snapshot rather
                        // than answering first and updating the configuration too late.
                        if let Some((relay_only, create_offer)) = pending.restart.take() {
                            if !ctrl_scheduler.is_current(&peer_id, generation) {
                                continue;
                            }
                            if !ctrl_rtc.restart_ice(&peer_id, generation, relay_only, create_offer)
                            {
                                continue;
                            }
                            acknowledge("native-ice-restarted");
                        }
                        if let Some((sdp_type, sdp)) = pending.remote_sdp.take() {
                            if !ctrl_scheduler.is_current(&peer_id, generation) {
                                continue;
                            }
                            if !ctrl_rtc.set_remote_sdp(&peer_id, generation, &sdp_type, &sdp) {
                                continue;
                            }
                            acknowledge("native-remote-sdp-applied");
                        }
                        while let Some(candidate) = pending.candidates.pop_front() {
                            if !ctrl_scheduler.is_current(&peer_id, generation) {
                                break;
                            }
                            if !ctrl_rtc.add_ice_candidate(&peer_id, generation, &candidate) {
                                break;
                            }
                        }
                    }
                }
            }
        },
    );

    let writer_ring = ring_consumer.clone();
    let writer_stop = stop.clone();
    let writer_dsp = dsp.clone();
    let writer_input = input.clone();
    let writer_telemetry = telemetry.clone();
    let writer_counters = counters.clone();
    let writer_aec_timing = aec_timing.clone();
    let writer_capture_diagnostics = media_diagnostics.capture.clone();
    let writer_privacy = encoder_privacy.clone();
    let writer_transmit_enabled = capture_transmit_enabled.clone();
    let writer_monitor_playback = monitor_playback.clone();
    let writer_monitor_state = monitor_state.clone();
    let writer_handle = spawn_critical_worker("encoder", session_supervisor.clone(), move || {
        let mut voice = voice;
        let mut level_cadence = LevelCadence::new(Instant::now());
        let mut last_dropped = 0u64;
        let mut last_capture_stream = None;
        let mut noise_gate = NoiseGate::default();
        let mut applied_encoder_policy_generation = 0u64;
        let mut active_encoder_epoch = 0u64;
        let mut pacer = CaptureFramePacer::default();
        let mut media_timeline = CaptureMediaTimeline::default();
        let mut encoder_history_is_reset = false;
        let mut was_transmit_enabled = false;
        let mut last_render = None;
        let mut monitor_stereo = vec![0.0f32; proto::AUDIO_OUT_SAMPLES];
        let silence_frame = [0.0f32; proto::FRAME_SAMPLES];
        let mut frame = AudioFrame {
            encoder_epoch: 0,
            capture_generation: 0,
            capture_open_attempt: 0,
            capture_ts_ns: 0,
            capture_callback_ts_ns: 0,
            capture_timestamp_valid: false,
            samples: vec![0.0; proto::FRAME_SAMPLES],
        };
        'encoder: while !writer_stop.load(Ordering::Relaxed) {
            let requested_epoch = writer_privacy.requested();
            if requested_epoch > active_encoder_epoch {
                writer_ring.discard_all();
                if writer_privacy.reset_dsp.swap(false, Ordering::AcqRel) {
                    let dsp_reset = writer_dsp
                        .lock()
                        .map_err(|_| "DSP privacy lock poisoned".to_string())
                        .and_then(|mut dsp| dsp.reset_capture_history());
                    if let Err(error) = dsp_reset {
                        writer_privacy.fail();
                        eprintln!("pc-capture: DSP privacy reset failed: {error}");
                        return;
                    }
                    last_render = None;
                }
                if let Some((encoder, writer_rtc)) = &mut voice {
                    if let Err(error) = encoder.reset_encoder() {
                        writer_counters.opus_errors.fetch_add(1, Ordering::Relaxed);
                        writer_privacy.fail();
                        eprintln!("pc-capture: Opus privacy reset failed: {error}");
                        return;
                    }
                    if !writer_rtc.advance_encoder_epoch(requested_epoch) {
                        writer_counters.opus_errors.fetch_add(1, Ordering::Relaxed);
                        writer_privacy.fail();
                        eprintln!("pc-capture: RTP privacy drain exceeded {}ms", 500);
                        return;
                    }
                }
                encoder_history_is_reset = true;
                noise_gate.reset();
                last_capture_stream = None;
                pacer.reset();
                media_timeline.reset();
                applied_encoder_policy_generation = 0;
                active_encoder_epoch = requested_epoch;
                writer_privacy.publish_applied(active_encoder_epoch);
            }
            let dropped = writer_ring.dropped();
            if let Some(capture_sequence) = writer_ring.pop_into_with_sequence(&mut frame) {
                let transmit_enabled = writer_transmit_enabled.load(Ordering::Acquire);
                let monitor_enabled = writer_monitor_state.enabled();
                if transmit_enabled && !was_transmit_enabled {
                    pacer.reset();
                    media_timeline.reset();
                }
                was_transmit_enabled = transmit_enabled;
                if !transmit_enabled && !monitor_enabled {
                    pacer.reset();
                    media_timeline.reset();
                    continue;
                }
                let f = &mut frame;
                if !capture_frame_authorized(
                    f.encoder_epoch,
                    active_encoder_epoch,
                    writer_privacy.requested(),
                ) {
                    // This includes a callback that began before a privacy reset but enqueued
                    // afterward. Such PCM must never seed the reset encoder/DRED history.
                    continue;
                }
                if !writer_capture_diagnostics
                    .is_active_stream(f.capture_generation, f.capture_open_attempt)
                {
                    writer_capture_diagnostics.note_stale_generation_frame();
                    continue;
                }
                if capture_callback_is_stale(f.capture_callback_ts_ns, monotonic_ns()) {
                    recover_stale_capture_edge(
                        &writer_ring,
                        &mut pacer,
                        &writer_capture_diagnostics,
                        &writer_monitor_state,
                        &writer_monitor_playback,
                    );
                    continue;
                }
                let capture_stream = (f.capture_generation, f.capture_open_attempt);
                let pacer_key = CapturePacerKey {
                    encoder_epoch: active_encoder_epoch,
                    capture_generation: f.capture_generation,
                    capture_open_attempt: f.capture_open_attempt,
                };
                let deadline = pacer.deadline(pacer_key, Instant::now());
                while Instant::now() < deadline {
                    if writer_stop.load(Ordering::Acquire)
                        || !capture_frame_authorized(
                            f.encoder_epoch,
                            active_encoder_epoch,
                            writer_privacy.requested(),
                        )
                        || !writer_capture_diagnostics
                            .is_active_stream(f.capture_generation, f.capture_open_attempt)
                    {
                        continue 'encoder;
                    }
                    if !writer_transmit_enabled.load(Ordering::Acquire)
                        && !writer_monitor_state.enabled()
                    {
                        pacer.reset();
                        continue 'encoder;
                    }
                    let remaining = deadline.saturating_duration_since(Instant::now());
                    std::thread::sleep(remaining.min(Duration::from_millis(2)));
                }
                if capture_callback_is_stale(f.capture_callback_ts_ns, monotonic_ns()) {
                    recover_stale_capture_edge(
                        &writer_ring,
                        &mut pacer,
                        &writer_capture_diagnostics,
                        &writer_monitor_state,
                        &writer_monitor_playback,
                    );
                    continue;
                }
                let transmit_enabled = writer_transmit_enabled.load(Ordering::Acquire);
                let monitor_enabled = writer_monitor_state.enabled();
                if !transmit_enabled && !monitor_enabled {
                    pacer.reset();
                    continue;
                }
                writer_counters
                    .capture_frames
                    .fetch_add(1, Ordering::Relaxed);
                if writer_capture_diagnostics.signal_windows_enabled() {
                    writer_capture_diagnostics.pre_dsp.record(&f.samples);
                }
                let capture_stream_changed = last_capture_stream != Some(capture_stream);
                if capture_stream_changed && writer_monitor_state.enabled() {
                    writer_monitor_state.reset_playout(|| {
                        writer_monitor_playback.lock().unwrap().discard_all();
                    });
                }
                let mut dsp = writer_dsp.lock().unwrap();
                if capture_stream_changed {
                    dsp.begin_capture_generation();
                    noise_gate.reset();
                    last_capture_stream = Some(capture_stream);
                }
                writer_aec_timing.analyze_render(&mut dsp, &mut last_render);
                let process_ns = monotonic_ns();
                let aec = writer_aec_timing.snapshot_for_capture(process_ns, f, last_render);
                if f.capture_timestamp_valid && process_ns >= f.capture_ts_ns {
                    writer_capture_diagnostics
                        .observe_encoder_pop_age(process_ns - f.capture_ts_ns);
                }
                let applied_delay_ms = dsp.capture_with_stream_delay(
                    &mut f.samples,
                    aec.recommended_delay_ms,
                    aec.timing_complete,
                    aec.playback_timing_epoch,
                );
                if !dsp.aec_active() {
                    writer_aec_timing.set_render_enabled(false);
                }
                drop(dsp);
                writer_aec_timing.note_applied_delay(applied_delay_ms);
                if writer_capture_diagnostics.signal_windows_enabled() {
                    writer_capture_diagnostics.post_dsp.record(&f.samples);
                }
                let input = *writer_input.lock().unwrap();
                let detector_peak = peak(&f.samples);
                if !writer_capture_diagnostics
                    .is_active_stream(f.capture_generation, f.capture_open_attempt)
                {
                    writer_capture_diagnostics.note_stale_generation_frame();
                    continue;
                }
                noise_gate.process(&mut f.samples, input.noise_gate_threshold);
                input.apply_gain(&mut f.samples);
                if writer_capture_diagnostics.signal_windows_enabled() {
                    writer_capture_diagnostics.post_gain.record(&f.samples);
                }
                if capture_callback_is_stale(f.capture_callback_ts_ns, monotonic_ns()) {
                    recover_stale_capture_edge(
                        &writer_ring,
                        &mut pacer,
                        &writer_capture_diagnostics,
                        &writer_monitor_state,
                        &writer_monitor_playback,
                    );
                    continue;
                }
                let output_peak = peak(&f.samples);
                if !capture_frame_authorized(
                    f.encoder_epoch,
                    active_encoder_epoch,
                    writer_privacy.requested(),
                ) {
                    continue;
                }
                if monitor_enabled {
                    for (index, sample) in f.samples.iter().copied().enumerate() {
                        monitor_stereo[index * 2] = sample;
                        monitor_stereo[index * 2 + 1] = sample;
                    }
                    writer_monitor_playback
                        .lock()
                        .unwrap()
                        .push(&monitor_stereo);
                }
                if let Some((window_output_peak, window_detector_peak)) =
                    level_cadence.observe(Instant::now(), output_peak, detector_peak)
                {
                    writer_telemetry.publish_local(
                        window_output_peak,
                        window_detector_peak >= input.vad_threshold,
                    );
                    if dropped != last_dropped {
                        eprintln!("pc-capture: dropped {dropped} audio frames (backpressure)");
                        last_dropped = dropped;
                    }
                }
                if capture_callback_is_stale(f.capture_callback_ts_ns, monotonic_ns()) {
                    recover_stale_capture_edge(
                        &writer_ring,
                        &mut pacer,
                        &writer_capture_diagnostics,
                        &writer_monitor_state,
                        &writer_monitor_playback,
                    );
                    continue;
                }
                if !transmit_enabled {
                    continue;
                }
                let Some((encoder, writer_rtc)) = &mut voice else {
                    continue;
                };
                let policy = writer_rtc.encoder_policy_snapshot();
                if policy.generation != applied_encoder_policy_generation {
                    if let Err(error) =
                        encoder.set_network_conditions(policy.packet_loss_percent, policy.bitrate)
                    {
                        writer_counters.opus_errors.fetch_add(1, Ordering::Relaxed);
                        eprintln!(
                            "pc-capture: opus network policy failed loss={} bitrate={}: {error}",
                            policy.packet_loss_percent, policy.bitrate
                        );
                        return;
                    }
                    applied_encoder_policy_generation = policy.generation;
                }
                if capture_callback_is_stale(f.capture_callback_ts_ns, monotonic_ns()) {
                    recover_stale_capture_edge(
                        &writer_ring,
                        &mut pacer,
                        &writer_capture_diagnostics,
                        &writer_monitor_state,
                        &writer_monitor_playback,
                    );
                    continue;
                }
                let skipped_before_current = media_timeline.skipped_before(
                    pacer_key,
                    capture_sequence,
                    f.capture_ts_ns,
                    f.capture_timestamp_valid,
                );
                if skipped_before_current > 0 {
                    writer_counters
                        .capture_media_gap_frames
                        .fetch_add(skipped_before_current, Ordering::Relaxed);
                }
                if skipped_before_current > MAX_CONCEAL_FRAMES as u64 {
                    if !encoder_history_is_reset {
                        if let Err(error) = encoder.reset_encoder() {
                            writer_counters.opus_errors.fetch_add(1, Ordering::Relaxed);
                            eprintln!(
                                "pc-capture: Opus encoder discontinuity reset failed after \
                                 {skipped_before_current} skipped capture frames: {error}"
                            );
                            return;
                        }
                        writer_counters
                            .opus_discontinuity_resets
                            .fetch_add(1, Ordering::Relaxed);
                    }
                } else {
                    // Keep Opus/FEC/DRED history chronological across a bounded local capture
                    // gap. These placeholder packets intentionally never reach RTP; the next
                    // packet's media-sequence gap lets the receiver recover their silent time.
                    if skipped_before_current > 0 {
                        writer_counters
                            .opus_gap_placeholders
                            .fetch_add(skipped_before_current, Ordering::Relaxed);
                    }
                    for _ in 0..skipped_before_current {
                        if encoder.encode(&silence_frame).is_empty() {
                            writer_counters.opus_errors.fetch_add(1, Ordering::Relaxed);
                            eprintln!(
                                "pc-capture: Opus encoder produced no placeholder packet for a \
                                 skipped capture frame"
                            );
                            return;
                        }
                    }
                }
                let pkt = encoder.encode(&f.samples);
                if !pkt.is_empty() {
                    encoder_history_is_reset = false;
                    if !writer_transmit_enabled.load(Ordering::Acquire)
                        || !capture_frame_authorized(
                            f.encoder_epoch,
                            active_encoder_epoch,
                            writer_privacy.requested(),
                        )
                    {
                        continue;
                    }
                    if capture_callback_is_stale(f.capture_callback_ts_ns, monotonic_ns()) {
                        if let Err(error) = encoder.reset_encoder() {
                            writer_counters.opus_errors.fetch_add(1, Ordering::Relaxed);
                            eprintln!("pc-capture: Opus encoder stale-frame reset failed: {error}");
                            return;
                        }
                        writer_counters
                            .opus_discontinuity_resets
                            .fetch_add(1, Ordering::Relaxed);
                        encoder_history_is_reset = true;
                        recover_stale_capture_edge(
                            &writer_ring,
                            &mut pacer,
                            &writer_capture_diagnostics,
                            &writer_monitor_state,
                            &writer_monitor_playback,
                        );
                        continue;
                    }
                    writer_counters.opus_encoded.fetch_add(1, Ordering::Relaxed);
                    writer_rtc.send_opus_with_media_gap(
                        &pkt,
                        active_encoder_epoch,
                        skipped_before_current,
                    );
                    media_timeline.note_sent(
                        capture_sequence,
                        f.capture_ts_ns,
                        f.capture_timestamp_valid,
                    );
                } else {
                    writer_counters.opus_empty.fetch_add(1, Ordering::Relaxed);
                    eprintln!("pc-capture: Opus encoder produced no packet for a valid frame");
                    return;
                }
            } else {
                std::thread::sleep(Duration::from_millis(5));
            }
        }
    });

    let game_state = Arc::new(GameState::new());
    enum DecoderOp {
        Reset { peer_id: String, generation: u32 },
        Remove { peer_id: String },
    }
    let (dec_op_tx, dec_op_rx) = std::sync::mpsc::channel::<DecoderOp>();

    let drain_stop = rtc_stop.clone();
    let drain_playback = playback.clone();
    let drain_monitor_playback = monitor_playback.clone();
    let drain_monitor_state = monitor_state.clone();
    let drain_gs = game_state.clone();
    let drain_playback_lifecycle = playback_lifecycle.clone();
    let drain_out_selected = out_selected.clone();
    let drain_out_override = out_override.clone();
    let drain_hfp_transition = hfp_transition.clone();
    let drain_out_spawn = out_spawn_ns.clone();
    let drain_playback_supervision = playback_supervision.clone();
    let drain_telemetry = telemetry.clone();
    let drain_counters = counters.clone();
    #[cfg(windows)]
    let drain_obs = obs_recording.shared.clone();
    let drain_handle = spawn_rtc(
        "decoder-mixer",
        &session_supervisor,
        rtc.clone(),
        move |drain_rtc| {
            let mut decoders: HashMap<String, OpusCodec> = HashMap::new();
            let mut last_seq: HashMap<String, u16> = HashMap::new();
            let mut encoded: HashMap<String, EncodedPacketBuffer> = HashMap::new();
            let mut encoded_scan: Vec<String> = Vec::new();
            let mut encoded_scan_work: Vec<String> = Vec::new();
            let mut generations: HashMap<String, u32> = HashMap::new();
            let mut mixer = Mixer::new();
            #[cfg(windows)]
            mixer.set_recording_bridge(drain_obs.clone());
            let mut peer_levels = PeerLevelCadence::new(Instant::now());

            // The encoded buffer owns network jitter adaptation. Keep only a one-frame decoded
            // staging queue so the two layers do not double the configured playout delay.
            let mut jitter = PeerJitter::with_staging_limits(1, 8);
            let mut stereo = [0f32; crate::codec::FRAME_SIZE * 2];

            let frame_dur = Duration::from_millis(20);
            let mut next_tick = Instant::now();
            while !drain_stop.load(Ordering::Relaxed) {
                while let Ok(op) = dec_op_rx.try_recv() {
                    let (id, generation) = match op {
                        DecoderOp::Reset {
                            peer_id,
                            generation,
                        } => (peer_id, Some(generation)),
                        DecoderOp::Remove { peer_id } => (peer_id, None),
                    };
                    decoders.remove(&id);
                    encoded.remove(&id);
                    encoded_scan.retain(|scheduled| scheduled != &id);
                    jitter.remove(&id);
                    last_seq.remove(&id);
                    peer_levels.remove(&id);
                    mixer.reset_peer(&id);
                    if let Some(generation) = generation {
                        generations.insert(id, generation);
                    } else {
                        generations.remove(&id);
                    }
                }

                let drain_started = Instant::now();
                let mut drained = 0;
                while let Some(packet) = drain_rtc.recv() {
                    let peer = packet.peer_id;
                    if generations.get(&peer).copied() != Some(packet.generation) {
                        decoders.remove(&peer);
                        encoded.remove(&peer);
                        encoded_scan.retain(|scheduled| scheduled != &peer);
                        jitter.remove(&peer);
                        last_seq.remove(&peer);
                        peer_levels.remove(&peer);
                        mixer.reset_peer(&peer);
                        generations.insert(peer.clone(), packet.generation);
                    }
                    let media = drain_rtc.media_receive_counters();
                    encoded
                        .entry(peer.clone())
                        .or_insert_with(|| EncodedPacketBuffer::new(peer.clone(), media))
                        .insert(EncodedRtpPacket {
                            sequence: packet.sequence,
                            timestamp: packet.timestamp,
                            arrival: packet.arrival,
                            payload: packet.payload,
                        });
                    if !encoded_scan.iter().any(|scheduled| scheduled == &peer) {
                        encoded_scan.push(peer);
                    }
                    drained += 1;
                    if drained >= 256 || drain_started.elapsed() >= RECEIVE_INGRESS_DRAIN_BUDGET {
                        break;
                    }
                }

                let now = Instant::now();
                std::mem::swap(&mut encoded_scan_work, &mut encoded_scan);
                for peer in encoded_scan_work.drain(..) {
                    let packet = encoded
                        .get_mut(&peer)
                        .and_then(|buffer| buffer.pop_ready(now));
                    // Settle primed/underrun state once after the final packet, then leave empty
                    // historical peers out of the 200 Hz scan until new ingress schedules them.
                    let keep_scanning = packet.is_some()
                        || encoded.get(&peer).is_some_and(|buffer| !buffer.is_idle());
                    let Some(packet) = packet else {
                        if keep_scanning {
                            encoded_scan.push(peer);
                        }
                        continue;
                    };
                    if packet.reset_decoder {
                        if let Err(error) = reset_decoded_peer_timeline(
                            &mut decoders,
                            &mut last_seq,
                            &mut jitter,
                            &peer,
                        ) {
                            drain_counters.decode_errors.fetch_add(1, Ordering::Relaxed);
                            eprintln!("pc-capture: opus decoder reset failed peer={peer}: {error}");
                            return;
                        }
                    }
                    if !decoders.contains_key(&peer) {
                        match OpusCodec::new() {
                            Ok(codec) => {
                                decoders.insert(peer.clone(), codec);
                            }
                            Err(error) => {
                                drain_counters.decode_errors.fetch_add(1, Ordering::Relaxed);
                                eprintln!(
                                    "pc-capture: opus decoder init failed peer={peer}: {error}"
                                );
                                return;
                            }
                        }
                    }
                    let last = last_seq.get(&peer).copied();
                    let batch = encoded.get_mut(&peer).unwrap().decode_playout(
                        decoders.get_mut(&peer).unwrap(),
                        last,
                        &packet,
                        now,
                    );
                    drain_counters
                        .decode_packets
                        .fetch_add(batch.packets, Ordering::Relaxed);
                    if batch.frames.is_empty() {
                        drain_counters.decode_empty.fetch_add(1, Ordering::Relaxed);
                    } else {
                        drain_counters
                            .decode_frames
                            .fetch_add(batch.frames.len() as u64, Ordering::Relaxed);
                    }
                    for f in &batch.frames {
                        peer_levels.observe(&peer, peak(f));
                    }
                    jitter.push_batch(&peer, batch.frames, batch.recovered_frames);
                    if let Some(sequence) = batch.last_sequence {
                        last_seq.insert(peer.clone(), sequence);
                    }
                    if keep_scanning {
                        encoded_scan.push(peer);
                    }
                }
                if let Some(levels) = peer_levels.take_due(Instant::now()) {
                    drain_telemetry.publish_peers(levels);
                }
                let needs_idle_mix = mixer.needs_idle_mix();
                #[cfg(windows)]
                let recording_active = drain_obs.active();
                #[cfg(not(windows))]
                let recording_active = false;
                if jitter.is_idle() && !needs_idle_mix && !recording_active {
                    drain_counters
                        .jitter_idle_ticks
                        .fetch_add(1, Ordering::Relaxed);
                    std::thread::sleep(Duration::from_millis(5));
                    next_tick = Instant::now();
                    continue;
                }

                let round = jitter.playout_round();
                if !round.is_empty() || needs_idle_mix || recording_active {
                    #[cfg(windows)]
                    let recording_timestamp = if recording_active {
                        crate::obs_recording::qpc_ns()
                    } else {
                        0
                    };
                    drain_counters.mix_rounds.fetch_add(1, Ordering::Relaxed);
                    drain_counters
                        .mixed_peer_frames
                        .fetch_add(round.len() as u64, Ordering::Relaxed);
                    mixer.mix_with_measurement(
                        round.iter().map(|(peer, samples, concealed)| {
                            (peer.as_str(), samples.as_slice(), !*concealed)
                        }),
                        &drain_gs,
                        &mut stereo,
                    );
                    drain_counters.record_mix_control(mixer.control_snapshot());
                    drain_counters.record_mix(&stereo);

                    ensure_playback(
                        &drain_playback_lifecycle,
                        &drain_out_selected,
                        &drain_out_override,
                        &drain_hfp_transition,
                        &drain_playback,
                        &drain_monitor_playback,
                        &drain_monitor_state,
                        &drain_out_spawn,
                        &drain_counters,
                        &drain_playback_supervision,
                    );
                    if !drain_hfp_transition.lock().unwrap().pending
                        && enqueue_audio_out(&drain_playback, &stereo)
                    {
                        drain_counters
                            .playback_queued_pairs
                            .fetch_add((stereo.len() / 2) as u64, Ordering::Relaxed);
                    }
                    #[cfg(windows)]
                    if recording_active {
                        mixer.publish_recording(&drain_gs, &stereo, true, recording_timestamp);
                    }
                }

                next_tick += frame_dur;
                let now = Instant::now();
                if next_tick > now {
                    std::thread::sleep(next_tick - now);
                } else {
                    next_tick = now;
                }
            }
        },
    );

    let signal_conn = conn.clone();
    let signal_handle = (!local_only).then(|| {
        spawn_critical_worker("signaling-writer", session_supervisor.clone(), move || {
            while let Ok(sig) = local_signal_rx.recv() {
                let json = match sig {
                    LocalSignal::Sdp {
                        peer_id,
                        generation,
                        sdp_type,
                        sdp,
                    } => local_sdp_json(&peer_id, generation, &sdp_type, &sdp),
                    LocalSignal::Candidate {
                        peer_id,
                        generation,
                        candidate,
                    } => local_candidate_json(&peer_id, generation, &candidate),
                    LocalSignal::PeerState {
                        peer_id,
                        generation,
                        state,
                    } => peer_state_json(&peer_id, generation, &state),
                };
                if write_frame(&signal_conn, &encode_control(&json)).is_err() {
                    break;
                }
            }
        })
    });

    let mut qualified_hfp_route = false;
    let mut hfp_route_cache = HfpRouteCache::default();
    'control: loop {
        let frame = match read_frame_checked(&mut reader) {
            Ok(f) => f,
            Err(error) => {
                eprintln!("pc-capture: control channel ended: {error}");
                break;
            }
        };
        match frame {
            Frame::AudioOut(frame) => {
                ensure_playback(
                    &playback_lifecycle,
                    &out_selected,
                    &out_override,
                    &hfp_transition,
                    &playback,
                    &monitor_playback,
                    &monitor_state,
                    &out_spawn_ns,
                    &counters,
                    &playback_supervision,
                );
                if hfp_transition.lock().unwrap().pending {
                    continue 'control;
                }
                if enqueue_audio_out(&playback, &frame.samples) {
                    counters
                        .playback_queued_pairs
                        .fetch_add((frame.samples.len() / 2) as u64, Ordering::Relaxed);
                }
            }
            Frame::Control(text) => {
                let op = match parse_inbound(&text) {
                    Ok(op) => op,
                    Err(_) => continue,
                };
                if local_only
                    && !matches!(
                        op,
                        InboundOp::Start
                            | InboundOp::Warm
                            | InboundOp::Stop
                            | InboundOp::Ping
                            | InboundOp::SelectDevice { .. }
                            | InboundOp::SelectOutputDevice { .. }
                            | InboundOp::ConfigureAudioRoute { .. }
                            | InboundOp::SetDsp { .. }
                            | InboundOp::SetDiagnostics { .. }
                            | InboundOp::SetMonitor { .. }
                            | InboundOp::SetInput { .. }
                            | InboundOp::SetSynthetic { .. }
                    )
                {
                    let error = error_json("local-only", "Voice commands require a voice session");
                    if write_frame(&conn, &encode_control(&error)).is_err() {
                        break 'control;
                    }
                    continue;
                }
                match op {
                    InboundOp::PrivateRadio { active, receivers } => {
                        let scope = proto::PrivateRadioScope::new(active, receivers);
                        if scope != private_radio_scope {
                            if let Err(error) = apply_private_radio_scope(
                                &capture_transmit_enabled,
                                &encoder_privacy,
                                &ring_consumer,
                                |epoch| {
                                    rtc.as_ref().is_some_and(|rtc| {
                                        rtc.set_private_radio(scope.active, &scope.receivers, epoch)
                                    })
                                },
                            ) {
                                eprintln!(
                                    "pc-capture: critical media failure: private radio boundary: {error}"
                                );
                                break 'control;
                            }
                            private_radio_scope = scope;
                        }
                    }
                    InboundOp::SelectDevice { id } => {
                        hfp_route_cache.clear();
                        if let Err(error) = producer.select_device(id) {
                            eprintln!(
                                "pc-capture: critical media failure: capture device switch: {error}"
                            );
                            break 'control;
                        }
                    }
                    InboundOp::SelectOutputDevice { id } => {
                        let requested_output = id.clone();
                        let replacement = match stop_playback_bounded(
                            &playback_lifecycle,
                            &out_progress,
                            PLAYBACK_STOP_TIMEOUT,
                        ) {
                            Ok(replacement) => replacement,
                            Err(error) => {
                                eprintln!(
                                    "pc-capture: critical media failure: playback device switch: {error}"
                                );
                                break 'control;
                            }
                        };
                        *out_selected.lock().unwrap() = Some(id);
                        *out_override.lock().unwrap() = None;
                        hfp_transition.lock().unwrap().cancel();
                        hfp_route_cache.clear();
                        qualified_hfp_route = false;
                        monitor_state.reset_playout(|| {
                            monitor_playback.lock().unwrap().discard_all();
                        });
                        out_spawn_ns.store(0, Ordering::Release);
                        playback.lock().unwrap().discard_all();
                        send_media_state(
                            &playback_supervision.media_events,
                            MediaStateEvent {
                                direction: "playback".to_string(),
                                state: "command-accepted".to_string(),
                                action: "select-output-device".to_string(),
                                requested_default: requested_output.is_empty(),
                                requested_device: requested_output,
                                changed: true,
                                running: false,
                                ..Default::default()
                            },
                        );
                        if !playback_lifecycle
                            .lock()
                            .unwrap()
                            .complete_replacement(replacement)
                        {
                            break 'control;
                        }
                        ensure_playback(
                            &playback_lifecycle,
                            &out_selected,
                            &out_override,
                            &hfp_transition,
                            &playback,
                            &monitor_playback,
                            &monitor_state,
                            &out_spawn_ns,
                            &counters,
                            &playback_supervision,
                        );
                    }
                    InboundOp::ConfigureAudioRoute {
                        input_id,
                        output_id,
                        capture_mode,
                        synthetic,
                    } => {
                        let capture_active =
                            capture_mode != CaptureMode::Stopped || monitor_state.enabled();
                        if capture_mode != CaptureMode::Transmit {
                            if let Err(error) = close_capture_privacy(
                                &capture_transmit_enabled,
                                &encoder_privacy,
                                &ring_consumer,
                            ) {
                                eprintln!(
                                    "pc-capture: critical media failure: capture privacy boundary: {error}"
                                );
                                break 'control;
                            }
                        }
                        let requested_output = output_id.clone();
                        let desired_input = if input_id.is_empty() {
                            None
                        } else {
                            Some(input_id.clone())
                        };
                        let request = HfpRouteRequest {
                            input_id: input_id.clone(),
                            output_id: output_id.clone(),
                            synthetic,
                            capture_active,
                        };
                        let capture_route_live = !capture_active
                            || (producer.lifecycle.selected == desired_input
                                && producer.lifecycle.synthetic == synthetic
                                && producer.lifecycle.running
                                && producer
                                    .handle
                                    .as_ref()
                                    .is_some_and(|handle| !handle.is_finished()));
                        let playback_route_live =
                            playback_lifecycle.lock().unwrap().worker_running()
                                && out_selected.lock().unwrap().as_deref().unwrap_or_default()
                                    == output_id;
                        let hfp_plan = if capture_route_live && playback_route_live {
                            hfp_route_cache.lookup(&request)
                        } else {
                            None
                        }
                        .unwrap_or_else(|| {
                            let start = Instant::now();
                            eprintln!("pc-capture: startup stage=route-plan capture={capture_mode:?} synthetic={synthetic}");
                            let plan = plan_hfp_audio_route(
                                &input_id,
                                &output_id,
                                synthetic,
                                capture_active,
                            );
                            eprintln!(
                                "pc-capture: startup stage=route-planned hfp={} elapsedMs={}",
                                plan.is_some(),
                                start.elapsed().as_millis()
                            );
                            hfp_route_cache.store(request, plan.clone());
                            plan
                        });

                        if let Some(plan) = hfp_plan {
                            let same_qualified_route = qualified_hfp_route
                                && capture_route_live
                                && playback_route_live
                                && !producer.lifecycle.synthetic
                                && !synthetic
                                && out_override.lock().unwrap().as_deref()
                                    == Some(plan.playback_override.as_str());
                            if same_qualified_route {
                                if let Err(error) = producer
                                    .configure_source(input_id, synthetic)
                                    .and_then(|()| {
                                        apply_capture_mode(
                                            capture_mode,
                                            &mut producer,
                                            &mut capture_warm_enabled,
                                            &capture_transmit_enabled,
                                            monitor_state.enabled(),
                                            &encoder_privacy,
                                            &ring_consumer,
                                        )
                                    })
                                {
                                    eprintln!(
                                        "pc-capture: critical media failure: HFP capture mode: {error}"
                                    );
                                    break 'control;
                                }
                                send_media_state(
                                    &playback_supervision.media_events,
                                    MediaStateEvent {
                                        direction: "playback".to_string(),
                                        state: "command-accepted".to_string(),
                                        action: "configure-audio-route".to_string(),
                                        requested_default: requested_output.is_empty(),
                                        requested_device: requested_output,
                                        changed: false,
                                        running: playback_lifecycle
                                            .lock()
                                            .unwrap()
                                            .worker_present(),
                                        ..Default::default()
                                    },
                                );
                                continue 'control;
                            }
                            let transition_generation = hfp_transition.lock().unwrap().begin();
                            let playback_replacement = match stop_playback_bounded(
                                &playback_lifecycle,
                                &out_progress,
                                PLAYBACK_STOP_TIMEOUT,
                            ) {
                                Ok(replacement) => replacement,
                                Err(error) => {
                                    eprintln!(
                                        "pc-capture: critical media failure: HFP playback stop: {error}"
                                    );
                                    break 'control;
                                }
                            };
                            aec_timing.reset_playback_path();
                            *out_selected.lock().unwrap() = Some(output_id);
                            *out_override.lock().unwrap() = Some(plan.playback_override);
                            monitor_state.reset_playout(|| {
                                monitor_playback.lock().unwrap().discard_all();
                            });
                            out_spawn_ns.store(0, Ordering::Release);
                            playback.lock().unwrap().discard_all();

                            if let Err(error) = producer.configure_source(input_id, synthetic) {
                                eprintln!(
                                    "pc-capture: critical media failure: HFP capture source: {error}"
                                );
                                break 'control;
                            }
                            if let Err(error) = apply_capture_mode(
                                capture_mode,
                                &mut producer,
                                &mut capture_warm_enabled,
                                &capture_transmit_enabled,
                                monitor_state.enabled(),
                                &encoder_privacy,
                                &ring_consumer,
                            ) {
                                eprintln!(
                                    "pc-capture: critical media failure: HFP capture mode: {error}"
                                );
                                break 'control;
                            }
                            qualified_hfp_route = true;
                            send_media_state(
                                &playback_supervision.media_events,
                                MediaStateEvent {
                                    direction: "playback".to_string(),
                                    state: "command-accepted".to_string(),
                                    action: "configure-audio-route".to_string(),
                                    requested_default: requested_output.is_empty(),
                                    requested_device: requested_output,
                                    changed: true,
                                    running: false,
                                    ..Default::default()
                                },
                            );

                            let capture_generation = media_diagnostics.capture.current_generation();
                            let resume_transition = hfp_transition.clone();
                            let resume_capture_diagnostics = media_diagnostics.capture.clone();
                            let resume_session_stopping = session_stopping.clone();
                            let resume_playback_lifecycle = playback_lifecycle.clone();
                            let resume_out_selected = out_selected.clone();
                            let resume_out_override = out_override.clone();
                            let resume_playback = playback.clone();
                            let resume_monitor_playback = monitor_playback.clone();
                            let resume_monitor_state = monitor_state.clone();
                            let resume_out_spawn = out_spawn_ns.clone();
                            let resume_counters = counters.clone();
                            let resume_supervision = playback_supervision.clone();
                            std::thread::spawn(move || {
                                let deadline = Instant::now() + HFP_CAPTURE_CALLBACK_TIMEOUT;
                                loop {
                                    let current_generation =
                                        resume_transition.lock().unwrap().generation;
                                    let first_callback_seen = resume_capture_diagnostics
                                        .first_callback_seen_for_generation(capture_generation);
                                    match hfp_resume_decision(
                                        current_generation,
                                        transition_generation,
                                        first_callback_seen,
                                        Instant::now(),
                                        deadline,
                                    ) {
                                        HfpResumeDecision::Pending => {
                                            std::thread::sleep(HFP_CAPTURE_CALLBACK_POLL_INTERVAL);
                                        }
                                        HfpResumeDecision::Stale => break,
                                        HfpResumeDecision::FirstCallback
                                        | HfpResumeDecision::Timeout => {
                                            if resume_session_stopping.load(Ordering::Acquire) {
                                                break;
                                            }
                                            let mut transition = resume_transition.lock().unwrap();
                                            if !transition.complete(transition_generation) {
                                                break;
                                            }
                                            resume_playback.lock().unwrap().discard_all();
                                            resume_monitor_playback.lock().unwrap().discard_all();
                                            if !resume_playback_lifecycle
                                                .lock()
                                                .unwrap()
                                                .complete_replacement(playback_replacement)
                                            {
                                                break;
                                            }
                                            drop(transition);
                                            ensure_playback(
                                                &resume_playback_lifecycle,
                                                &resume_out_selected,
                                                &resume_out_override,
                                                &resume_transition,
                                                &resume_playback,
                                                &resume_monitor_playback,
                                                &resume_monitor_state,
                                                &resume_out_spawn,
                                                &resume_counters,
                                                &resume_supervision,
                                            );
                                            break;
                                        }
                                    }
                                }
                            });
                        } else {
                            if qualified_hfp_route {
                                let release_generation = hfp_transition.lock().unwrap().begin();
                                let playback_replacement = match stop_playback_bounded(
                                    &playback_lifecycle,
                                    &out_progress,
                                    PLAYBACK_STOP_TIMEOUT,
                                ) {
                                    Ok(replacement) => replacement,
                                    Err(error) => {
                                        eprintln!(
                                            "pc-capture: critical media failure: HFP playback release: {error}"
                                        );
                                        break 'control;
                                    }
                                };
                                let capture_result = if stop_capture_before_clearing_override(
                                    qualified_hfp_route,
                                    capture_mode,
                                ) {
                                    apply_capture_mode(
                                        capture_mode,
                                        &mut producer,
                                        &mut capture_warm_enabled,
                                        &capture_transmit_enabled,
                                        monitor_state.enabled(),
                                        &encoder_privacy,
                                        &ring_consumer,
                                    )
                                    .and_then(|()| producer.configure_source(input_id, synthetic))
                                } else {
                                    producer
                                        .configure_source(input_id, synthetic)
                                        .and_then(|()| {
                                            apply_capture_mode(
                                                capture_mode,
                                                &mut producer,
                                                &mut capture_warm_enabled,
                                                &capture_transmit_enabled,
                                                monitor_state.enabled(),
                                                &encoder_privacy,
                                                &ring_consumer,
                                            )
                                        })
                                };
                                if let Err(error) = capture_result {
                                    eprintln!(
                                        "pc-capture: critical media failure: HFP capture release: {error}"
                                    );
                                    break 'control;
                                }
                                *out_selected.lock().unwrap() = Some(output_id);
                                *out_override.lock().unwrap() = None;
                                qualified_hfp_route = false;
                                monitor_state.reset_playout(|| {
                                    monitor_playback.lock().unwrap().discard_all();
                                });
                                out_spawn_ns.store(0, Ordering::Release);
                                playback.lock().unwrap().discard_all();
                                send_media_state(
                                    &playback_supervision.media_events,
                                    MediaStateEvent {
                                        direction: "playback".to_string(),
                                        state: "command-accepted".to_string(),
                                        action: "configure-audio-route".to_string(),
                                        requested_default: requested_output.is_empty(),
                                        requested_device: requested_output,
                                        changed: true,
                                        running: false,
                                        ..Default::default()
                                    },
                                );
                                if !hfp_transition.lock().unwrap().complete(release_generation) {
                                    break 'control;
                                }
                                if !playback_lifecycle
                                    .lock()
                                    .unwrap()
                                    .complete_replacement(playback_replacement)
                                {
                                    break 'control;
                                }
                                ensure_playback(
                                    &playback_lifecycle,
                                    &out_selected,
                                    &out_override,
                                    &hfp_transition,
                                    &playback,
                                    &monitor_playback,
                                    &monitor_state,
                                    &out_spawn_ns,
                                    &counters,
                                    &playback_supervision,
                                );
                            } else {
                                hfp_transition.lock().unwrap().cancel();
                                let selected = out_selected.lock().unwrap().clone();
                                let playback_override = out_override.lock().unwrap().clone();
                                let output_worker_missing = playback_lifecycle
                                    .lock()
                                    .unwrap()
                                    .worker_missing_or_finished();
                                let output_changed = output_worker_missing
                                    || playback_request_changed(
                                        &selected,
                                        &output_id,
                                        &playback_override,
                                    );
                                if output_changed {
                                    let playback_replacement = match stop_playback_bounded(
                                        &playback_lifecycle,
                                        &out_progress,
                                        PLAYBACK_STOP_TIMEOUT,
                                    ) {
                                        Ok(replacement) => replacement,
                                        Err(error) => {
                                            eprintln!(
                                                "pc-capture: critical media failure: playback route switch: {error}"
                                            );
                                            break 'control;
                                        }
                                    };
                                    *out_selected.lock().unwrap() = Some(output_id);
                                    *out_override.lock().unwrap() = None;
                                    monitor_state.reset_playout(|| {
                                        monitor_playback.lock().unwrap().discard_all();
                                    });
                                    out_spawn_ns.store(0, Ordering::Release);
                                    playback.lock().unwrap().discard_all();
                                    send_media_state(
                                        &playback_supervision.media_events,
                                        MediaStateEvent {
                                            direction: "playback".to_string(),
                                            state: "command-accepted".to_string(),
                                            action: "configure-audio-route".to_string(),
                                            requested_default: requested_output.is_empty(),
                                            requested_device: requested_output,
                                            changed: true,
                                            running: false,
                                            ..Default::default()
                                        },
                                    );
                                    if !playback_lifecycle
                                        .lock()
                                        .unwrap()
                                        .complete_replacement(playback_replacement)
                                    {
                                        break 'control;
                                    }
                                    ensure_playback(
                                        &playback_lifecycle,
                                        &out_selected,
                                        &out_override,
                                        &hfp_transition,
                                        &playback,
                                        &monitor_playback,
                                        &monitor_state,
                                        &out_spawn_ns,
                                        &counters,
                                        &playback_supervision,
                                    );
                                } else {
                                    send_media_state(
                                        &playback_supervision.media_events,
                                        MediaStateEvent {
                                            direction: "playback".to_string(),
                                            state: "command-accepted".to_string(),
                                            action: "configure-audio-route".to_string(),
                                            requested_default: requested_output.is_empty(),
                                            requested_device: requested_output,
                                            changed: false,
                                            running: true,
                                            ..Default::default()
                                        },
                                    );
                                }
                                if let Err(error) = producer
                                    .configure_source(input_id, synthetic)
                                    .and_then(|()| {
                                        apply_capture_mode(
                                            capture_mode,
                                            &mut producer,
                                            &mut capture_warm_enabled,
                                            &capture_transmit_enabled,
                                            monitor_state.enabled(),
                                            &encoder_privacy,
                                            &ring_consumer,
                                        )
                                    })
                                {
                                    eprintln!(
                                        "pc-capture: critical media failure: capture route switch: {error}"
                                    );
                                    break 'control;
                                }
                            }
                        }
                    }
                    InboundOp::Start => {
                        if let Err(error) = apply_capture_mode(
                            CaptureMode::Transmit,
                            &mut producer,
                            &mut capture_warm_enabled,
                            &capture_transmit_enabled,
                            monitor_state.enabled(),
                            &encoder_privacy,
                            &ring_consumer,
                        ) {
                            eprintln!("pc-capture: critical media failure: capture start: {error}");
                            break 'control;
                        }
                    }
                    InboundOp::Warm => {
                        if let Err(error) = apply_capture_mode(
                            CaptureMode::Warm,
                            &mut producer,
                            &mut capture_warm_enabled,
                            &capture_transmit_enabled,
                            monitor_state.enabled(),
                            &encoder_privacy,
                            &ring_consumer,
                        ) {
                            eprintln!("pc-capture: critical media failure: capture warm: {error}");
                            break 'control;
                        }
                    }
                    InboundOp::Stop => {
                        if let Err(error) = apply_capture_mode(
                            CaptureMode::Stopped,
                            &mut producer,
                            &mut capture_warm_enabled,
                            &capture_transmit_enabled,
                            monitor_state.enabled(),
                            &encoder_privacy,
                            &ring_consumer,
                        ) {
                            eprintln!("pc-capture: critical media failure: capture stop: {error}");
                            break 'control;
                        }
                    }
                    InboundOp::SetDsp {
                        aec,
                        agc,
                        ns,
                        ns_very_high,
                        hpf,
                    } => {
                        let mut dsp = dsp.lock().unwrap();
                        dsp.set(crate::dsp::DspConfig {
                            aec,
                            agc,
                            ns,
                            ns_very_high: ns && ns_very_high,
                            hpf,
                        });
                        aec_timing.set_render_enabled(dsp.aec_active());
                    }
                    InboundOp::SetDiagnostics { enabled } => {
                        media_diagnostics.set_enabled(enabled);
                    }
                    #[cfg(windows)]
                    InboundOp::SetObsCompatibility { enabled } => {
                        if let Err(error) = obs_window.set_enabled(enabled) {
                            let message = format!("OBS compatibility window: {error}");
                            if write_frame(
                                &conn,
                                &encode_control(&error_json("obs-window", &message)),
                            )
                            .is_err()
                            {
                                break 'control;
                            }
                        }
                    }
                    InboundOp::SetObsRecording { enabled, mode } => {
                        #[cfg(windows)]
                        if let Err(error) =
                            obs_recording.configure(enabled, mode, game_state.clone())
                        {
                            obs_recording
                                .shared
                                .status("error", format!("OBS recording bridge: {error}"));
                        }
                        #[cfg(not(windows))]
                        {
                            let _ = (enabled, mode);
                            if write_frame(
                                &conn,
                                &encode_control(&error_json(
                                    "obs-recording",
                                    "OBS recording requires native Windows x64",
                                )),
                            )
                            .is_err()
                            {
                                break 'control;
                            }
                        }
                    }
                    InboundOp::SetInput {
                        gain,
                        vad_threshold,
                        noise_gate_threshold,
                    } => {
                        *input.lock().unwrap() = InputConfig::sanitized_with_gate(
                            gain,
                            vad_threshold,
                            noise_gate_threshold,
                        );
                    }
                    InboundOp::SetSynthetic { enabled } => {
                        if let Err(error) = producer.set_synthetic(enabled) {
                            eprintln!(
                                "pc-capture: critical media failure: capture mode switch: {error}"
                            );
                            break 'control;
                        }
                    }
                    InboundOp::SetMonitor {
                        enabled,
                        delay_ms,
                        gain,
                    } => {
                        let bounded_delay_ms = delay_ms.min(MAX_MONITOR_DELAY_MS);
                        let delay_pairs =
                            bounded_delay_ms as usize * proto::SAMPLE_RATE as usize / 1000;
                        let bounded_gain = if gain.is_finite() {
                            gain.clamp(0.0, 2.0)
                        } else {
                            1.0
                        };
                        monitor_state.configure(enabled, delay_pairs, bounded_gain, || {
                            monitor_playback.lock().unwrap().discard_all()
                        });
                    }
                    InboundOp::Ping => {
                        if write_frame(&conn, &encode_control(&pong_json(now_ns()))).is_err() {
                            break 'control;
                        }
                    }
                    InboundOp::PeerAdd {
                        peer_id,
                        offerer,
                        relay_only,
                        generation,
                    } => {
                        let min_encoder_epoch = match encoder_privacy.request() {
                            Ok(epoch) => epoch,
                            Err(error) => {
                                eprintln!(
                                    "pc-capture: critical media failure: peer-add privacy boundary: {error}"
                                );
                                break 'control;
                            }
                        };
                        if dec_op_tx
                            .send(DecoderOp::Reset {
                                peer_id: peer_id.clone(),
                                generation,
                            })
                            .is_err()
                        {
                            eprintln!(
                                "pc-capture: critical media failure: decoder command channel closed"
                            );
                            break 'control;
                        }
                        if !rtc_scheduler.submit(RtcOp::AddPeer {
                            peer_id,
                            offerer,
                            relay_only,
                            generation,
                            min_encoder_epoch,
                        }) {
                            eprintln!(
                                "pc-capture: critical media failure: RTC scheduler rejected peer-add"
                            );
                            break 'control;
                        }
                        ensure_playback(
                            &playback_lifecycle,
                            &out_selected,
                            &out_override,
                            &hfp_transition,
                            &playback,
                            &monitor_playback,
                            &monitor_state,
                            &out_spawn_ns,
                            &counters,
                            &playback_supervision,
                        );
                    }
                    InboundOp::PeerRemove {
                        peer_id,
                        generation,
                    } => {
                        if !rtc_scheduler.submit(RtcOp::RemovePeer {
                            peer_id: peer_id.clone(),
                            generation,
                        }) {
                            eprintln!(
                                "pc-capture: critical media failure: RTC scheduler rejected peer-remove"
                            );
                            break 'control;
                        }
                        game_state.remove_peer(&peer_id);
                        if dec_op_tx.send(DecoderOp::Remove { peer_id }).is_err() {
                            eprintln!(
                                "pc-capture: critical media failure: decoder command channel closed"
                            );
                            break 'control;
                        }
                    }
                    InboundOp::SetRemoteSdp {
                        peer_id,
                        generation,
                        sdp_type,
                        sdp,
                    } => {
                        if !rtc_scheduler.submit(RtcOp::SetRemoteSdp {
                            peer_id,
                            generation,
                            sdp_type,
                            sdp,
                        }) {
                            eprintln!(
                                "pc-capture: critical media failure: RTC scheduler rejected remote SDP"
                            );
                            break 'control;
                        }
                    }
                    InboundOp::AddIceCandidate {
                        peer_id,
                        generation,
                        candidate,
                    } => {
                        if !rtc_scheduler.submit(RtcOp::AddIce {
                            peer_id,
                            generation,
                            candidate,
                        }) {
                            eprintln!(
                                "pc-capture: critical media failure: RTC scheduler candidate overflow"
                            );
                            break 'control;
                        }
                    }
                    InboundOp::RestartIce {
                        peer_id,
                        generation,
                        relay_only,
                        create_offer,
                    } => {
                        if !rtc_scheduler.submit(RtcOp::RestartIce {
                            peer_id,
                            generation,
                            relay_only,
                            create_offer,
                        }) {
                            eprintln!(
                                "pc-capture: critical media failure: RTC scheduler rejected ICE restart"
                            );
                            break 'control;
                        }
                    }
                    InboundOp::SetIceServers { servers } => {
                        if !rtc_scheduler.submit(RtcOp::SetIceServers { servers }) {
                            eprintln!(
                                "pc-capture: critical media failure: RTC scheduler rejected ICE servers"
                            );
                            break 'control;
                        }
                    }
                    InboundOp::GameState {
                        deaf,
                        master,
                        peers,
                    } => {
                        let local = LocalState { deafened: deaf };
                        let recording = peers
                            .iter()
                            .map(|p| {
                                (
                                    p.id.clone(),
                                    crate::gamestate::RecordingIdentity {
                                        id: p.recording_id,
                                        name: p.recording_name.clone(),
                                        group: p.recording_group,
                                    },
                                )
                            })
                            .collect();
                        let peer_states: Vec<(String, PeerState)> = peers
                            .into_iter()
                            .map(|p| {
                                (
                                    p.id,
                                    PeerState {
                                        gain: p.gain,
                                        pan: p.pan,
                                        mode: p.mode,
                                        muffled: p.muffled,
                                    },
                                )
                            })
                            .collect();
                        let nonzero_gain_peers = peer_states
                            .iter()
                            .filter(|(_, peer)| {
                                peer.gain.is_finite() && peer.gain.abs() > 0.000_001
                            })
                            .count();
                        let peer_count = peer_states.len();
                        game_state.apply_recording(local, master, peer_states, recording);
                        counters.record_game_state(deaf, master, peer_count, nonzero_gain_peers);
                    }
                    InboundOp::Hello { .. } => {}
                }
            }
            Frame::Audio(_) => {}
        }
    }

    // The control connection is the Wine-safe lifetime signal. Arm this only after its
    // terminal read/EOF so lobby/game transitions on the still-open connection do not
    // restart the helper. If audio or RTC teardown wedges, force the process down before
    // its cloned listener can remain as an orphaned LISTEN socket.
    let cleanup_deadline = if cfg.hard_exit_on_disconnect {
        Some(
            CleanupDeadline::arm(CONTROL_EOF_CLEANUP_DEADLINE, || {
                eprintln!(
                    "pc-capture: cleanup exceeded {}ms after control EOF; terminating fail-safe",
                    CONTROL_EOF_CLEANUP_DEADLINE.as_millis()
                );
                std::process::exit(0);
            })
            .unwrap_or_else(|error| {
                eprintln!(
                    "pc-capture: cannot arm control EOF cleanup fail-safe: {error}; terminating"
                );
                std::process::exit(1);
            }),
        )
    } else {
        None
    };

    session_stopping.store(true, Ordering::Release);
    if let Err(error) =
        close_capture_privacy(&capture_transmit_enabled, &encoder_privacy, &ring_consumer)
    {
        eprintln!("pc-capture: capture privacy teardown exceeded its bound: {error}");
    }
    if let Err(error) = producer.stop() {
        eprintln!("pc-capture: capture teardown exceeded its bound: {error}");
    }
    stop.store(true, Ordering::Relaxed);
    #[cfg(windows)]
    obs_recording.shutdown();
    #[cfg(windows)]
    if let Err(error) = obs_window.set_enabled(false) {
        eprintln!("pc-capture: OBS compatibility window cleanup failed: {error}");
    }
    if let Err(error) =
        stop_playback_bounded(&playback_lifecycle, &out_progress, PLAYBACK_STOP_TIMEOUT)
    {
        eprintln!("pc-capture: playback teardown exceeded its bound: {error}");
    }
    rtc_stop.store(true, Ordering::Relaxed);
    telemetry_stop.store(true, Ordering::Release);
    playback_watchdog_handle.join().ok();
    writer_handle.join().ok();
    if let Some(handle) = drain_handle {
        handle.join().ok();
    }
    telemetry_handle.join().ok();
    rtc_scheduler.close();
    if let Some(handle) = ctrl_handle {
        handle.join().ok();
    }
    drop(rtc);
    if let Some(handle) = signal_handle {
        handle.join().ok();
    }
    drop(critical_tx);
    critical_monitor_handle.join().ok();
    if let Some(deadline) = cleanup_deadline {
        deadline.complete();
    }
    Ok(())
}

pub fn serve(cfg: ServerConfig) -> std::io::Result<()> {
    if let Some(owner_pid) = cfg.owner_pid {
        crate::owner::spawn_owner_guard(owner_pid)?;
        eprintln!("pc-capture: owner guard active pid={owner_pid}");
    } else {
        eprintln!("pc-capture: owner guard omitted; control EOF fail-safe active");
    }
    let listener = bind_loopback()?;
    let port = listener.local_addr()?.port();
    write_handshake_file(&cfg.handshake_path, port, std::process::id())?;

    let connected = Arc::new(AtomicBool::new(false));
    let guard_connected = connected.clone();
    let guard_path = cfg.handshake_path.clone();
    std::thread::spawn(move || {
        std::thread::sleep(Duration::from_secs(15));
        if !guard_connected.load(Ordering::Relaxed) {
            let _ = std::fs::remove_file(&guard_path);
            std::process::exit(0);
        }
    });

    let (first, reader, local_only) = loop {
        eprintln!("pc-capture: startup stage=accept");
        let candidate = accept_single(&listener)?;
        if let Some((reader, local_only)) = authenticate_session(&candidate, &cfg)? {
            break (candidate, reader, local_only);
        }
    };
    connected.store(true, Ordering::Relaxed);

    let reject_listener = listener.try_clone()?;
    let _reject = std::thread::spawn(move || {
        while let Ok((mut extra, _)) = reject_listener.accept() {
            let _ = reject_extra_client(&mut extra);
        }
    });

    let result = run_authenticated_session(first, &cfg, reader, local_only);

    drop(listener);
    let _ = std::fs::remove_file(&cfg.handshake_path);
    result
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::proto::{encode_control, parse_inbound, read_frame, Frame};
    use std::io::BufReader;

    #[test]
    fn bind_is_loopback_with_ephemeral_port() {
        let l = bind_loopback().unwrap();
        let addr = l.local_addr().unwrap();
        assert!(addr.ip().is_loopback());
        assert_ne!(addr.port(), 0);
    }

    #[test]
    fn handshake_file_is_valid_json_with_port_and_pid() {
        let dir = std::env::temp_dir();
        let path = dir.join(format!("pc-capture-hs-{}.json", std::process::id()));
        write_handshake_file(&path, 54321, 9999).unwrap();
        let body = std::fs::read_to_string(&path).unwrap();
        let v: serde_json::Value = serde_json::from_str(&body).unwrap();
        assert_eq!(v["port"], 54321);
        assert_eq!(v["pid"], 9999);
        std::fs::remove_file(&path).ok();
    }

    #[test]
    fn real_session_readiness_never_enumerates_host_devices() {
        assert!(session_devices(false).is_empty());
        assert_eq!(session_devices(true)[0].id, "synthetic-tone");
    }

    #[test]
    fn capture_stop_allows_slow_driver_teardown_within_bound() {
        assert!(CAPTURE_STOP_TIMEOUT > Duration::from_millis(800));
        let worker = std::thread::spawn(|| std::thread::sleep(Duration::from_millis(800)));

        join_thread_bounded(worker, "capture worker", CAPTURE_STOP_TIMEOUT).unwrap();
    }

    #[test]
    fn absent_microphone_retry_is_capped() {
        assert_eq!(capture_retry_delay(1), Duration::from_millis(500));
        assert_eq!(capture_retry_delay(2), Duration::from_millis(1_000));
        assert_eq!(capture_retry_delay(7), Duration::from_millis(30_000));
        assert_eq!(capture_retry_delay(100), Duration::from_millis(30_000));
    }

    #[test]
    fn playback_errors_are_classified_for_managed_fallback() {
        assert_eq!(
            playback_error_code("Stream configuration is not supported in shared mode"),
            "unsupported-config"
        );
        assert_eq!(playback_error_code("InvalidFormat"), "unsupported-config");
        assert_eq!(playback_error_code("NotSupported"), "unsupported-config");
        assert_eq!(
            playback_error_code("InvalidParameter"),
            "unsupported-config"
        );
        assert_eq!(
            playback_error_code("selected output device is unavailable"),
            "device-unavailable"
        );
        assert_eq!(playback_error_code("DeviceBusy"), "device-busy");
        assert_eq!(playback_error_code("operation timed out"), "timeout");
        assert_eq!(
            playback_error_code(
                "output device start timed out: no audio callback for Float32NE/48000/2ch/128f; Float32NE/44100/2ch/512f"
            ),
            "timeout"
        );
        assert_eq!(
            playback_error_code("output device callback failed"),
            "stream-error"
        );
    }

    #[test]
    fn playback_error_payload_is_single_line_and_bounded() {
        let compact = compact_playback_error(&format!("first\r\nsecond\t{}", "x".repeat(700)));
        assert!(compact.starts_with("first second "));
        assert!(compact.chars().count() <= MAX_PLAYBACK_ERROR_CHARS);
        assert!(!compact.contains('\n'));
        assert!(!compact.contains('\r'));
        assert!(!compact.contains('\t'));
    }

    #[test]
    fn encoder_privacy_epochs_are_monotonic_and_coalescible() {
        let privacy = EncoderPrivacyEpoch::default();
        let first = privacy.request().unwrap();
        let second = privacy.request().unwrap();
        assert_eq!((first, second), (1, 2));

        // The writer may observe only the newest request. Publishing it satisfies both waiters.
        privacy.publish_applied(second);
        privacy
            .wait_applied(first, Duration::from_millis(1))
            .unwrap();
        privacy
            .wait_applied(second, Duration::from_millis(1))
            .unwrap();
    }

    #[test]
    fn encoder_privacy_wait_observes_async_apply_and_times_out_closed() {
        let privacy = Arc::new(EncoderPrivacyEpoch::default());
        let epoch = privacy.request().unwrap();
        let writer_privacy = privacy.clone();
        let writer = std::thread::spawn(move || {
            std::thread::sleep(Duration::from_millis(5));
            writer_privacy.publish_applied(epoch);
        });
        privacy.wait_applied(epoch, Duration::from_secs(1)).unwrap();
        writer.join().unwrap();

        let unapplied = privacy.request().unwrap();
        assert!(privacy
            .wait_applied(unapplied, Duration::from_millis(1))
            .unwrap_err()
            .contains("not applied"));
    }

    #[test]
    fn encoder_privacy_allows_slow_apply_within_bound() {
        assert!(ENCODER_PRIVACY_EPOCH_TIMEOUT > Duration::from_millis(2_100));
        let privacy = Arc::new(EncoderPrivacyEpoch::default());
        let epoch = privacy.request().unwrap();
        let writer_privacy = privacy.clone();
        let writer = std::thread::spawn(move || {
            std::thread::sleep(Duration::from_millis(2_100));
            writer_privacy.publish_applied(epoch);
        });

        let result = privacy.wait_applied(epoch, ENCODER_PRIVACY_EPOCH_TIMEOUT);
        writer.join().unwrap();
        result.unwrap();
    }

    #[test]
    fn repeated_closed_privacy_boundary_is_idempotent() {
        let (_, consumer) = capture_frame_ring(1);
        let transmitting = AtomicBool::new(false);
        let privacy = EncoderPrivacyEpoch::default();

        close_capture_privacy(&transmitting, &privacy, &consumer).unwrap();

        assert_eq!(privacy.requested(), 0);
    }

    #[test]
    fn private_radio_scope_fences_queued_pcm_and_codec_before_restoring_capture() {
        for (was_transmitting, scope_succeeds) in [(true, true), (false, true), (true, false)] {
            let (producer, consumer) = capture_frame_ring(4);
            let transmitting = AtomicBool::new(was_transmitting);
            let privacy = Arc::new(EncoderPrivacyEpoch::default());
            let stop = Arc::new(AtomicBool::new(false));
            let writer_privacy = privacy.clone();
            let writer_stop = stop.clone();
            let writer = std::thread::spawn(move || {
                let mut encoder = OpusCodec::new().unwrap();
                for _ in 0..12 {
                    encoder.encode(&[0.4; proto::FRAME_SAMPLES]);
                }
                let mut applied = 0;
                while !writer_stop.load(Ordering::Acquire) {
                    let requested = writer_privacy.requested();
                    if requested > applied {
                        encoder.reset_encoder().unwrap();
                        applied = requested;
                        writer_privacy.publish_applied(applied);
                    }
                    std::thread::yield_now();
                }
                encoder.encode(&[0.0; proto::FRAME_SAMPLES])
            });
            assert!(producer.push(
                CaptureFrameMetadata::default(),
                &[0.4; proto::FRAME_SAMPLES],
            ));
            let transition_epoch = std::cell::Cell::new(0);
            let result = apply_private_radio_scope(&transmitting, &privacy, &consumer, |epoch| {
                assert!(!transmitting.load(Ordering::Acquire));
                assert!(privacy.is_settled());
                assert_eq!(consumer.discard_all(), 0);
                transition_epoch.set(epoch);
                assert!(producer.push(
                    CaptureFrameMetadata {
                        encoder_epoch: epoch,
                        ..Default::default()
                    },
                    &[0.5; proto::FRAME_SAMPLES],
                ));
                scope_succeeds
            });
            stop.store(true, Ordering::Release);
            let public_packet = writer.join().unwrap();
            assert_eq!(
                public_packet,
                OpusCodec::new()
                    .unwrap()
                    .encode(&[0.0; proto::FRAME_SAMPLES]),
                "old private speech remained in codec history"
            );
            if scope_succeeds {
                result.unwrap();
                assert_eq!(consumer.discard_all(), 0);
                assert!(!capture_frame_authorized(
                    transition_epoch.get(),
                    privacy.requested(),
                    privacy.requested()
                ));
                assert_eq!(transmitting.load(Ordering::Acquire), was_transmitting);
            } else {
                assert!(result.is_err());
                assert!(!transmitting.load(Ordering::Acquire));
            }
        }
    }

    #[test]
    fn privacy_boundary_discards_pre_boundary_capture_frames() {
        let (producer, consumer) = capture_frame_ring(2);
        let privacy = EncoderPrivacyEpoch::default();
        // Model a hardware callback that snapshots the epoch before PeerAdd, then stalls.
        let in_flight_callback_epoch = privacy.requested();
        assert!(producer.push(
            CaptureFrameMetadata {
                encoder_epoch: in_flight_callback_epoch,
                capture_timestamp_valid: true,
                capture_ts_ns: 123,
                ..Default::default()
            },
            &[0.25; proto::FRAME_SAMPLES],
        ));

        let epoch = privacy.request().unwrap();
        assert_eq!(consumer.discard_all(), 1);
        privacy.publish_applied(epoch);
        privacy
            .wait_applied(epoch, Duration::from_millis(1))
            .unwrap();

        // The old callback completes after discard/reset. Epoch metadata, rather than queue
        // timing, lets the writer reject it before DSP/encode.
        assert!(producer.push(
            CaptureFrameMetadata {
                encoder_epoch: in_flight_callback_epoch,
                capture_timestamp_valid: true,
                capture_ts_ns: 456,
                ..Default::default()
            },
            &[0.5; proto::FRAME_SAMPLES],
        ));

        let mut frame = AudioFrame {
            encoder_epoch: 0,
            capture_generation: 0,
            capture_open_attempt: 0,
            capture_ts_ns: 0,
            capture_callback_ts_ns: 0,
            capture_timestamp_valid: false,
            samples: vec![0.0; proto::FRAME_SAMPLES],
        };
        assert!(consumer.pop_into(&mut frame));
        assert!(frame.encoder_epoch < epoch);
        assert!(!capture_frame_authorized(
            frame.encoder_epoch,
            epoch,
            privacy.requested()
        ));
    }

    #[test]
    fn capture_pacer_never_catches_up_or_crosses_stream_identity() {
        let mut pacer = CaptureFramePacer::default();
        let base = Instant::now();
        let first_key = CapturePacerKey {
            encoder_epoch: 1,
            capture_generation: 2,
            capture_open_attempt: 3,
        };
        let first = pacer.deadline(first_key, base);
        let second = pacer.deadline(first_key, base);
        assert_eq!(first, base);
        assert_eq!(second.duration_since(first), CAPTURE_EGRESS_INTERVAL);

        let late_now = base + Duration::from_millis(125);
        let late = pacer.deadline(first_key, late_now);
        assert_eq!(
            late, late_now,
            "late audio must rebase instead of catching up"
        );
        let after_late = pacer.deadline(first_key, late_now);
        assert_eq!(after_late.duration_since(late), CAPTURE_EGRESS_INTERVAL);

        let next_generation = CapturePacerKey {
            capture_generation: 4,
            ..first_key
        };
        assert_eq!(pacer.deadline(next_generation, late_now), late_now);
        let next_epoch = CapturePacerKey {
            encoder_epoch: 5,
            ..next_generation
        };
        assert_eq!(pacer.deadline(next_epoch, late_now), late_now);
    }

    #[test]
    fn stale_capture_recovery_flushes_to_live_edge_and_preserves_media_time() {
        let (producer, consumer) = capture_frame_ring(8);
        let mut frame = AudioFrame {
            encoder_epoch: 0,
            capture_generation: 0,
            capture_open_attempt: 0,
            capture_ts_ns: 0,
            capture_callback_ts_ns: 0,
            capture_timestamp_valid: false,
            samples: vec![0.0; proto::FRAME_SAMPLES],
        };
        let metadata = |capture_ts_ns| CaptureFrameMetadata {
            encoder_epoch: 1,
            capture_generation: 2,
            capture_open_attempt: 3,
            capture_ts_ns,
            capture_callback_ts_ns: capture_ts_ns,
            capture_timestamp_valid: true,
        };
        let key = CapturePacerKey {
            encoder_epoch: 1,
            capture_generation: 2,
            capture_open_attempt: 3,
        };
        let base = Instant::now();
        let mut pacer = CaptureFramePacer::default();
        assert_eq!(pacer.deadline(key, base), base);
        assert_eq!(pacer.deadline(key, base), base + CAPTURE_EGRESS_INTERVAL);

        assert!(producer.push(metadata(1_000_000_000), &[0.25; proto::FRAME_SAMPLES]));
        assert_eq!(consumer.pop_into_with_sequence(&mut frame), Some(0));
        let mut timeline = CaptureMediaTimeline::default();
        assert_eq!(
            timeline.skipped_before(key, 0, frame.capture_ts_ns, true),
            0
        );
        timeline.note_sent(0, frame.capture_ts_ns, true);

        for index in 1..=8 {
            assert!(producer.push(
                metadata(1_000_000_000 + index * CAPTURE_MEDIA_FRAME_NS),
                &[0.25; proto::FRAME_SAMPLES],
            ));
        }
        assert_eq!(consumer.pop_into_with_sequence(&mut frame), Some(1));
        assert!(capture_callback_is_stale(
            frame.capture_callback_ts_ns,
            frame.capture_callback_ts_ns + CAPTURE_EGRESS_MAX_CALLBACK_AGE_NS + 1,
        ));

        let diagnostics = CaptureDiagnostics::default();
        let monitor_state = MicrophoneMonitorState::default();
        let monitor_playback = Mutex::new(PlaybackRing::new(8));
        recover_stale_capture_edge(
            &consumer,
            &mut pacer,
            &diagnostics,
            &monitor_state,
            &monitor_playback,
        );

        assert_eq!(consumer.len(), 0);
        let snapshot = diagnostics.snapshot(0, 0, 8, 0, 0);
        assert_eq!(snapshot.egress_stale_frames, 1);
        assert_eq!(snapshot.egress_stale_recoveries, 1);
        assert_eq!(snapshot.egress_stale_discarded_frames, 8);
        let rebased = base + Duration::from_millis(1);
        assert_eq!(pacer.deadline(key, rebased), rebased);

        assert!(producer.push(metadata(1_180_000_000), &[0.5; proto::FRAME_SAMPLES]));
        assert_eq!(consumer.pop_into_with_sequence(&mut frame), Some(9));
        assert_eq!(
            timeline.skipped_before(key, 9, frame.capture_ts_ns, true),
            8
        );
    }

    #[test]
    fn capture_media_timeline_preserves_sequence_timestamp_and_restart_gaps() {
        let mut timeline = CaptureMediaTimeline::default();
        let first_key = CapturePacerKey {
            encoder_epoch: 1,
            capture_generation: 2,
            capture_open_attempt: 3,
        };
        assert_eq!(
            timeline.skipped_before(first_key, 10, 1_000_000_000, true),
            0
        );
        timeline.note_sent(10, 1_000_000_000, true);

        assert_eq!(
            timeline.skipped_before(first_key, 11, 1_020_000_000, true),
            0
        );
        timeline.note_sent(11, 1_020_000_000, true);
        assert_eq!(
            timeline.skipped_before(first_key, 13, 1_060_000_000, true),
            1,
            "sequence and timestamp gaps agree on one missing frame"
        );
        timeline.note_sent(13, 1_060_000_000, true);
        assert_eq!(
            timeline.skipped_before(first_key, 14, 1_200_000_000, true),
            6,
            "capture timestamps expose time discarded before it reached the ring"
        );
        timeline.note_sent(14, 1_200_000_000, true);
        assert_eq!(
            timeline.skipped_before(first_key, 15, 0, false),
            0,
            "invalid hardware timestamps fall back to sequence continuity"
        );
        timeline.note_sent(15, 0, false);

        let restarted_key = CapturePacerKey {
            capture_generation: 4,
            ..first_key
        };
        assert_eq!(
            timeline.skipped_before(restarted_key, 0, 2_000_000_000, true),
            MAX_CONCEAL_FRAMES as u64 + 1,
            "a live stream restart must force an explicit codec discontinuity"
        );
        timeline.note_sent(0, 2_000_000_000, true);
        assert_eq!(
            timeline.skipped_before(restarted_key, 1, 2_020_000_000, true),
            0
        );
    }

    #[test]
    fn callback_age_guard_allows_two_frame_callbacks_but_rejects_backlog() {
        let callback_ns = 1_000_000_000;
        assert!(!capture_callback_is_stale(
            callback_ns,
            callback_ns + Duration::from_millis(20).as_nanos() as u64,
        ));
        assert!(!capture_callback_is_stale(
            callback_ns,
            callback_ns + CAPTURE_EGRESS_MAX_CALLBACK_AGE_NS,
        ));
        assert!(capture_callback_is_stale(
            callback_ns,
            callback_ns + Duration::from_millis(120).as_nanos() as u64,
        ));
        assert!(!capture_callback_is_stale(
            0,
            callback_ns + Duration::from_secs(1).as_nanos() as u64,
        ));
    }

    #[test]
    fn bounded_join_detaches_a_stalled_platform_worker() {
        let finished = Arc::new(AtomicBool::new(false));
        let worker_finished = finished.clone();
        let handle = std::thread::spawn(move || {
            std::thread::sleep(Duration::from_millis(100));
            worker_finished.store(true, Ordering::Release);
        });

        let error = join_thread_bounded(handle, "test worker", Duration::from_millis(5))
            .expect_err("stalled worker unexpectedly joined inside the bound");
        assert!(error.contains("did not stop within 5ms"));

        let wait_until = Instant::now() + Duration::from_secs(1);
        while !finished.load(Ordering::Acquire) && Instant::now() < wait_until {
            std::thread::sleep(Duration::from_millis(5));
        }
        assert!(finished.load(Ordering::Acquire));
    }

    #[test]
    fn bounded_join_accepts_a_finished_worker() {
        let handle = std::thread::spawn(|| {});
        join_thread_bounded(handle, "test worker", Duration::from_secs(1)).unwrap();
    }

    #[test]
    fn reaping_finished_playback_worker_invalidates_timing_before_respawn() {
        let progress = PlaybackProgress::default();
        progress.mark_started();
        progress.mark_callback();
        let timing = AecTiming::default();
        let previous_epoch = timing.snapshot(monotonic_ns()).playback_timing_epoch;
        let handle = std::thread::spawn(|| {});
        let deadline = Instant::now() + Duration::from_secs(1);
        while !handle.is_finished() && Instant::now() < deadline {
            std::thread::yield_now();
        }
        assert!(handle.is_finished());
        let mut lifecycle = PlaybackLifecycle::default();
        lifecycle.install_worker(Arc::new(AtomicBool::new(false)), handle);

        assert!(reap_finished_playback_worker(
            &mut lifecycle,
            &progress,
            &timing,
        ));

        assert!(lifecycle.can_admit_worker());
        assert_eq!(progress.snapshot(), (0, 0));
        assert_eq!(
            timing.snapshot(monotonic_ns()).playback_timing_epoch,
            previous_epoch + 1
        );
    }

    #[test]
    fn concurrent_playback_stop_excludes_worker_admission() {
        let lifecycle = Arc::new(Mutex::new(PlaybackLifecycle::default()));
        let progress = Arc::new(PlaybackProgress::default());
        let stop = Arc::new(AtomicBool::new(false));
        let worker_stop = stop.clone();
        let stop_observed = Arc::new(std::sync::Barrier::new(2));
        let release_worker = Arc::new(std::sync::Barrier::new(2));
        let worker_stop_observed = stop_observed.clone();
        let worker_release = release_worker.clone();
        let handle = std::thread::spawn(move || {
            while !worker_stop.load(Ordering::Acquire) {
                std::thread::yield_now();
            }
            worker_stop_observed.wait();
            worker_release.wait();
        });
        lifecycle.lock().unwrap().install_worker(stop, handle);

        let stop_lifecycle = lifecycle.clone();
        let stop_progress = progress.clone();
        let (replacement_tx, replacement_rx) = std::sync::mpsc::channel();
        let stopper = std::thread::spawn(move || {
            replacement_tx
                .send(
                    stop_playback_bounded(&stop_lifecycle, &stop_progress, Duration::from_secs(1))
                        .unwrap(),
                )
                .unwrap();
        });

        stop_observed.wait();
        assert!(!lifecycle.lock().unwrap().can_admit_worker());
        release_worker.wait();
        let replacement = replacement_rx.recv().unwrap();
        stopper.join().unwrap();
        assert!(!lifecycle.lock().unwrap().can_admit_worker());
        assert!(lifecycle.lock().unwrap().complete_replacement(replacement));
    }

    #[test]
    fn playback_replacement_never_clears_the_old_stop_token() {
        let lifecycle = Mutex::new(PlaybackLifecycle::default());
        let progress = PlaybackProgress::default();
        let old_stop = Arc::new(AtomicBool::new(false));
        let worker_stop = old_stop.clone();
        let (stopped_tx, stopped_rx) = std::sync::mpsc::channel();
        let handle = std::thread::spawn(move || {
            while !worker_stop.load(Ordering::Acquire) {
                std::thread::yield_now();
            }
            stopped_tx.send(()).unwrap();
        });
        lifecycle
            .lock()
            .unwrap()
            .install_worker(old_stop.clone(), handle);

        let replacement =
            stop_playback_bounded(&lifecycle, &progress, Duration::from_secs(1)).unwrap();
        stopped_rx.recv().unwrap();
        assert!(old_stop.load(Ordering::Acquire));
        assert!(lifecycle.lock().unwrap().complete_replacement(replacement));

        let new_stop = Arc::new(AtomicBool::new(false));
        let worker_new_stop = new_stop.clone();
        let (release_tx, release_rx) = std::sync::mpsc::channel();
        let new_handle = std::thread::spawn(move || {
            release_rx.recv().unwrap();
            assert!(worker_new_stop.load(Ordering::Acquire));
        });
        lifecycle
            .lock()
            .unwrap()
            .install_worker(new_stop.clone(), new_handle);
        assert!(old_stop.load(Ordering::Acquire));
        assert!(!new_stop.load(Ordering::Acquire));
        let (_, worker) = lifecycle.lock().unwrap().begin_replacement().unwrap();
        release_tx.send(()).unwrap();
        worker.unwrap().handle.join().unwrap();
    }

    #[test]
    fn playback_replacement_admits_only_after_matching_completion() {
        let lifecycle = Arc::new(Mutex::new(PlaybackLifecycle::default()));
        let release_completion = Arc::new(std::sync::Barrier::new(2));
        let worker_lifecycle = lifecycle.clone();
        let worker_release = release_completion.clone();
        let (replacement_tx, replacement_rx) = std::sync::mpsc::channel();
        let (completed_tx, completed_rx) = std::sync::mpsc::channel();
        let completer = std::thread::spawn(move || {
            let (replacement, worker) = worker_lifecycle
                .lock()
                .unwrap()
                .begin_replacement()
                .unwrap();
            assert!(worker.is_none());
            replacement_tx.send(replacement).unwrap();
            worker_release.wait();
            completed_tx
                .send(
                    worker_lifecycle
                        .lock()
                        .unwrap()
                        .complete_replacement(replacement),
                )
                .unwrap();
        });

        let replacement = replacement_rx.recv().unwrap();
        let mismatched = PlaybackReplacement {
            generation: replacement.generation.saturating_add(1),
        };
        assert!(!lifecycle.lock().unwrap().complete_replacement(mismatched));
        assert!(!lifecycle.lock().unwrap().can_admit_worker());
        release_completion.wait();
        assert!(completed_rx.recv().unwrap());
        completer.join().unwrap();
        assert!(lifecycle.lock().unwrap().can_admit_worker());
    }

    #[test]
    fn stale_playback_completion_cannot_release_newer_replacement() {
        let lifecycle = Arc::new(Mutex::new(PlaybackLifecycle::default()));
        let release_stale = Arc::new(std::sync::Barrier::new(2));
        let stale_lifecycle = lifecycle.clone();
        let stale_release = release_stale.clone();
        let (old_tx, old_rx) = std::sync::mpsc::channel();
        let (stale_tx, stale_rx) = std::sync::mpsc::channel();
        let stale_completer = std::thread::spawn(move || {
            let (old, worker) = stale_lifecycle.lock().unwrap().begin_replacement().unwrap();
            assert!(worker.is_none());
            old_tx.send(old).unwrap();
            stale_release.wait();
            stale_tx
                .send(stale_lifecycle.lock().unwrap().complete_replacement(old))
                .unwrap();
        });

        let old = old_rx.recv().unwrap();
        let (newer, worker) = lifecycle.lock().unwrap().begin_replacement().unwrap();
        assert!(worker.is_none());
        assert!(newer.generation > old.generation);
        release_stale.wait();
        assert!(!stale_rx.recv().unwrap());
        stale_completer.join().unwrap();
        assert!(!lifecycle.lock().unwrap().can_admit_worker());
        assert!(lifecycle.lock().unwrap().complete_replacement(newer));
        assert!(lifecycle.lock().unwrap().can_admit_worker());
    }

    #[test]
    fn playback_stop_timeout_fails_closed() {
        let lifecycle = Mutex::new(PlaybackLifecycle::default());
        let progress = PlaybackProgress::default();
        let stop = Arc::new(AtomicBool::new(false));
        let worker_stop = stop.clone();
        let (release_tx, release_rx) = std::sync::mpsc::channel();
        let (finished_tx, finished_rx) = std::sync::mpsc::channel();
        let handle = std::thread::spawn(move || {
            release_rx.recv().unwrap();
            assert!(worker_stop.load(Ordering::Acquire));
            finished_tx.send(()).unwrap();
        });
        lifecycle.lock().unwrap().install_worker(stop, handle);

        assert!(stop_playback_bounded(&lifecycle, &progress, Duration::from_millis(1)).is_err());
        assert!(!lifecycle.lock().unwrap().can_admit_worker());
        assert!(lifecycle.lock().unwrap().begin_replacement().is_err());
        release_tx.send(()).unwrap();
        finished_rx.recv().unwrap();
    }

    #[test]
    fn playback_watchdog_bounds_stream_startup() {
        let mut watchdog = PlaybackWatchdog::default();
        let spawned_ns = 100;
        let timeout_ns = duration_ns(PLAYBACK_START_TIMEOUT);

        assert_eq!(
            watchdog.observe(spawned_ns + timeout_ns - 1, true, spawned_ns, 0, 0, 0,),
            None
        );
        assert_eq!(
            watchdog.observe(spawned_ns + timeout_ns, true, spawned_ns, 0, 0, 0,),
            Some(PlaybackWatchdogFailure::StartupTimedOut)
        );
    }

    #[test]
    fn playback_watchdog_waits_for_capture_open_before_bounding_startup() {
        let spawned_ns = 100;
        let timeout_ns = duration_ns(PLAYBACK_START_TIMEOUT);
        let opened_ns = spawned_ns + timeout_ns * 4;

        let mut watchdog = PlaybackWatchdog::default();
        watchdog.defer_startup_while_capture_opens(opened_ns, spawned_ns);
        assert_eq!(
            watchdog.observe(opened_ns + timeout_ns - 1, true, spawned_ns, 0, 0, 0),
            None
        );
        assert_eq!(
            watchdog.observe(opened_ns + timeout_ns, true, spawned_ns, 0, 0, 0),
            Some(PlaybackWatchdogFailure::StartupTimedOut)
        );

        let mut capped = PlaybackWatchdog::default();
        let capped_ns = spawned_ns + duration_ns(PLAYBACK_START_CAPTURE_WAIT);
        capped.defer_startup_while_capture_opens(capped_ns, spawned_ns);
        assert_eq!(
            capped.observe(capped_ns, true, spawned_ns, 0, 0, 0),
            Some(PlaybackWatchdogFailure::StartupTimedOut)
        );
    }

    #[test]
    fn playback_watchdog_requires_queued_audio_before_policing_callbacks() {
        let mut watchdog = PlaybackWatchdog::default();
        let long_after_start = duration_ns(PLAYBACK_CALLBACK_STALL_TIMEOUT) * 10;

        assert_eq!(watchdog.observe(long_after_start, true, 1, 2, 3, 0), None);
        assert_eq!(
            watchdog.observe(long_after_start + 1, true, 1, 2, 3, 128),
            None,
            "the first queued observation starts a fresh callback grace period"
        );
    }

    #[test]
    fn playback_watchdog_detects_callback_stall_and_accepts_recovery() {
        let mut watchdog = PlaybackWatchdog::default();
        let first_observation = 1_000;
        let stall_timeout = duration_ns(PLAYBACK_CALLBACK_STALL_TIMEOUT);

        // First observe the callback advancing, then begin a stall window when it stops.
        assert_eq!(
            watchdog.observe(first_observation, true, 1, 2, 10, 128),
            None
        );
        let stalled_since = first_observation + 1;
        assert_eq!(watchdog.observe(stalled_since, true, 1, 2, 10, 128), None);
        assert_eq!(
            watchdog.observe(stalled_since + stall_timeout - 1, true, 1, 2, 10, 128,),
            None
        );
        assert_eq!(
            watchdog.observe(stalled_since + stall_timeout, true, 1, 2, 10, 128,),
            Some(PlaybackWatchdogFailure::CallbackStalled)
        );

        assert_eq!(
            watchdog.observe(stalled_since + stall_timeout + 1, true, 1, 2, 11, 128,),
            None,
            "a newly observed callback clears the stall"
        );
    }

    #[test]
    fn playback_watchdog_detects_stream_that_never_callbacks() {
        let mut watchdog = PlaybackWatchdog::default();
        let first_queued_observation = 500;
        let stall_timeout = duration_ns(PLAYBACK_CALLBACK_STALL_TIMEOUT);

        assert_eq!(
            watchdog.observe(first_queued_observation, true, 1, 2, 0, 64),
            None
        );
        assert_eq!(
            watchdog.observe(first_queued_observation + stall_timeout, true, 1, 2, 0, 64,),
            Some(PlaybackWatchdogFailure::CallbackStalled)
        );
    }

    #[test]
    fn unexpected_critical_worker_exit_is_reported() {
        let stopping = Arc::new(AtomicBool::new(false));
        let (tx, rx) = std::sync::mpsc::channel();
        let supervisor = SessionSupervisor {
            stopping,
            failures: tx,
        };
        let handle = spawn_critical_worker("test-worker", supervisor, || {});
        handle.join().unwrap();

        let failure = rx.recv_timeout(Duration::from_secs(1)).unwrap();
        assert!(failure.contains("test-worker: exited unexpectedly"));
    }

    #[test]
    fn critical_worker_exit_during_normal_teardown_is_suppressed() {
        let stopping = Arc::new(AtomicBool::new(true));
        let (tx, rx) = std::sync::mpsc::channel();
        let supervisor = SessionSupervisor {
            stopping,
            failures: tx,
        };
        let handle = spawn_critical_worker("test-worker", supervisor, || {});
        handle.join().unwrap();

        assert!(rx.try_recv().is_err());
    }

    #[test]
    fn read_token_line_trims_newline() {
        let mut r = BufReader::new(&b"my-secret-token\r\n"[..]);
        let tok = read_token_line(&mut r).unwrap();
        assert_eq!(tok, "my-secret-token");
    }

    #[test]
    fn cleanup_deadline_fires_when_teardown_stalls() {
        let fired = Arc::new(AtomicBool::new(false));
        let fired_on_timeout = fired.clone();
        let deadline = CleanupDeadline::arm(Duration::from_millis(30), move || {
            fired_on_timeout.store(true, Ordering::Release);
        })
        .unwrap();

        let wait_until = Instant::now() + Duration::from_secs(1);
        while !fired.load(Ordering::Acquire) && Instant::now() < wait_until {
            std::thread::sleep(Duration::from_millis(5));
        }
        assert!(fired.load(Ordering::Acquire));
        deadline.complete();
    }

    #[test]
    fn completed_cleanup_cancels_deadline_without_waiting_for_it() {
        let fired = Arc::new(AtomicBool::new(false));
        let fired_on_timeout = fired.clone();
        let deadline = CleanupDeadline::arm(Duration::from_secs(2), move || {
            fired_on_timeout.store(true, Ordering::Release);
        })
        .unwrap();

        let started = Instant::now();
        deadline.complete();
        assert!(
            started.elapsed() < Duration::from_secs(1),
            "clean completion waited for the hard deadline"
        );
        assert!(!fired.load(Ordering::Acquire));
    }

    #[test]
    fn accept_single_returns_first_client() {
        let l = bind_loopback().unwrap();
        let port = l.local_addr().unwrap().port();
        let h = std::thread::spawn(move || {
            let _c = std::net::TcpStream::connect(("127.0.0.1", port)).unwrap();
            std::thread::sleep(std::time::Duration::from_millis(50));
        });
        let stream = accept_single(&l).unwrap();
        assert!(stream.peer_addr().unwrap().ip().is_loopback());
        h.join().unwrap();
    }

    #[test]
    fn second_connection_is_rejected_after_first_accepted() {
        let l = bind_loopback().unwrap();
        let port = l.local_addr().unwrap().port();
        let _first = std::net::TcpStream::connect(("127.0.0.1", port)).unwrap();
        let accepted = accept_single(&l).unwrap();
        assert!(accepted.peer_addr().unwrap().ip().is_loopback());

        let _second = std::net::TcpStream::connect(("127.0.0.1", port)).unwrap();
        let mut rejected = accept_single(&l).unwrap();
        reject_extra_client(&mut rejected).unwrap();
    }

    #[test]
    fn max_frame_len_guard_rejects_oversized_len() {
        assert!(check_frame_len(MAX_FRAME_LEN).is_ok());
        assert!(check_frame_len(MAX_FRAME_LEN + 1).is_err());
        assert!(check_frame_len(0).is_ok());
    }

    #[test]
    fn max_frame_len_covers_largest_legit_frame() {
        const { assert!(MAX_FRAME_LEN >= proto::FRAME_BYTES) };
    }

    #[test]
    fn rtc_scheduler_latest_generation_supersedes_stale_peer_work() {
        let scheduler = RtcOpScheduler::new();
        assert!(scheduler.submit(RtcOp::AddPeer {
            peer_id: "p1".to_string(),
            offerer: true,
            relay_only: false,
            generation: 10,
            min_encoder_epoch: 1,
        }));
        assert!(scheduler.submit(RtcOp::SetRemoteSdp {
            peer_id: "p1".to_string(),
            generation: 10,
            sdp_type: "answer".to_string(),
            sdp: "old".to_string(),
        }));
        assert!(scheduler.submit(RtcOp::AddIce {
            peer_id: "p1".to_string(),
            generation: 10,
            candidate: "old-candidate".to_string(),
        }));
        assert!(scheduler.submit(RtcOp::AddPeer {
            peer_id: "p1".to_string(),
            offerer: true,
            relay_only: false,
            generation: 11,
            min_encoder_epoch: 2,
        }));
        assert!(scheduler.submit(RtcOp::SetRemoteSdp {
            peer_id: "p1".to_string(),
            generation: 11,
            sdp_type: "answer".to_string(),
            sdp: "current".to_string(),
        }));
        assert!(scheduler.submit(RtcOp::AddIce {
            peer_id: "p1".to_string(),
            generation: 10,
            candidate: "late-stale-candidate".to_string(),
        }));

        let RtcWork::Peer(peer_id, pending) = scheduler.recv().unwrap() else {
            panic!("expected peer work");
        };
        assert_eq!(peer_id, "p1");
        assert_eq!(pending.generation, 11);
        assert!(pending.add.is_some());
        assert_eq!(
            pending.remote_sdp,
            Some(("answer".to_string(), "current".to_string()))
        );
        assert!(pending.candidates.is_empty());
        assert!(scheduler.snapshot().stale_discarded >= 3);
        scheduler.close();
    }

    #[test]
    fn rtc_scheduler_remove_collapses_prior_generation_work() {
        let scheduler = RtcOpScheduler::new();
        assert!(scheduler.submit(RtcOp::AddPeer {
            peer_id: "p1".to_string(),
            offerer: false,
            relay_only: false,
            generation: 20,
            min_encoder_epoch: 1,
        }));
        assert!(scheduler.submit(RtcOp::SetRemoteSdp {
            peer_id: "p1".to_string(),
            generation: 20,
            sdp_type: "offer".to_string(),
            sdp: "v=0".to_string(),
        }));
        assert!(scheduler.submit(RtcOp::AddIce {
            peer_id: "p1".to_string(),
            generation: 20,
            candidate: "candidate".to_string(),
        }));
        assert!(scheduler.submit(RtcOp::RemovePeer {
            peer_id: "p1".to_string(),
            generation: 20,
        }));

        let RtcWork::Peer(_, pending) = scheduler.recv().unwrap() else {
            panic!("expected peer work");
        };
        assert!(pending.remove);
        assert_eq!(pending.operation_count(), 1);
        scheduler.close();
    }

    #[test]
    fn rtc_scheduler_bounds_and_deduplicates_candidate_bursts() {
        let scheduler = RtcOpScheduler::new();
        assert!(scheduler.submit(RtcOp::AddPeer {
            peer_id: "p1".to_string(),
            offerer: false,
            relay_only: false,
            generation: 30,
            min_encoder_epoch: 1,
        }));
        for index in 0..RTC_MAX_PENDING_CANDIDATES_PER_PEER {
            assert!(scheduler.submit(RtcOp::AddIce {
                peer_id: "p1".to_string(),
                generation: 30,
                candidate: format!("candidate-{index}"),
            }));
        }
        assert!(scheduler.submit(RtcOp::AddIce {
            peer_id: "p1".to_string(),
            generation: 30,
            candidate: "candidate-0".to_string(),
        }));
        assert!(!scheduler.submit(RtcOp::AddIce {
            peer_id: "p1".to_string(),
            generation: 30,
            candidate: "overflow".to_string(),
        }));

        let snapshot = scheduler.snapshot();
        assert_eq!(snapshot.candidate_duplicates, 1);
        assert_eq!(snapshot.overflows, 1);
        assert_eq!(
            snapshot.depth,
            (RTC_MAX_PENDING_CANDIDATES_PER_PEER + 1) as u64
        );
        let byte_scheduler = RtcOpScheduler::new();
        assert!(byte_scheduler.submit(RtcOp::AddPeer {
            peer_id: "p2".to_string(),
            offerer: false,
            relay_only: false,
            generation: 31,
            min_encoder_epoch: 1,
        }));
        assert!(!byte_scheduler.submit(RtcOp::AddIce {
            peer_id: "p2".to_string(),
            generation: 31,
            candidate: "x".repeat(RTC_MAX_PENDING_CANDIDATE_BYTES_PER_PEER + 1),
        }));
        assert_eq!(byte_scheduler.snapshot().overflows, 1);
        byte_scheduler.close();
        scheduler.close();
    }

    #[test]
    fn rtc_scheduler_stress_keeps_only_latest_work_for_fifteen_peers() {
        const PEERS: usize = 15;
        const GENERATIONS: u32 = 500;
        let scheduler = RtcOpScheduler::new();

        for generation in 1..=GENERATIONS {
            for peer_index in 0..PEERS {
                let peer_id = format!("p{peer_index}");
                assert!(scheduler.submit(RtcOp::AddPeer {
                    peer_id: peer_id.clone(),
                    offerer: peer_index % 2 == 0,
                    relay_only: false,
                    generation,
                    min_encoder_epoch: u64::from(generation),
                }));
                assert!(scheduler.submit(RtcOp::SetRemoteSdp {
                    peer_id: peer_id.clone(),
                    generation,
                    sdp_type: "offer".to_string(),
                    sdp: format!("sdp-{generation}"),
                }));
                for candidate_index in 0..4 {
                    assert!(scheduler.submit(RtcOp::AddIce {
                        peer_id: peer_id.clone(),
                        generation,
                        candidate: format!("candidate-{generation}-{candidate_index}"),
                    }));
                }
            }
        }

        {
            let state = scheduler.state.lock();
            assert_eq!(state.pending.len(), PEERS);
            assert_eq!(state.ready.len(), PEERS);
        }
        assert_eq!(scheduler.snapshot().depth, (PEERS * 6) as u64);
        for _ in 0..PEERS {
            let RtcWork::Peer(_, pending) = scheduler.recv().unwrap() else {
                panic!("expected peer work");
            };
            assert_eq!(pending.generation, GENERATIONS);
            assert_eq!(pending.candidates.len(), 4);
            assert_eq!(pending.remote_sdp.as_ref().unwrap().1, "sdp-500");
        }
        assert_eq!(scheduler.snapshot().depth, 0);
        scheduler.close();
    }

    #[test]
    fn validate_hello_accepts_matching_token_and_proto() {
        let op = InboundOp::Hello {
            proto: PROTO_VERSION,
            token: "good".into(),
            local_only: false,
        };
        assert!(matches!(validate_hello(&op, "good"), HelloResult::Accept));
    }

    #[test]
    fn validate_hello_rejects_bad_token() {
        let op = InboundOp::Hello {
            proto: PROTO_VERSION,
            token: "bad".into(),
            local_only: true,
        };
        assert!(matches!(
            validate_hello(&op, "good"),
            HelloResult::RejectToken
        ));
    }

    #[test]
    fn validate_hello_rejects_proto_mismatch() {
        let op = parse_inbound(r#"{"op":"hello","proto":99,"token":"good"}"#).unwrap();
        assert!(matches!(
            validate_hello(&op, "good"),
            HelloResult::RejectProto
        ));
    }

    #[test]
    fn audio_out_enqueue_preserves_samples_for_selected_output_playback() {
        let playback = Arc::new(Mutex::new(PlaybackRing::new(8)));
        let first = [0.25, -0.25, 0.5, -0.5];
        assert!(enqueue_audio_out(&playback, &first));

        let second = [0.75, -0.75];
        assert!(enqueue_audio_out(&playback, &second));

        let rejected = [1.0; 12];
        assert!(!enqueue_audio_out(&playback, &rejected));

        let mut ring = playback.lock().unwrap();
        assert_eq!(ring.pop_stereo(), Some((0.25, -0.25)));
        assert_eq!(ring.pop_stereo(), Some((0.5, -0.5)));
        assert_eq!(ring.pop_stereo(), Some((0.75, -0.75)));
        assert_eq!(ring.pop_stereo(), None);
    }

    #[test]
    fn validate_hello_rejects_non_hello() {
        let op = parse_inbound(r#"{"op":"start"}"#).unwrap();
        assert!(matches!(
            validate_hello(&op, "good"),
            HelloResult::RejectToken
        ));
    }

    #[test]
    fn producer_lifecycle_restarts_only_for_live_changes() {
        let mut lifecycle = ProducerLifecycle::new(false);
        assert_eq!(lifecycle.select(Some("mic-a".into())), ProducerAction::None);
        assert_eq!(lifecycle.start(), ProducerAction::Start);
        assert_eq!(lifecycle.start(), ProducerAction::None);
        assert_eq!(
            lifecycle.select(Some("mic-b".into())),
            ProducerAction::Restart
        );
        assert_eq!(lifecycle.select(Some("mic-b".into())), ProducerAction::None);
        assert_eq!(lifecycle.set_synthetic(true), ProducerAction::Restart);
        assert_eq!(lifecycle.set_synthetic(true), ProducerAction::None);
        assert_eq!(lifecycle.stop(), ProducerAction::Stop);
        assert_eq!(lifecycle.stop(), ProducerAction::None);
        assert_eq!(lifecycle.set_synthetic(false), ProducerAction::None);
        assert_eq!(lifecycle.start(), ProducerAction::Start);
    }

    #[test]
    fn atomic_source_configuration_preserves_running_stream_when_unchanged() {
        let mut lifecycle = ProducerLifecycle::new(false);
        assert_eq!(
            lifecycle.configure(Some("hfp-input".into()), false),
            ProducerAction::None
        );
        assert_eq!(lifecycle.start(), ProducerAction::Start);
        assert_eq!(
            lifecycle.configure(Some("hfp-input".into()), false),
            ProducerAction::None
        );
        assert_eq!(lifecycle.start(), ProducerAction::None);
        assert_eq!(
            lifecycle.configure(Some("other-input".into()), false),
            ProducerAction::Restart
        );
        assert_eq!(
            lifecycle.configure(Some("other-input".into()), true),
            ProducerAction::Restart
        );
    }

    #[test]
    fn default_playback_request_identity_is_separate_from_hfp_override() {
        let requested = Some(String::new());
        let playback_override = Some("paired-hfp-output".to_string());
        let (native, identity) = playback_route_selection(&requested, &playback_override);
        assert_eq!(native.as_deref(), Some("paired-hfp-output"));
        assert_eq!(identity.as_deref(), Some(""));

        let explicit = Some("requested-output".to_string());
        let (native, identity) = playback_route_selection(&explicit, &None);
        assert_eq!(native, explicit);
        assert_eq!(identity.as_deref(), Some("requested-output"));
    }

    #[test]
    fn unchanged_normal_playback_request_does_not_restart_output() {
        assert!(playback_request_changed(&None, "", &None));
        assert!(!playback_request_changed(&Some(String::new()), "", &None));
        assert!(!playback_request_changed(
            &Some("speaker".to_string()),
            "speaker",
            &None
        ));
        assert!(playback_request_changed(
            &Some(String::new()),
            "",
            &Some("paired-hfp-output".to_string())
        ));
    }
    #[test]
    fn hfp_route_cache_reuses_only_exact_live_route_classification() {
        let request = HfpRouteRequest {
            input_id: "input".to_string(),
            output_id: "output".to_string(),
            synthetic: false,
            capture_active: true,
        };
        let plan = HfpRoutePlan {
            playback_override: "paired-output".to_string(),
        };
        let mut cache = HfpRouteCache::default();
        assert_eq!(cache.lookup(&request), None);
        cache.store(request.clone(), Some(plan.clone()));
        assert_eq!(cache.lookup(&request), Some(Some(plan)));
        assert_eq!(
            cache.lookup(&HfpRouteRequest {
                output_id: "other-output".to_string(),
                ..request.clone()
            }),
            None
        );
        cache.clear();
        assert_eq!(cache.lookup(&request), None);
    }

    #[test]
    fn hfp_resume_decisions_are_generation_safe_and_timeout_bounded() {
        let now = Instant::now();
        let deadline = now + Duration::from_millis(100);
        assert_eq!(
            hfp_resume_decision(7, 7, false, now, deadline),
            HfpResumeDecision::Pending
        );
        assert_eq!(
            hfp_resume_decision(8, 7, true, now, deadline),
            HfpResumeDecision::Stale
        );
        assert_eq!(
            hfp_resume_decision(7, 7, true, now, deadline),
            HfpResumeDecision::FirstCallback
        );
        assert_eq!(
            hfp_resume_decision(7, 7, false, deadline, deadline),
            HfpResumeDecision::Timeout
        );

        let mut transition = HfpTransitionState::default();
        let stale = transition.begin();
        let current = transition.begin();
        assert!(!transition.complete(stale));
        assert!(transition.pending);
        assert!(transition.complete(current));
        assert!(!transition.pending);
    }

    #[test]
    fn stopped_hfp_route_releases_capture_before_clearing_override() {
        assert!(stop_capture_before_clearing_override(
            true,
            CaptureMode::Stopped
        ));
        assert!(!stop_capture_before_clearing_override(
            true,
            CaptureMode::Warm
        ));
        assert!(!stop_capture_before_clearing_override(
            false,
            CaptureMode::Stopped
        ));
    }

    #[test]
    fn capture_producer_stop_clears_stale_frames_and_can_restart() {
        let listener = bind_loopback().unwrap();
        let port = listener.local_addr().unwrap().port();
        let client = TcpStream::connect(("127.0.0.1", port)).unwrap();
        let (server, _) = listener.accept().unwrap();
        let (ring_producer, ring_consumer) = capture_frame_ring(RING_CAPACITY);
        let diagnostics = Arc::new(CaptureDiagnostics::default());
        let (media_tx, _media_rx) = std::sync::mpsc::sync_channel(64);
        let mut producer = CaptureProducer::new(
            true,
            ring_producer,
            ring_consumer.clone(),
            Arc::new(AtomicU64::new(0)),
            Arc::new(Mutex::new(server)),
            Arc::new(AecTiming::default()),
            diagnostics.clone(),
            media_tx,
        );

        producer.start().unwrap();
        for _ in 0..100 {
            if ring_consumer.len() > 0 {
                break;
            }
            std::thread::sleep(Duration::from_millis(5));
        }
        assert!(ring_consumer.len() > 0);
        assert_eq!(
            diagnostics
                .snapshot(monotonic_ns(), 1, RING_CAPACITY as u64, 0, 0)
                .stream_generation,
            1
        );
        producer.warm().unwrap();
        producer.start().unwrap();
        std::thread::sleep(Duration::from_millis(30));
        assert_eq!(
            diagnostics
                .snapshot(monotonic_ns(), 1, RING_CAPACITY as u64, 0, 0)
                .stream_generation,
            1,
            "warm capture must stay open when transmission starts"
        );
        producer.stop().unwrap();
        assert_eq!(ring_consumer.len(), 0);

        producer.start().unwrap();
        for _ in 0..100 {
            if ring_consumer.len() > 0 {
                break;
            }
            std::thread::sleep(Duration::from_millis(5));
        }
        assert!(ring_consumer.len() > 0);
        assert_eq!(
            diagnostics
                .snapshot(monotonic_ns(), 1, RING_CAPACITY as u64, 0, 0)
                .stream_generation,
            2
        );
        producer.stop().unwrap();
        drop(client);
    }

    #[test]
    fn receive_only_session_is_ready_without_starting_or_enumerating_capture() {
        let listener = bind_loopback().unwrap();
        let port = listener.local_addr().unwrap().port();
        let cfg = ServerConfig {
            handshake_path: std::env::temp_dir().join("unused-receive-only-hs.json"),
            token: "listen-only".to_string(),
            synthetic: false,
            owner_pid: None,
            hard_exit_on_disconnect: false,
        };
        let server = std::thread::spawn(move || {
            let stream = accept_single(&listener).unwrap();
            run_session(stream, &cfg).unwrap();
        });

        let mut client = TcpStream::connect(("127.0.0.1", port)).unwrap();
        client
            .set_read_timeout(Some(Duration::from_secs(5)))
            .unwrap();
        client
            .write_all(&encode_control(
                &serde_json::json!({"op":"hello","proto":PROTO_VERSION,"token":"listen-only"})
                    .to_string(),
            ))
            .unwrap();
        let mut reader = BufReader::new(client.try_clone().unwrap());
        match read_frame(&mut reader).unwrap() {
            Frame::Control(json) => {
                let ready: serde_json::Value = serde_json::from_str(&json).unwrap();
                assert_eq!(ready["op"], "ready");
                assert_eq!(ready["devices"].as_array().unwrap().len(), 0);
            }
            other => panic!("expected ready, got {other:?}"),
        }

        // Never send select-device or start. Control/RTC readiness and heartbeat must remain
        // independent of microphone presence, permission, and platform capture APIs.
        client
            .write_all(&encode_control(r#"{"op":"ping"}"#))
            .unwrap();
        let mut got_pong = false;
        for _ in 0..10 {
            if let Frame::Control(json) = read_frame(&mut reader).unwrap() {
                let message: serde_json::Value = serde_json::from_str(&json).unwrap();
                if message["op"] == "pong" {
                    got_pong = true;
                    break;
                }
            }
        }
        assert!(got_pong, "receive-only session never answered ping");

        drop(reader);
        drop(client);
        server.join().unwrap();
    }

    #[test]
    fn synthetic_session_handshakes_pings_and_emits_level() {
        let listener = bind_loopback().unwrap();
        let port = listener.local_addr().unwrap().port();
        let cfg = ServerConfig {
            handshake_path: std::env::temp_dir().join("unused-hs.json"),
            token: "tok123".to_string(),
            synthetic: true,
            owner_pid: None,
            hard_exit_on_disconnect: false,
        };
        let server = std::thread::spawn(move || {
            let stream = accept_single(&listener).unwrap();
            run_session(stream, &cfg).ok();
        });

        let mut client = std::net::TcpStream::connect(("127.0.0.1", port)).unwrap();
        client.set_nodelay(true).ok();

        client
            .write_all(&encode_control(
                &serde_json::json!({"op":"hello","proto":PROTO_VERSION,"token":"tok123"})
                    .to_string(),
            ))
            .unwrap();

        let mut reader = std::io::BufReader::new(client.try_clone().unwrap());
        match read_frame(&mut reader).unwrap() {
            Frame::Control(s) => {
                let v: serde_json::Value = serde_json::from_str(&s).unwrap();
                assert_eq!(v["op"], "ready");
                assert_eq!(v["format"]["rate"], 48_000);
                assert_eq!(v["devices"][0]["id"], "synthetic-tone");
            }
            other => panic!("expected ready, got {other:?}"),
        }

        client
            .write_all(&encode_control(
                r#"{"op":"select-device","id":"synthetic-tone"}"#,
            ))
            .unwrap();
        client
            .write_all(&encode_control(r#"{"op":"ping"}"#))
            .unwrap();
        client
            .write_all(&encode_control(r#"{"op":"warm"}"#))
            .unwrap();

        let mut got_pong = false;
        let mut got_warm_callback = false;
        let mut warm_generation = 0;
        let mut got_level_while_warm = false;
        for _ in 0..400 {
            match read_frame(&mut reader).unwrap() {
                Frame::Control(s) => {
                    let v: serde_json::Value = serde_json::from_str(&s).unwrap();
                    if v["op"] == "pong" {
                        got_pong = true;
                        assert!(v["capTs"].as_u64().unwrap() > 0);
                    }
                    if v["op"] == "level" {
                        got_level_while_warm = true;
                    }
                    if v["op"] == "media-state"
                        && v["direction"] == "capture"
                        && v["state"] == "first-callback"
                    {
                        got_warm_callback = true;
                        warm_generation = v["stream_generation"].as_u64().unwrap();
                    }
                }
                Frame::Audio(_) => {}
                Frame::AudioOut(_) => {}
            }
            if got_pong && got_warm_callback {
                break;
            }
        }
        assert!(got_pong, "never got pong");
        assert!(got_warm_callback, "warm capture never produced a callback");
        assert!(
            !got_level_while_warm,
            "warm capture emitted transmit telemetry"
        );

        client
            .write_all(&encode_control(r#"{"op":"start"}"#))
            .unwrap();
        let mut got_level = false;
        let mut start_reused_warm_stream = false;
        for _ in 0..400 {
            match read_frame(&mut reader).unwrap() {
                Frame::Control(s) => {
                    let v: serde_json::Value = serde_json::from_str(&s).unwrap();
                    if v["op"] == "level" {
                        got_level = true;
                        assert!(v["peak"].is_number());
                        assert!(v["speaking"].is_boolean());
                    }
                    if v["op"] == "media-state"
                        && v["direction"] == "capture"
                        && v["state"] == "command-accepted"
                        && v["action"] == "start"
                    {
                        start_reused_warm_stream = !v["changed"].as_bool().unwrap()
                            && v["stream_generation"].as_u64().unwrap() == warm_generation;
                    }
                }
                Frame::Audio(_) => {}
                Frame::AudioOut(_) => {}
            }
            if got_level && start_reused_warm_stream {
                break;
            }
        }
        assert!(got_level, "never got level after warm capture transmitted");
        assert!(
            start_reused_warm_stream,
            "Push To Talk start reopened the warm capture stream"
        );

        client
            .write_all(&encode_control(r#"{"op":"stop"}"#))
            .unwrap();
        drop(reader);
        drop(client);
        server.join().unwrap();
    }

    #[test]
    fn authenticated_control_reader_does_not_keep_the_hello_timeout() {
        let listener = bind_loopback().unwrap();
        let mut client = TcpStream::connect(listener.local_addr().unwrap()).unwrap();
        let stream = accept_single(&listener).unwrap();
        let cfg = ServerConfig {
            handshake_path: PathBuf::new(),
            token: "idle".to_string(),
            synthetic: true,
            owner_pid: None,
            hard_exit_on_disconnect: false,
        };
        let hello = serde_json::json!({"op":"hello","proto":PROTO_VERSION,"token":cfg.token});
        client
            .write_all(&encode_control(&hello.to_string()))
            .unwrap();

        let (reader, _) = authenticate_session(&stream, &cfg).unwrap().unwrap();
        assert_eq!(reader.get_ref().read_timeout().unwrap(), None);
    }

    #[test]
    fn session_rejects_bad_token_then_closes() {
        let listener = bind_loopback().unwrap();
        let port = listener.local_addr().unwrap().port();
        let cfg = ServerConfig {
            handshake_path: std::env::temp_dir().join("unused-hs2.json"),
            token: "right".to_string(),
            synthetic: true,
            owner_pid: None,
            hard_exit_on_disconnect: false,
        };
        let server = std::thread::spawn(move || {
            let stream = accept_single(&listener).unwrap();
            run_session(stream, &cfg).ok();
        });
        let mut client = std::net::TcpStream::connect(("127.0.0.1", port)).unwrap();
        client
            .write_all(&encode_control(
                &serde_json::json!({"op":"hello","proto":PROTO_VERSION,"token":"wrong"})
                    .to_string(),
            ))
            .unwrap();
        let mut reader = std::io::BufReader::new(client.try_clone().unwrap());
        let mut buf = [0u8; 1];
        use std::io::Read;
        let n = reader.read(&mut buf).unwrap_or(0);
        assert_eq!(n, 0, "server should have closed without sending ready");
        server.join().unwrap();
    }

    #[test]
    fn session_rejects_oversized_control_frame_without_allocating() {
        let listener = bind_loopback().unwrap();
        let port = listener.local_addr().unwrap().port();
        let cfg = ServerConfig {
            handshake_path: std::env::temp_dir().join("unused-hs3.json"),
            token: "tok".to_string(),
            synthetic: true,
            owner_pid: None,
            hard_exit_on_disconnect: false,
        };
        let server = std::thread::spawn(move || {
            let stream = accept_single(&listener).unwrap();
            run_session(stream, &cfg).ok();
        });
        let mut client = std::net::TcpStream::connect(("127.0.0.1", port)).unwrap();
        let mut oversized = Vec::new();
        oversized.push(proto::TYPE_CONTROL);
        oversized.extend_from_slice(&((MAX_FRAME_LEN as u32) + 1).to_le_bytes());
        client.write_all(&oversized).unwrap();
        let mut reader = std::io::BufReader::new(client.try_clone().unwrap());
        let mut buf = [0u8; 1];
        use std::io::Read;
        let n = reader.read(&mut buf).unwrap_or(0);
        assert_eq!(
            n, 0,
            "server must close on oversized declared len, never send ready"
        );
        server.join().unwrap();
    }

    #[test]
    fn serve_ignores_unauthorized_first_connector_and_rejects_extra_session() {
        let hs = std::env::temp_dir().join(format!("pc-serve-hs-{}.json", std::process::id()));
        let hs_for_thread = hs.clone();
        let cfg = ServerConfig {
            handshake_path: hs.clone(),
            token: "servetok".to_string(),
            synthetic: true,
            owner_pid: None,
            hard_exit_on_disconnect: false,
        };
        let server = std::thread::spawn(move || {
            serve(cfg).ok();
        });

        let mut port = 0u16;
        for _ in 0..200 {
            if let Ok(body) = std::fs::read_to_string(&hs_for_thread) {
                if let Ok(v) = serde_json::from_str::<serde_json::Value>(&body) {
                    port = v["port"].as_u64().unwrap_or(0) as u16;
                    if port != 0 {
                        break;
                    }
                }
            }
            std::thread::sleep(std::time::Duration::from_millis(10));
        }
        assert_ne!(port, 0, "handshake file never produced a port");

        let mut unauthorized = std::net::TcpStream::connect(("127.0.0.1", port)).unwrap();
        unauthorized
            .write_all(&encode_control(
                &serde_json::json!({"op":"hello","proto":PROTO_VERSION,"token":"wrong"})
                    .to_string(),
            ))
            .unwrap();
        let mut unauthorized_reader = BufReader::new(unauthorized.try_clone().unwrap());
        let mut unauthorized_probe = [0u8; 1];
        use std::io::Read;
        assert_eq!(
            unauthorized_reader
                .read(&mut unauthorized_probe)
                .unwrap_or(0),
            0,
            "unauthorized connector should close without claiming the helper"
        );
        drop(unauthorized_reader);
        drop(unauthorized);

        let mut first = std::net::TcpStream::connect(("127.0.0.1", port)).unwrap();
        first
            .write_all(&encode_control(
                &serde_json::json!({"op":"hello","proto":PROTO_VERSION,"token":"servetok"})
                    .to_string(),
            ))
            .unwrap();
        let mut r1 = BufReader::new(first.try_clone().unwrap());
        match read_frame(&mut r1).unwrap() {
            Frame::Control(s) => {
                let v: serde_json::Value = serde_json::from_str(&s).unwrap();
                assert_eq!(v["op"], "ready");
            }
            other => panic!("expected ready, got {other:?}"),
        }

        let second = std::net::TcpStream::connect(("127.0.0.1", port)).unwrap();
        let mut r2 = BufReader::new(second);
        match read_frame(&mut r2).unwrap() {
            Frame::Control(s) => {
                let v: serde_json::Value = serde_json::from_str(&s).unwrap();
                assert_eq!(v["op"], "error");
                assert_eq!(v["code"], "busy");
            }
            other => panic!("expected busy error, got {other:?}"),
        }
        let mut probe = [0u8; 1];
        let n = r2.read(&mut probe).unwrap_or(0);
        assert_eq!(
            n, 0,
            "second connection should close after busy error (EOF)"
        );

        drop(r1);
        drop(first);
        server.join().unwrap();
        std::fs::remove_file(&hs).ok();
    }
}

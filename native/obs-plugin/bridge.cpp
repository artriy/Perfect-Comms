#include "bridge.hpp"
#include <sddl.h>
#include <util/platform.h>
#include <algorithm>
#include <cstring>
#include <stdexcept>
#include <string_view>

namespace pcobs {
namespace {
struct Handle {
    HANDLE value = INVALID_HANDLE_VALUE;
    explicit Handle(HANDLE handle = INVALID_HANDLE_VALUE) : value(handle) {}
    ~Handle() { if (value && value != INVALID_HANDLE_VALUE) CloseHandle(value); }
    Handle(const Handle &) = delete;
    Handle &operator=(const Handle &) = delete;
};
struct ConnectionIssue {
    std::string_view message;
    DWORD code = ERROR_SUCCESS;
    bool operator==(const ConnectionIssue &) const = default;
};
constexpr ConnectionIssue waiting{"Waiting for Perfect Comms. Enable OBS Recording Integration and join voice in an online lobby."};
constexpr std::string_view authentication_failed =
    "Perfect Comms bridge authentication failed. Run OBS and Among Us as the same Windows user, both without administrator privileges.";
ConnectionIssue pipe_issue(DWORD error)
{
    switch (error) {
    case ERROR_FILE_NOT_FOUND:
    case ERROR_PATH_NOT_FOUND:
    case ERROR_BROKEN_PIPE:
    case ERROR_PIPE_NOT_CONNECTED:
    case ERROR_NO_DATA:
        return waiting;
    case ERROR_PIPE_BUSY:
        return {"Perfect Comms bridge is busy. Close the other OBS instance. Only one OBS instance can connect.", error};
    case ERROR_ACCESS_DENIED:
        return {"Access denied. Run OBS and Among Us as the same Windows user, both without administrator privileges.", error};
    default:
        return {"Perfect Comms connection failed. Restart Among Us and OBS.", error};
    }
}
DWORD user_token(HANDLE process, std::vector<uint8_t> &user)
{
    Handle token;
    if (!OpenProcessToken(process, TOKEN_QUERY, &token.value)) return GetLastError();
    DWORD bytes = 0;
    if (!GetTokenInformation(token.value, TokenUser, nullptr, 0, &bytes)) {
        const auto error = GetLastError();
        if (error != ERROR_INSUFFICIENT_BUFFER) return error;
    }
    if (!bytes || bytes > 65536) return ERROR_INVALID_DATA;
    user.resize(bytes);
    if (!GetTokenInformation(token.value, TokenUser, user.data(), bytes, &bytes)) return GetLastError();
    return ERROR_SUCCESS;
}
DWORD authenticate(HANDLE pipe, const std::vector<uint8_t> &user)
{
    ULONG process_id = 0;
    if (!GetNamedPipeServerProcessId(pipe, &process_id)) return GetLastError();
    Handle process(OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, process_id));
    if (!process.value) return GetLastError();
    std::vector<uint8_t> server;
    if (const auto error = user_token(process.value, server)) return error;
    return EqualSid(reinterpret_cast<const TOKEN_USER *>(user.data())->User.Sid,
                    reinterpret_cast<const TOKEN_USER *>(server.data())->User.Sid) ? ERROR_SUCCESS : ERROR_ACCESS_DENIED;
}
DWORD transfer(HANDLE pipe, HANDLE shutdown, uint8_t *bytes, DWORD count, bool writing)
{
    Handle event(CreateEventW(nullptr, TRUE, FALSE, nullptr));
    if (!event.value) return GetLastError();
    while (count) {
        OVERLAPPED operation{};
        operation.hEvent = event.value;
        ResetEvent(event.value);
        DWORD transferred = 0;
        BOOL success = writing ? WriteFile(pipe, bytes, count, &transferred, &operation) : ReadFile(pipe, bytes, count, &transferred, &operation);
        if (!success) {
            const auto error = GetLastError();
            if (error != ERROR_IO_PENDING) return error;
            const HANDLE waits[]{shutdown, event.value};
            const auto waited = WaitForMultipleObjects(2, waits, FALSE, writing ? 1000 : 250);
            if (waited != WAIT_OBJECT_0 + 1) {
                const auto reason = waited == WAIT_FAILED ? GetLastError() : waited == WAIT_TIMEOUT ? ERROR_TIMEOUT : ERROR_OPERATION_ABORTED;
                CancelIoEx(pipe, &operation);
                const auto finished = GetOverlappedResult(pipe, &operation, &transferred, TRUE);
                if (!finished || writing || waited != WAIT_TIMEOUT) return reason;
            } else if (!GetOverlappedResult(pipe, &operation, &transferred, FALSE)) return GetLastError();
        }
        if (!transferred) return ERROR_BROKEN_PIPE;
        bytes += transferred;
        count -= transferred;
    }
    return ERROR_SUCCESS;
}
std::string utf8(const std::filesystem::path &path)
{
    const auto value = path.u8string();
    return std::string(reinterpret_cast<const char *>(value.data()), value.size());
}
}
struct Bridge::Queue {
    static constexpr size_t capacity = 2048;
    struct Slot { std::atomic<size_t> sequence{}; Event event{}; };
    std::unique_ptr<Slot[]> slots = std::make_unique<Slot[]>(capacity);
    std::atomic<size_t> enqueue{0};
    size_t dequeue = 0;
    Queue() { for (size_t i = 0; i < capacity; ++i) slots[i].sequence.store(i); }
    bool push(const Event &event)
    {
        auto position = enqueue.load(std::memory_order_relaxed);
        for (unsigned attempt = 0; attempt < 32; ++attempt) {
            auto &slot = slots[position % capacity];
            const auto sequence = slot.sequence.load(std::memory_order_acquire);
            const auto difference = intptr_t(sequence) - intptr_t(position);
            if (difference < 0) return false;
            if (difference == 0 && enqueue.compare_exchange_weak(position, position + 1, std::memory_order_relaxed)) {
                slot.event = event;
                slot.sequence.store(position + 1, std::memory_order_release);
                return true;
            }
            position = enqueue.load(std::memory_order_relaxed);
        }
        return false;
    }
    bool pop(Event &event)
    {
        auto &slot = slots[dequeue % capacity];
        if (slot.sequence.load(std::memory_order_acquire) != dequeue + 1) return false;
        event = slot.event;
        slot.sequence.store(dequeue + capacity, std::memory_order_release);
        ++dequeue;
        return true;
    }
};
Bridge::Bridge() : queue_(std::make_unique<Queue>()), connection_status_(waiting.message)
{
    shutdown_ = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    if (!shutdown_) throw std::runtime_error("Cannot create bridge shutdown event.");
    try {
        writer_ = std::thread([this] { write_stems(); });
        reader_ = std::thread([this] { read_pipe(); });
    } catch (...) {
        stopping_.store(true);
        SetEvent(shutdown_);
        if (writer_.joinable()) writer_.join();
        CloseHandle(shutdown_);
        throw;
    }
}
Bridge::~Bridge()
{
    stopping_.store(true);
    SetEvent(shutdown_);
    if (reader_.joinable()) reader_.join();
    if (writer_.joinable()) {
        CancelSynchronousIo(writer_.native_handle());
        writer_.join();
    }
    for (auto *source : sources_) obs_weak_source_release(source);
    CloseHandle(shutdown_);
}
bool Bridge::post(const Event &event)
{
    if (queue_->push(event)) return true;
    overflow_.store(true);
    return false;
}
void Bridge::set_status(uint8_t state, std::string text, bool refusal)
{
    std::lock_guard lock(status_mutex_);
    refused_ = refusal;
    if (status_state_ == state && status_ == text) return;
    status_state_ = state;
    status_ = std::move(text);
    ++status_revision_;
}
void Bridge::fail(const char *message) { set_status(3, message); }
void Bridge::refuse(const char *message) { set_status(3, message, true); }
void Bridge::stop_stems(const char *message)
{
    Event event;
    event.kind = EventKind::failure;
    const auto length = std::min(std::strlen(message), event.message.size() - 1);
    std::memcpy(event.message.data(), message, length);
    post(event);
}
std::string Bridge::status() const
{
    std::lock_guard lock(status_mutex_);
    if (connection_status_.empty()) return status_;
    if (status_state_ == 3) return status_ + "\n" + connection_status_;
    return connection_status_;
}
std::string Bridge::location() const { std::lock_guard lock(status_mutex_); return location_; }
void Bridge::add_source(obs_source_t *source)
{
    std::lock_guard lock(sources_mutex_);
    auto *weak = obs_source_get_weak_source(source);
    try { sources_.push_back(weak); }
    catch (...) { obs_weak_source_release(weak); throw; }
    has_source_.store(true);
}
void Bridge::remove_source(obs_source_t *source)
{
    std::lock_guard lock(sources_mutex_);
    std::erase_if(sources_, [source](obs_weak_source_t *weak) {
        if (!obs_weak_source_references_source(weak, source)) return false;
        obs_weak_source_release(weak);
        return true;
    });
    has_source_.store(!sources_.empty());
}
bool Bridge::arm_recording()
{
    obs_source_t *source = nullptr;
    {
        std::lock_guard lock(sources_mutex_);
        if (!sources_.empty()) source = obs_weak_source_get_source(sources_.front());
    }
    if (!source) {
        refuse("Add the Perfect Comms source once and keep its Sync Offset at 0 ms before recording.");
        return false;
    }
    if (obs_source_get_sync_offset(source) != 0) {
        obs_source_release(source);
        refuse("Set Perfect Comms Sync Offset to 0 ms in Advanced Audio Properties. Stems require an unshifted source.");
        return false;
    }
    Event arm;
    arm.kind = EventKind::arm;
    arm.mode = mode();
    ++capture_holds_;
    const bool armed = post(arm);
    if (!armed) --capture_holds_;
    obs_source_release(source);
    return armed;
}
void Bridge::combined(const Audio &audio)
{
    obs_source_t *source = nullptr;
    {
        std::lock_guard lock(sources_mutex_);
        if (!sources_.empty()) source = obs_weak_source_get_source(sources_.front());
    }
    if (!source) return;
    if (obs_source_get_sync_offset(source) != 0) {
        fail("Set Perfect Comms Sync Offset to 0 ms in Advanced Audio Properties. Stems require an unshifted source.");
    }
    obs_source_audio output{};
    output.data[0] = reinterpret_cast<const uint8_t *>(audio.samples.data());
    output.frames = audio.frames;
    output.speakers = SPEAKERS_STEREO;
    output.format = AUDIO_FORMAT_FLOAT;
    output.samples_per_sec = sample_rate;
    output.timestamp = audio.timestamp;
    obs_source_output_audio(source, &output);
    obs_source_release(source);
}
void Bridge::read_pipe()
{
    ConnectionIssue last_issue = waiting;
    ConnectionIssue last_warning{};
    uint64_t next_warning = 0;
    const auto report = [&](ConnectionIssue issue) {
        if (issue == last_issue) return;
        last_issue = issue;
        std::string text(issue.message);
        if (issue.code) text += " Win32 error " + std::to_string(issue.code) + ".";
        if (!text.empty() && issue != waiting && (issue != last_warning || os_gettime_ns() >= next_warning)) {
            blog(LOG_WARNING, "[Perfect Comms] %s", text.c_str());
            last_warning = issue;
            next_warning = os_gettime_ns() + 10000000000ULL;
        }
        std::lock_guard lock(status_mutex_);
        connection_status_ = std::move(text);
    };
    bool greeted = false;
    try {
        std::vector<uint8_t> user;
        std::wstring pipe_name;
        uint64_t connection = 0;
        std::vector<uint8_t> bytes(max_message);
        for (; !stopping_.load(); WaitForSingleObject(shutdown_, 250)) {
            if (!has_source()) {
                report(waiting);
                continue;
            }
            if (pipe_name.empty()) {
                LPWSTR sid = nullptr;
                auto error = user_token(GetCurrentProcess(), user);
                if (!error && !ConvertSidToStringSidW(reinterpret_cast<const TOKEN_USER *>(user.data())->User.Sid, &sid))
                    error = GetLastError();
                if (error) {
                    report({authentication_failed, error});
                    continue;
                }
                const std::unique_ptr<wchar_t, decltype(&LocalFree)> storage(sid, LocalFree);
                pipe_name = std::wstring(L"\\\\.\\pipe\\PerfectComms.OBS.") + sid;
            }
            Handle pipe(CreateFileW(pipe_name.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING,
                                    FILE_FLAG_OVERLAPPED | SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION, nullptr));
            if (pipe.value == INVALID_HANDLE_VALUE) {
                report(pipe_issue(GetLastError()));
                continue;
            }
            if (const auto error = authenticate(pipe.value, user)) {
                report({authentication_failed, error});
                continue;
            }
            const auto hello_deadline = os_gettime_ns() + 2000000000ULL;
            uint64_t idle_deadline = 0;
            uint64_t sent_revision = 0;
            uint64_t combined_timestamp = 0;
            ConnectionIssue issue = waiting;
            DWORD error = ERROR_SUCCESS;
            while (!stopping_.load()) {
                if (has_source()) idle_deadline = 0;
                else if (!idle_deadline) idle_deadline = os_gettime_ns() + 1000000000ULL;
                else if (!capture_holds_.load() && os_gettime_ns() >= idle_deadline) break;
                if (greeted) {
                    std::array<uint8_t, 1032> reply;
                    uint32_t length = 0;
                    {
                        std::lock_guard lock(status_mutex_);
                        if (greeted_connection_ == connection && status_revision_ != sent_revision) {
                            const auto size = std::min<size_t>(status_.size(), 1024);
                            length = uint32_t(4 + size);
                            std::memcpy(reply.data(), &length, 4);
                            reply[4] = 3;
                            reply[5] = status_state_;
                            reply[6] = uint8_t(size);
                            reply[7] = uint8_t(size >> 8);
                            std::memcpy(reply.data() + 8, status_.data(), size);
                            sent_revision = status_revision_;
                        }
                    }
                    if (length) {
                        report({});
                        error = transfer(pipe.value, shutdown_, reply.data(), length + 4, true);
                        if (error) break;
                    }
                } else if (os_gettime_ns() >= hello_deadline) {
                    issue = {"Perfect Comms handshake timed out. Restart Among Us and check that the mod and OBS plugin match."};
                    break;
                }
                DWORD available = 0;
                uint32_t length = 0;
                if (!PeekNamedPipe(pipe.value, greeted ? nullptr : &length, greeted ? 0 : 4, nullptr, &available, nullptr)) {
                    error = GetLastError();
                    break;
                }
                if (!available || (!greeted && (available < 4 || (length <= max_message && available - 4 < length)))) {
                    WaitForSingleObject(shutdown_, 10);
                    continue;
                }
                error = transfer(pipe.value, shutdown_, reinterpret_cast<uint8_t *>(&length), 4, false);
                if (error) break;
                if (!length || length > max_message) {
                    issue = {"Perfect Comms sent an invalid message length. Check that the mod and OBS plugin match."};
                    break;
                }
                error = transfer(pipe.value, shutdown_, bytes.data(), length, false);
                if (error) break;
                Hello hello;
                Audio audio;
                if (!parse_message(std::span(bytes.data(), length), hello, audio) || (!greeted && bytes[0] != 1)) {
                    issue = {"Perfect Comms sent malformed audio or protocol data. Check that the mod and OBS plugin match."};
                    break;
                }
                Event event;
                if (bytes[0] == 1) {
                    if (!greeted) ++connection;
                    mode_.store(hello.mode);
                    event.kind = EventKind::hello;
                    event.mode = hello.mode;
                    event.audio.connection = connection;
                    if (!post(event)) break;
                    greeted = true;
                } else {
                    const auto now = os_gettime_ns();
                    if (audio.timestamp > now + 1000000000ULL || now > audio.timestamp + 10000000000ULL ||
                        (!audio.track && audio.timestamp < combined_timestamp)) {
                        issue = {"Perfect Comms sent an invalid audio timestamp. Restart Among Us and OBS."};
                        break;
                    }
                    audio.connection = connection;
                    if (!audio.track) {
                        combined_timestamp = audio.timestamp;
                        combined(audio);
                        event.kind = EventKind::watermark;
                        event.clock.absolute = audio.timestamp;
                        if (!post(event)) break;
                    }
                    else { event.kind = EventKind::audio; event.audio = audio; if (!post(event)) break; }
                }
            }
            if (stopping_.load()) break;
            if (greeted) {
                greeted = false;
                Event event;
                event.kind = EventKind::disconnected;
                post(event);
            }
            report(error ? pipe_issue(error) : issue);
        }
    } catch (const std::exception &) {
        if (greeted) {
            Event event;
            event.kind = EventKind::disconnected;
            post(event);
        }
        report({"Perfect Comms bridge stopped unexpectedly. Restart OBS."});
    }
}
void Bridge::write_stems()
{
    try {
        StemWriter writer(shutdown_, {
            [this] { return greeted_connection_ != 0; },
            [this] { std::lock_guard lock(status_mutex_); return status_state_; },
            [this] { std::lock_guard lock(status_mutex_); return refused_; },
            [this](uint8_t state, std::string text) { set_status(state, std::move(text)); },
            [this](const std::filesystem::path &directory) { std::lock_guard lock(status_mutex_); location_ = utf8(directory); }});
        unsigned handled_arms = 0;
        while (!stopping_.load()) {
            if (handled_arms && !writer.needs_audio()) {
                capture_holds_.fetch_sub(handled_arms);
                handled_arms = 0;
            }
            try {
                if (overflow_.exchange(false)) throw std::runtime_error("Voice stem writer queue overflowed. Recording stems stopped.");
                writer.expire(os_gettime_ns());
                Event event;
                if (!queue_->pop(event)) {
                    WaitForSingleObject(shutdown_, 5);
                    continue;
                }
                if (event.kind == EventKind::arm) ++handled_arms;
                if (event.kind == EventKind::disconnected) {
                    std::lock_guard lock(status_mutex_);
                    greeted_connection_ = 0;
                }
                writer.handle(event, os_gettime_ns());
                if (event.kind == EventKind::hello) {
                    std::lock_guard lock(status_mutex_);
                    greeted_connection_ = event.audio.connection;
                }
            } catch (const std::exception &error) {
                if (stopping_.load()) break;
                writer.fail(error.what());
            }
        }
        writer.abandon();
    } catch (const std::exception &error) {
        try { fail(error.what()); } catch (...) { blog(LOG_ERROR, "[Perfect Comms] Voice stem writer initialization failed."); }
    } catch (...) {
        try { fail("Voice stem writer failed unexpectedly."); } catch (...) { blog(LOG_ERROR, "[Perfect Comms] Voice stem writer failed."); }
    }
}
}

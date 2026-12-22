#include <windows.h>
#include <obs.h>
#include <util/platform.h>
#include <array>
#include <atomic>
#include <chrono>
#include <cstring>
#include <filesystem>
#include <iostream>
#include <memory>
#include <stdexcept>
#include <string>
#include <string_view>
#include <thread>

using namespace std::chrono_literals;

static void require(bool value, const char *message)
{
    if (!value) throw std::runtime_error(message);
}

static void await(auto condition, const char *message)
{
    const auto deadline = std::chrono::steady_clock::now() + 5s;
    while (!condition()) {
        require(std::chrono::steady_clock::now() < deadline, message);
        std::this_thread::sleep_for(10ms);
    }
}

static void load_plugin()
{
    require(obs_get_version() == LIBOBS_API_VER, "Wrong OBS runtime");
    obs_module_failure_info failures{};
#if LIBOBS_API_MAJOR_VER >= 33
    obs_runtime_module_info modern{{"../../plugins/%module%", "../../plugins/%module%/data"}, OBS_MODULE_TYPE_PLUGIN};
    obs_load_plugins(&modern, &failures);
    require(!failures.count, "OBS could not load the modern plugin directory");
    obs_module_failure_info_free(&failures);
    obs_runtime_module_info legacy{{"../../obs-plugins/64bit/", "../../data/obs-plugins/%module%"}, OBS_MODULE_TYPE_LEGACY_PLUGIN};
    obs_load_plugins(&legacy, &failures);
    const auto expected = "../../plugins/perfect-comms-obs/perfect-comms-obs.dll";
#else
    obs_load_all_modules2(&failures);
    const auto expected = "../../obs-plugins/64bit/perfect-comms-obs.dll";
#endif
    require(!failures.count, "OBS plugin discovery failed");
    obs_module_failure_info_free(&failures);
    auto *module = obs_get_module("perfect-comms-obs");
    require(module && std::filesystem::equivalent(obs_get_module_binary_path(module), expected), "Wrong packaged module path");
#if LIBOBS_API_MAJOR_VER >= 33
    require(!obs_is_legacy_module(module) && !obs_is_core_module(module), "Plugin was not loaded as a modern third-party plugin");
#endif
    int count = 0;
    obs_enum_modules([](void *data, obs_module_t *item) {
        if (std::strcmp(obs_get_module_file_name(item), "perfect-comms-obs.dll") == 0) ++*static_cast<int *>(data);
    }, &count);
    require(count == 1, "Perfect Comms should load exactly once");
    require(obs_get_source_output_flags("perfect_comms_audio") & OBS_SOURCE_AUDIO, "Existing scenes lost their audio source");
    std::cout << "OBS " << obs_get_version_string() << " loaded " << obs_get_module_binary_path(module) << '\n';
}

struct Pipe {
    HANDLE handle;
    explicit Pipe(const std::wstring &name, DWORD access = PIPE_ACCESS_DUPLEX)
        : handle(CreateNamedPipeW(name.c_str(), access | FILE_FLAG_FIRST_PIPE_INSTANCE, PIPE_NOWAIT | PIPE_REJECT_REMOTE_CLIENTS,
                                  1, 65536, 4096, 0, nullptr))
    {
        require(handle != INVALID_HANDLE_VALUE, "Cannot reserve test pipe. Close the voice helper first");
    }
    ~Pipe() { CloseHandle(handle); }
    Pipe(const Pipe &) = delete;
    Pipe &operator=(const Pipe &) = delete;
    void accept()
    {
        await([&] {
            if (ConnectNamedPipe(handle, nullptr)) return false;
            const auto error = GetLastError();
            if (error == ERROR_PIPE_LISTENING) return false;
            require(error == ERROR_PIPE_CONNECTED, "Pipe accept failed");
            ULONG pid = 0;
            require(GetNamedPipeClientProcessId(handle, &pid) && pid == GetCurrentProcessId(), "Unexpected client on test pipe");
            return true;
        }, "OBS did not connect to the voice helper");
    }
    void send(const auto &packet)
    {
        DWORD written = 0;
        require(WriteFile(handle, packet.data(), DWORD(packet.size()), &written, nullptr) && written == packet.size(),
                "Voice packet was not delivered");
    }
    void greet()
    {
        accept();
        send(std::array<uint8_t, 16>{12,0,0,0,1,1,0,0,0,0,0x80,0xbb,0,0,2,0});
        std::array<uint8_t, 1032> response{};
        DWORD count = 0;
        await([&] { return ReadFile(handle, response.data(), DWORD(response.size()), &count, nullptr) && count > 0; },
              "Bridge did not reply to the greeting");
        require(count >= 8 && response[4] == 3 && response[5] == 0 &&
                std::string_view(reinterpret_cast<char *>(response.data() + 8), count - 8).starts_with("Ready"),
                "Bridge sent a stale status instead of recording readiness");
    }
};

static void test_bridge(const std::wstring &name)
{
    const obs_audio_info audio{48000, SPEAKERS_STEREO};
    require(obs_reset_audio(&audio), "OBS audio initialization failed");
    std::atomic<bool> received = false;
#if LIBOBS_API_MAJOR_VER >= 33
    auto busy = std::make_unique<Pipe>(name);
    const auto other = CreateFileW(name.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING, 0, nullptr);
    require(other != INVALID_HANDLE_VALUE, "Could not occupy the only client slot");
#endif
    std::unique_ptr<obs_source_t, decltype(&obs_source_release)> source(
        obs_source_create("perfect_comms_audio", "Voice", nullptr, nullptr), obs_source_release);
    require(source != nullptr, "Cannot create Perfect Comms source");
    std::unique_ptr<obs_properties_t, decltype(&obs_properties_destroy)> props(obs_source_properties(source.get()), obs_properties_destroy);
    require(props != nullptr, "Source properties unavailable");
    auto *status = obs_properties_get(props.get(), "status");
    auto *refresh = obs_properties_get(props.get(), "refresh");
    require(status && refresh, "Source connection diagnostics unavailable");
    auto wait_for = [&](const char *text) {
        await([&] {
            require(obs_property_button_clicked(refresh, source.get()), "Cannot refresh source properties");
            return std::strstr(obs_property_description(status), text) != nullptr;
        }, text);
        std::cout << obs_property_description(status) << '\n';
    };
#if LIBOBS_API_MAJOR_VER >= 33
    wait_for("is busy");
    CloseHandle(other);
    busy.reset();
    wait_for("online lobby");
    {
        Pipe denied(name, PIPE_ACCESS_INBOUND);
        wait_for("Access denied");
    }
    {
        Pipe stalled(name);
        stalled.accept();
        DWORD available = 0;
        await([&] {
            if (!PeekNamedPipe(stalled.handle, nullptr, 0, nullptr, &available, nullptr)) return true;
            require(!available, "Client reported ready without a greeting");
            return false;
        }, "A silent helper held the connection indefinitely");
        wait_for("handshake timed out");
    }
#endif
    Pipe pipe(name);
    pipe.greet();
    wait_for("Ready");
    auto capture = [](void *data, obs_source_t *, const audio_data *samples, bool) {
        if (samples->frames && samples->data[0] && samples->data[1] &&
            *reinterpret_cast<const float *>(samples->data[0]) == 0.25f &&
            *reinterpret_cast<const float *>(samples->data[1]) == -0.5f)
            static_cast<std::atomic<bool> *>(data)->store(true);
    };
    obs_source_add_audio_capture_callback(source.get(), capture, &received);
    std::array<uint8_t, 22 + 960 * 8> packet{};
    const uint32_t length = uint32_t(packet.size() - 4);
    std::memcpy(packet.data(), &length, 4);
    packet[4] = 2;
    const auto timestamp = os_gettime_ns();
    std::memcpy(packet.data() + 5, &timestamp, 8);
    const uint16_t frames = 960;
    std::memcpy(packet.data() + 20, &frames, 2);
    const float stereo[]{0.25f, -0.5f};
    for (size_t i = 22; i < packet.size(); i += 8) std::memcpy(packet.data() + i, stereo, 8);
    pipe.send(packet);
    await([&] { return received.load(); }, "No stereo audio reached the OBS source");
    obs_source_remove_audio_capture_callback(source.get(), capture, &received);
    require(DisconnectNamedPipe(pipe.handle), "Could not disconnect the first client");
    pipe.greet();
    wait_for("Ready");
    props.reset();
    source.reset();
    obs_wait_for_destroy_queue();
    await([&] {
        DWORD available = 0;
        return !PeekNamedPipe(pipe.handle, nullptr, 0, nullptr, &available, nullptr) && GetLastError() == ERROR_BROKEN_PIPE;
    }, "Removing the last source did not release the idle bridge");
    std::cout << "Stereo audio, reconnect and source removal passed\n";
}

int wmain(int argc, wchar_t **argv)
{
    try {
        require(argc == 2, "Expected the current Windows user SID");
        require(obs_startup("en-US", nullptr, nullptr), "OBS initialization failed");
        load_plugin();
        test_bridge(std::wstring(L"\\\\.\\pipe\\PerfectComms.OBS.") + argv[1]);
        obs_shutdown();
        return 0;
    } catch (const std::exception &error) {
        std::cerr << "OBS integration failed: " << error.what() << '\n';
        if (obs_initialized()) obs_shutdown();
        return 1;
    }
}

#pragma once
#include "recording.hpp"
#include <obs.h>
#include <atomic>
#include <functional>
#include <mutex>
#include <thread>
#include <windows.h>

namespace pcobs {
class Bridge {
public:
    Bridge();
    ~Bridge();
    bool post(const Event &event);
    void add_source(obs_source_t *source);
    void remove_source(obs_source_t *source);
    std::string status() const;
    std::string location() const;
    bool has_source() const { return has_source_.load(); }
    bool arm_recording();
    uint8_t mode() const { return mode_.load(); }
    void fail(const char *message);
    void refuse(const char *message);
    void stop_stems(const char *message);
private:
    struct Queue;
    std::unique_ptr<Queue> queue_;
    std::thread reader_;
    std::thread writer_;
    HANDLE shutdown_ = nullptr;
    std::atomic<bool> stopping_{false};
    std::atomic<bool> overflow_{false};
    std::atomic<uint8_t> mode_{0};
    mutable std::mutex status_mutex_;
    std::string connection_status_;
    std::string status_;
    uint64_t greeted_connection_ = 0;
    std::string location_;
    uint8_t status_state_ = 0;
    uint64_t status_revision_ = 1;
    bool refused_ = false;
    std::mutex sources_mutex_;
    std::vector<obs_weak_source_t *> sources_;
    std::atomic<bool> has_source_{false};
    std::atomic<unsigned> capture_holds_{0};
    void set_status(uint8_t state, std::string text, bool refusal = false);
    void read_pipe();
    void write_stems();
    void combined(const Audio &audio);
};
}

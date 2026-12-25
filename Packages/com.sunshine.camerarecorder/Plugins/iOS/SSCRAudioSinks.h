// GENERATED COPY of Native/Shared/SSCRAudioSinks.h. Do not edit.
// Shared by all platforms. Edit only in Native/Shared, then run the build scripts.
#pragma once

#include "SSCRAudioRing.h"

#include <chrono>
#include <memory>
#include <mutex>
#include <thread>
#include <utility>

/// Lets the audio thread reach a ring through a fixed table, without locks. A handle holds the
/// entry's index and a counter, so a late callback cannot write into a newer recording. A ring is
/// released only when no callback is inside `users`. Lives as long as the process.
class SSCRAudioSinks {
public:
    /// Returns 0 when every sink is in use.
    int Open(std::shared_ptr<SSCRAudioRing> ring) {
        std::lock_guard<std::mutex> lock(_mutex);
        for (int i = 0; i < kCount; i++) {
            Sink &sink = _sinks[i];
            if (sink.taken) continue;
            sink.taken = true;
            sink.ring = std::move(ring);
            int handle = (_next++ & 0xFFFFFF) * kCount + i;
            sink.handle.store(handle);
            return handle;
        }
        return 0;
    }

    /// Does not wait. The ring is released once the last callback has left it.
    void Close(int handle) {
        if (handle <= 0) return;
        Sink &sink = _sinks[handle % kCount];
        sink.handle.store(0);
        std::thread([this, &sink] {
            while (sink.users.load() != 0) std::this_thread::sleep_for(std::chrono::milliseconds(1));
            std::lock_guard<std::mutex> lock(_mutex);
            sink.ring.reset();
            sink.taken = false;
        }).detach();
    }

    /// Audio thread. Does not lock, wait or allocate. A handle that is no longer valid does nothing.
    void Write(int handle, const float *data, int frames, int channels, int sampleRate, int64_t hostNs) {
        if (handle <= 0) return;
        Sink &sink = _sinks[handle % kCount];
        sink.users.fetch_add(1);
        if (sink.handle.load() == handle) sink.ring->Write(data, frames, channels, sampleRate, hostNs);
        sink.users.fetch_sub(1);
    }

private:
    struct Sink {
        std::atomic<int> handle{0};
        std::atomic<int> users{0};
        std::shared_ptr<SSCRAudioRing> ring;
        bool taken = false;  // guarded by _mutex
    };

    static const int kCount = 16;
    Sink _sinks[kCount];
    std::mutex _mutex;
    int _next = 1;  // guarded by _mutex
};

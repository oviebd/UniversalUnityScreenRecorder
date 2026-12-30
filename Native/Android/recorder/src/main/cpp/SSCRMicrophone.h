#pragma once

#include <atomic>
#include <functional>
#include <memory>
#include <string>
#include <thread>

#include "SSCRAudioRing.h"

/// Records the phone's microphone with AAudio on its own thread. Every block gets the time at which
/// it was heard. A microphone that disappears, such as a headset's, is replaced by the next one.
class SSCRMicrophone {
public:
    /// `onProblem` is called on the private thread when no microphone can be opened at the start.
    SSCRMicrophone(std::shared_ptr<SSCRAudioRing> ring, std::function<void(const std::string &)> onProblem);
    /// Waits until the microphone is closed, usually less than a tenth of a second.
    ~SSCRMicrophone();

    SSCRMicrophone(const SSCRMicrophone &) = delete;
    SSCRMicrophone &operator=(const SSCRMicrophone &) = delete;

private:
    void Run();

    const std::shared_ptr<SSCRAudioRing> _ring;
    const std::function<void(const std::string &)> _onProblem;
    std::atomic<bool> _stopped{false};
    std::thread _thread;
};

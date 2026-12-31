#pragma once

#include <atomic>
#include <functional>
#include <memory>
#include <string>
#include <thread>

#include "SSCRApi.h"
#include "SSCRAudioRing.h"

/// Records Windows' default microphone with WASAPI on its own thread. Every block gets the time at
/// which it was heard. A microphone that is unplugged is replaced by the next default one.
class SSCRMicrophone {
public:
    /// `onProblem` is called on the private thread when no microphone can be opened at the start.
    SSCRMicrophone(std::shared_ptr<SSCRAudioRing> ring, std::function<void(SSCRErrorCode, const std::string &)> onProblem);
    /// Waits until the microphone is closed, usually less than a tenth of a second.
    ~SSCRMicrophone();

    SSCRMicrophone(const SSCRMicrophone &) = delete;
    SSCRMicrophone &operator=(const SSCRMicrophone &) = delete;

    /// Windows never asks the user in the name of a desktop app. This reads the privacy settings.
    static SSCRPermission Permission();

private:
    void Run();

    const std::shared_ptr<SSCRAudioRing> _ring;
    const std::function<void(SSCRErrorCode, const std::string &)> _onProblem;
    std::atomic<bool> _stopped{false};
    std::thread _thread;
};

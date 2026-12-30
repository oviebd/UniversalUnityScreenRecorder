#include "SSCRMicrophone.h"

#include <aaudio/AAudio.h>
#include <pthread.h>
#include <time.h>
#include <unistd.h>

#include <vector>

#include "SSCRRecorder.h"

namespace {

const int64_t kReadTimeoutNs = 50 * 1000000;
const int kRetryMs = 1000;

/// Returns null and fills `problem` on failure.
AAudioStream *Open(std::string *problem) {
    AAudioStreamBuilder *builder = nullptr;
    AAudioStream *stream = nullptr;
    aaudio_result_t result = AAudio_createStreamBuilder(&builder);
    if (result == AAUDIO_OK) {
        // The device's own rate is kept, because the timeline converts it.
        AAudioStreamBuilder_setDirection(builder, AAUDIO_DIRECTION_INPUT);
        AAudioStreamBuilder_setFormat(builder, AAUDIO_FORMAT_PCM_I16);
        AAudioStreamBuilder_setChannelCount(builder, 1);
        result = AAudioStreamBuilder_openStream(builder, &stream);
        AAudioStreamBuilder_delete(builder);
    }
    if (result == AAUDIO_OK) result = AAudioStream_requestStart(stream);
    if (result == AAUDIO_OK) return stream;
    if (stream) AAudioStream_close(stream);
    *problem = std::string("The microphone could not be opened (") + AAudio_convertResultToText(result) + ").";
    return nullptr;
}

/// Host time at which the frame with this number was heard.
int64_t HeardAt(AAudioStream *stream, int64_t frame, int count, int rate) {
    int64_t knownFrame = 0, knownNs = 0;
    if (AAudioStream_getTimestamp(stream, CLOCK_MONOTONIC, &knownFrame, &knownNs) == AAUDIO_OK && knownNs > 0)
        return knownNs + (frame - knownFrame) * 1000000000 / rate;
    // Not known in the first moments. The block has just ended.
    return SSCRHostNow() - (int64_t)count * 1000000000 / rate;
}

}  // namespace

SSCRMicrophone::SSCRMicrophone(std::shared_ptr<SSCRAudioRing> ring, std::function<void(const std::string &)> onProblem)
    : _ring(std::move(ring)), _onProblem(std::move(onProblem)), _thread([this] { Run(); }) {}

SSCRMicrophone::~SSCRMicrophone() {
    _stopped = true;
    _thread.join();
}

void SSCRMicrophone::Run() {
    pthread_setname_np(pthread_self(), "SSCR Mic");
    std::vector<int16_t> samples;
    std::vector<float> block;
    bool opened = false;
    while (!_stopped) {
        std::string problem;
        AAudioStream *stream = Open(&problem);
        if (!stream) {
            if (!opened) {
                _onProblem(problem);
                return;
            }
            for (int waited = 0; waited < kRetryMs && !_stopped; waited += 50) usleep(50000);
            continue;
        }
        opened = true;
        const int rate = AAudioStream_getSampleRate(stream);
        const int channels = AAudioStream_getChannelCount(stream);
        const int frames = rate / 100;
        samples.resize((size_t)(frames * channels));
        block.resize(samples.size());
        int64_t position = 0;
        while (!_stopped) {
            aaudio_result_t count = AAudioStream_read(stream, samples.data(), frames, kReadTimeoutNs);
            if (count < 0) break;  // unplugged, or taken by another device
            if (count == 0) continue;
            for (int i = 0; i < count * channels; i++) block[(size_t)i] = samples[(size_t)i] / 32768.0f;
            _ring->Write(block.data(), count, channels, rate, HeardAt(stream, position, count, rate));
            position += count;
        }
        AAudioStream_requestStop(stream);
        AAudioStream_close(stream);
    }
}

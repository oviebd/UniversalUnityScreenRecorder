// GENERATED COPY of Native/Shared/SSCRAudioMixer.h. Do not edit.
// Shared by all platforms. Edit only in Native/Shared, then run the build scripts.
#pragma once

#include "SSCRAudioRing.h"
#include "SSCRAudioTimeline.h"

#include <algorithm>
#include <cmath>
#include <memory>
#include <vector>

/// Mixes the game's sound and the microphone into one stereo stream.
///
/// Every source has its own timeline, because each comes from a device with its own clock and
/// delay. The timelines follow the same recording clock, so samples with the same index belong
/// together. One source at volume 1 passes through unchanged. Not thread safe.
class SSCRAudioMixer {
public:
    explicit SSCRAudioMixer(int sampleRate) : _rate(sampleRate) {}

    /// Call before anything else, once for each source.
    void AddSource(std::shared_ptr<SSCRAudioRing> ring, float volume) {
        _sources.push_back({std::move(ring), volume, SSCRAudioTimeline(_rate)});
        _limit = _sources.size() > 1 || volume > 1;
    }

    /// See SSCRAudioTimeline::SetClock.
    void SetClock(int64_t hostNs, int64_t elapsedNs, bool running) {
        for (Source &source : _sources) source.timeline.SetClock(hostNs, elapsedNs, running);
    }

    /// Takes the sound that arrived up to `untilNs`.
    void Collect(int64_t untilNs) {
        SSCRAudioBlock block;
        for (Source &source : _sources)
            while (source.ring->Read(untilNs, &block, &_block))
                source.timeline.AddBlock(_block.data(), block.frames, block.sampleRate, block.arrivalNs, block.position);
    }

    /// A source that has been quiet for `stallNs` gets silence, so it does not hold back the rest.
    void FillStalls(int64_t nowNs, int64_t stallNs) {
        for (Source &source : _sources)
            if (nowNs - source.timeline.Position() > stallNs) source.timeline.SilenceUntil(nowNs - stallNs / 2);
    }

    /// Host time that every source has reached.
    double Position() const {
        double position = INFINITY;
        for (const Source &source : _sources) position = std::min(position, source.timeline.Position());
        return position;
    }

    /// See SSCRAudioTimeline::Finish.
    void Finish(int64_t elapsedNs) {
        for (Source &source : _sources) source.timeline.Finish(elapsedNs);
    }

    int64_t ReadyFrames() const {
        int64_t frames = INT64_MAX;
        for (const Source &source : _sources) frames = std::min(frames, source.timeline.ReadyFrames());
        return _sources.empty() ? 0 : frames;
    }

    /// Mixes and removes up to ReadyFrames. The result is valid until the next call.
    const float *Take(int64_t frames) {
        _mixed.assign((size_t)frames * 2, 0.0f);
        for (Source &source : _sources) {
            const float *in = source.timeline.Ready();
            for (size_t i = 0; i < _mixed.size(); i++) _mixed[i] += in[i] * source.volume;
            source.timeline.Consume(frames);
        }
        if (_limit)
            for (float &sample : _mixed) sample = Limit(sample);
        return _mixed.data();
    }

    int64_t LostFrames() const {
        int64_t frames = 0;
        for (const Source &source : _sources) frames += source.ring->LostFrames();
        return frames;
    }

    /// Frames of silence added because no sound arrived.
    int64_t SilentFrames() const {
        int64_t frames = 0;
        for (const Source &source : _sources) frames += source.timeline.SilentFrames();
        return frames;
    }

    /// Leaves normal levels alone and bends loud ones, so that a sum above 1 does not crackle.
    static float Limit(float sample) {
        const float knee = 0.8f;
        float level = std::fabs(sample);
        if (level <= knee) return sample;
        return std::copysign(knee + (1 - knee) * std::tanh((level - knee) / (1 - knee)), sample);
    }

private:
    struct Source {
        std::shared_ptr<SSCRAudioRing> ring;
        float volume;
        SSCRAudioTimeline timeline;
    };

    const int _rate;
    bool _limit = false;
    std::vector<Source> _sources;
    std::vector<float> _block, _mixed;
};

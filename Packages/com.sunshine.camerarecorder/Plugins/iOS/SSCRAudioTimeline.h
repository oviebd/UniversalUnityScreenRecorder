// GENERATED COPY of Native/Shared/SSCRAudioTimeline.h. Do not edit.
// Shared by all platforms. Edit only in Native/Shared, then run the build scripts.
#pragma once

#include <algorithm>
#include <cmath>
#include <cstdint>
#include <deque>
#include <vector>

/// Turns audio blocks into one gapless stereo stream whose sample count follows the recording clock.
///
/// `_pos` is the host time of the next sample. It advances by counting samples and is steered slowly
/// towards the times at which blocks really arrive, because the audio device's clock is not exact.
/// Clock marks then map host time to recorded time and remove pauses. Not thread safe.
class SSCRAudioTimeline {
public:
    explicit SSCRAudioTimeline(int sampleRate) : _rate(sampleRate), _fade(std::max(1, sampleRate / 200)) {}

    /// From `hostNs` on, recorded time starts at `elapsedNs` and runs or stands still.
    /// Marks must be added in time order, before any audio that arrived after them.
    void SetClock(int64_t hostNs, int64_t elapsedNs, bool running) {
        if (_marks.empty() && !_started) _pos = (double)hostNs;
        _marks.push_back({(double)hostNs, elapsedNs, running, false});
    }

    void AddBlock(const float *stereo, int frames, int sampleRate, int64_t arrivalNs, int64_t position) {
        if (frames <= 0 || sampleRate <= 0) return;
        int64_t missing = _started ? position - _nextPosition : 0;
        _nextPosition = position + frames;
        if (missing > 0) Silence(std::llround((double)missing * _rate / sampleRate));

        double error = (double)arrivalNs - _pos;
        double blockNs = frames * 1e9 / sampleRate;
        double jump = std::max(kJumpNs, 2 * blockNs);
        int skip = 0;
        if (!_started || error > jump) {
            int64_t before = _silent;
            SilenceUntil((double)arrivalNs);
            if (!_started && error < jump) _silent = before;  // just the wait for the first block
            ResetError();
        } else if (error < -jump) {
            // Already covered by silence. Drop what overlaps.
            skip = (int)std::min((double)frames, std::ceil(-error * sampleRate / 1e9));
            Break();
            ResetError();
        } else if (IsSteady(error, std::max(kSteadyNs, 1.2 * blockNs))) {
            // A short stall moved every later block. Slow steering would take many seconds.
            double shift = _steadySum / _steadyBlocks;
            ResetError();
            if (shift > 0) SilenceUntil(_pos + shift);
            else _overlap = std::llround(-shift * sampleRate / 1e9);
        } else {
            _error += (error - _error) * std::min(1.0, blockNs / kSmoothingNs);
        }
        if (_overlap > 0) {
            skip = std::max(skip, (int)std::min<int64_t>(_overlap, frames));
            _overlap -= skip;
            Break();
        }
        _started = true;
        stereo += skip * 2;
        frames -= skip;
        if (frames == 0) return;

        double exact = (double)frames * _rate / sampleRate + _carry;
        double limit = exact / 256;
        exact += std::max(-limit, std::min(limit, _error * blockNs / kCorrectionNs * _rate / 1e9));
        int outFrames = std::max(1, (int)std::llround(exact));
        _carry = exact - outFrames;
        Resample(stereo, frames, outFrames);
        Emit(_resampled.data(), outFrames);
    }

    /// Fills with silence up to a host time that audio should have reached by now.
    void SilenceUntil(double hostNs) {
        if (hostNs > _pos) Silence(std::llround((hostNs - _pos) * _rate / 1e9));
    }

    /// Pads or cuts the end so the stream lasts exactly this long, where that is still possible.
    void Finish(int64_t elapsedNs) {
        Break();
        int64_t end = ToFrames(elapsedNs);
        if (end > _written) Append(nullptr, end - _written);
        int64_t extra = std::min(_written - end, (int64_t)_out.size() / 2);
        if (extra > 0) {
            _out.resize(_out.size() - extra * 2);
            _written -= extra;
        }
        _held = 0;
    }

    /// Host time that the stream has reached.
    double Position() const { return _pos; }

    /// Frames that can be written now. A few are held back so that a cut can still fade out.
    int64_t ReadyFrames() const { return std::max<int64_t>(0, (int64_t)_out.size() / 2 - _held); }
    const float *Ready() const { return _out.data(); }
    void Consume(int64_t frames) {
        _out.erase(_out.begin(), _out.begin() + frames * 2);
    }

    /// Frames of silence added because no sound arrived.
    int64_t SilentFrames() const { return _silent; }

private:
    struct Mark {
        double hostNs;
        int64_t elapsedNs;
        bool running;
        bool entered;
    };

    static constexpr double kJumpNs = 100e6;
    static constexpr double kSteadyNs = 25e6;
    static constexpr int kSteadyCount = 8;
    static constexpr double kSmoothingNs = 1e9;
    static constexpr double kCorrectionNs = 4e9;

    void ResetError() {
        _error = _steadySum = 0;
        _steadyBlocks = 0;
        _overlap = 0;
    }

    /// True once several blocks in a row were off by more than `limit` in the same direction.
    bool IsSteady(double error, double limit) {
        if (std::fabs(error) < limit || error * _steadySum < 0) {
            _steadySum = 0;
            _steadyBlocks = 0;
            if (std::fabs(error) < limit) return false;
        }
        _steadySum += error;
        return ++_steadyBlocks >= kSteadyCount;
    }

    int64_t ToFrames(int64_t ns) const { return std::llround((double)ns * _rate / 1e9); }

    void Silence(int64_t frames) {
        if (frames <= 0) return;
        Break();
        Emit(nullptr, frames);
        std::fill(_history, _history + 6, 0.0f);
    }

    /// Fades out what came before a discontinuity and makes the next sound fade in.
    void Break() {
        int64_t have = std::min<int64_t>(_fade, (int64_t)_out.size() / 2);
        if (!_broken) {
            float *tail = _out.data() + _out.size() - have * 2;
            for (int64_t i = 0; i < have; i++) {
                float gain = (float)(have - i - 1) / have;
                tail[i * 2] *= gain;
                tail[i * 2 + 1] *= gain;
            }
        }
        _broken = true;
        _fadeIn = 0;
    }

    /// Advances `_pos` over the frames and appends the parts that fall into running time.
    void Emit(const float *data, int64_t frames) {
        const double nsPerFrame = 1e9 / _rate;
        const double start = _pos;
        int64_t i = 0;
        while (i < frames) {
            double host = start + i * nsPerFrame;
            while (_marks.size() > 1 && _marks[1].hostNs <= host) {
                if (_marks[0].running && !_marks[1].running) Break();
                _marks.pop_front();
            }
            int64_t end = frames;
            bool before = _marks.empty() || host < _marks[0].hostNs - nsPerFrame;
            double next = before ? (_marks.empty() ? INFINITY : _marks[0].hostNs) : _marks.size() > 1 ? _marks[1].hostNs : INFINITY;
            if (next < start + frames * nsPerFrame) end = std::min(frames, std::max(i + 1, (int64_t)std::ceil((next - start) / nsPerFrame)));

            if (!before && _marks[0].running) {
                if (!_marks[0].entered) {
                    // Line up with recorded time again after a start or a pause.
                    _marks[0].entered = true;
                    int64_t target = std::llround((_marks[0].elapsedNs + (host - _marks[0].hostNs)) * _rate / 1e9);
                    Break();
                    if (target > _written) Append(nullptr, target - _written);
                    else i += std::min(end - i, _written - target);
                }
                Append(data ? data + i * 2 : nullptr, end - i);
                if (!data) _silent += end - i;
            }
            i = end;
        }
        _pos = start + frames * nsPerFrame;
    }

    void Append(const float *data, int64_t frames) {
        if (frames <= 0) return;
        size_t from = _out.size();
        _out.resize(from + frames * 2, 0.0f);
        _written += frames;
        _held = _fade;
        if (!data) {
            _broken = true;
            _fadeIn = 0;
            return;
        }
        float *out = _out.data() + from;
        std::copy(data, data + frames * 2, out);
        if (_broken) {
            for (int64_t i = 0; i < frames && _fadeIn < _fade; i++, _fadeIn++) {
                float gain = (float)_fadeIn / _fade;
                out[i * 2] *= gain;
                out[i * 2 + 1] *= gain;
            }
            if (_fadeIn >= _fade) _broken = false;
        }
    }

    /// Cubic interpolation, delayed by two samples so that it never needs the next block.
    void Resample(const float *in, int frames, int outFrames) {
        _extended.resize((size_t)(frames + 3) * 2);
        std::copy(_history, _history + 6, _extended.begin());
        std::copy(in, in + frames * 2, _extended.begin() + 6);
        std::copy(_extended.end() - 6, _extended.end(), _history);

        _resampled.resize((size_t)outFrames * 2);
        const double step = (double)frames / outFrames;
        for (int i = 0; i < outFrames; i++) {
            double x = i * step;
            int index = (int)x;
            float t = (float)(x - index);
            for (int c = 0; c < 2; c++) {
                const float *p = &_extended[index * 2 + c];
                float a = p[0], b = p[2], d = p[4], e = p[6];
                _resampled[i * 2 + c] =
                    b + 0.5f * t * (d - a + t * (2 * a - 5 * b + 4 * d - e + t * (3 * (b - d) + e - a)));
            }
        }
    }

    const int _rate;
    const int _fade;
    std::deque<Mark> _marks;
    std::vector<float> _out, _extended, _resampled;
    float _history[6] = {};
    double _pos = 0;
    double _error = 0;
    double _carry = 0;
    double _steadySum = 0;
    int _steadyBlocks = 0;
    int64_t _overlap = 0;  // input frames still to drop
    int64_t _nextPosition = 0;
    int64_t _written = 0;
    int64_t _silent = 0;
    int64_t _held = 0;
    int64_t _fadeIn = 0;
    bool _started = false;
    bool _broken = true;
};

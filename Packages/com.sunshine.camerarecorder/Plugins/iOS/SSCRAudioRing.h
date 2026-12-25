// GENERATED COPY of Native/Shared/SSCRAudioRing.h. Do not edit.
// Shared by all platforms. Edit only in Native/Shared, then run the build scripts.
#pragma once

#include <algorithm>
#include <atomic>
#include <cstdint>
#include <vector>

struct SSCRAudioBlock {
    int64_t arrivalNs;
    int64_t position;  // index of the first frame, counting frames that were lost
    int32_t frames;
    int32_t sampleRate;
};

/// Carries stereo blocks from one audio thread to one reader. Write never locks, waits or allocates.
class SSCRAudioRing {
public:
    explicit SSCRAudioRing(int64_t capacityFrames) : _samples(capacityFrames * 2), _blocks(kMaxBlocks), _capacity(capacityFrames) {}

    /// Audio thread. Converts to stereo. A block that does not fit is counted as lost.
    void Write(const float *data, int frames, int channels, int sampleRate, int64_t arrivalNs) {
        if (frames <= 0 || channels <= 0) return;
        int64_t head = _head.load(std::memory_order_relaxed);
        int64_t block = _blockHead.load(std::memory_order_relaxed);
        int64_t position = _position;
        _position += frames;
        if (head + frames - _tail.load(std::memory_order_acquire) > _capacity ||
            block - _blockTail.load(std::memory_order_acquire) >= kMaxBlocks) {
            _lost.fetch_add(frames, std::memory_order_relaxed);
            return;
        }
        for (int i = 0; i < frames; i++) {
            float *out = &_samples[((head + i) % _capacity) * 2];
            ToStereo(data + (int64_t)i * channels, channels, out);
        }
        _blocks[block % kMaxBlocks] = {arrivalNs, position, frames, sampleRate};
        _head.store(head + frames, std::memory_order_release);
        _blockHead.store(block + 1, std::memory_order_release);
    }

    /// Reader. Takes the oldest block unless it arrived after `untilNs`.
    bool Read(int64_t untilNs, SSCRAudioBlock *block, std::vector<float> *stereo) {
        int64_t index = _blockTail.load(std::memory_order_relaxed);
        if (index == _blockHead.load(std::memory_order_acquire)) return false;
        const SSCRAudioBlock &next = _blocks[index % kMaxBlocks];
        if (next.arrivalNs > untilNs) return false;
        *block = next;
        stereo->resize((size_t)next.frames * 2);
        int64_t tail = _tail.load(std::memory_order_relaxed);
        for (int i = 0; i < block->frames; i++) {
            const float *in = &_samples[((tail + i) % _capacity) * 2];
            (*stereo)[i * 2] = in[0];
            (*stereo)[i * 2 + 1] = in[1];
        }
        _tail.store(tail + block->frames, std::memory_order_release);
        _blockTail.store(index + 1, std::memory_order_release);
        return true;
    }

    int64_t LostFrames() const { return _lost.load(std::memory_order_relaxed); }

    /// Unity's channel orders: 4 = L R Ls Rs, 5 = L R C Ls Rs, 6 = L R C LFE Ls Rs, 8 adds two sides.
    static void ToStereo(const float *in, int channels, float *out) {
        const float k = 0.70710678f;
        if (channels == 1) {
            out[0] = out[1] = in[0];
            return;
        }
        float left = in[0], right = in[1];
        if (channels >= 4) {
            float center = channels >= 5 ? in[2] * k : 0;
            int surround = channels == 4 ? 2 : channels == 5 ? 3 : 4;  // LFE is left out
            left += center;
            right += center;
            for (int c = surround; c + 1 < channels; c += 2) {
                left += in[c] * k;
                right += in[c + 1] * k;
            }
            left = std::max(-1.0f, std::min(1.0f, left));
            right = std::max(-1.0f, std::min(1.0f, right));
        }
        out[0] = left;
        out[1] = right;
    }

private:
    static const int kMaxBlocks = 2048;

    std::vector<float> _samples;
    std::vector<SSCRAudioBlock> _blocks;
    const int64_t _capacity;
    int64_t _position = 0;  // audio thread only
    std::atomic<int64_t> _head{0}, _tail{0}, _blockHead{0}, _blockTail{0}, _lost{0};
};

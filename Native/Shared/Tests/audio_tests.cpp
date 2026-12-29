// Run with Native/Shared/Tests/run.sh. Needs no Unity and no audio device.
#include "../SSCRAudioMixer.h"
#include "../SSCRAudioRing.h"
#include "../SSCRAudioTimeline.h"

#include <cstdio>
#include <random>
#include <thread>

static int g_failures = 0;
static void Check(bool ok, const char *what, double value = 0) {
    if (!ok) g_failures++;
    printf("%s %s (%g)\n", ok ? "PASS" : "FAIL", what, value);
}

const double kPi = 3.14159265358979;
const int kRate = 48000;
const int kBlock = 1024;
const int64_t kStart = 5000000000;  // host time at which recording starts

/// Plays a tone from a device whose clock is off by `ppm`, with jittery callbacks.
struct Device {
    double ppm = 0;
    int rate = kRate;
    double jitterNs = 8e6;
    double shiftNs = 0;
    double hz = 440;
    int64_t position = 0;
    double phase = 0;
    std::mt19937 random{7};

    double TrueStart() const { return kStart + position * 1e9 / (rate * (1 + ppm * 1e-6)) + shiftNs; }
    int64_t Next(std::vector<float> &out) {
        int64_t arrival = (int64_t)(TrueStart() + std::uniform_real_distribution<>(0, jitterNs)(random));
        out.resize(kBlock * 2);
        for (int i = 0; i < kBlock; i++) {
            out[i * 2] = out[i * 2 + 1] = (float)(0.5 * sin(phase));
            phase += 2 * kPi * hz / rate;
        }
        position += kBlock;
        return arrival;
    }
};

static void Drain(SSCRAudioTimeline &line, std::vector<float> &all) {
    int64_t n = line.ReadyFrames();
    all.insert(all.end(), line.Ready(), line.Ready() + n * 2);
    line.Consume(n);
}

static double MaxStep(const std::vector<float> &all) {
    double worst = 0;
    for (size_t i = 2; i < all.size(); i += 2) worst = std::max(worst, (double)std::fabs(all[i] - all[i - 2]));
    return worst;
}
const double kToneStep = 0.5 * 2 * kPi * 440 / kRate;

static void Drift(double ppm) {
    SSCRAudioTimeline line(kRate);
    line.SetClock(kStart, 0, true);
    Device device;
    device.ppm = ppm;
    std::vector<float> block, all;
    double worst = 0;
    const double seconds = 600;
    line.SetClock(kStart + (int64_t)(seconds * 1e9), (int64_t)(seconds * 1e9), false);
    while (device.TrueStart() < kStart + seconds * 1e9) {
        int64_t position = device.position;
        double truth = device.TrueStart();
        int64_t arrival = device.Next(block);
        line.AddBlock(block.data(), kBlock, kRate, arrival, position);
        double error = line.Position() - (truth + kBlock * 1e9 / kRate) - device.jitterNs / 2;
        if (truth > kStart + 30e9) worst = std::max(worst, std::fabs(error) / 1e6);
        Drain(line, all);
    }
    line.Finish((int64_t)(seconds * 1e9));
    Drain(line, all);
    printf("-- clock off by %g ppm for 10 minutes\n", ppm);
    Check(worst < 3, "stays aligned, worst error in ms", worst);
    Check(all.size() / 2 == (size_t)(seconds * kRate), "exact length", all.size() / 2.0);
    Check(MaxStep(all) < kToneStep * 1.02, "no clicks", MaxStep(all) / kToneStep);
    Check(line.SilentFrames() == 0, "no silence", line.SilentFrames());
}

static void Pause() {
    printf("-- pause from 2.0 s to 5.0 s\n");
    SSCRAudioTimeline line(kRate);
    line.SetClock(kStart, 0, true);
    line.SetClock(kStart + 2000000000, 2000000000, false);
    line.SetClock(kStart + 5000000000, 2000000000, true);
    line.SetClock(kStart + 7000000000, 4000000000, false);
    // Each sample holds its own time, so the output shows exactly what was kept.
    std::vector<float> block(kBlock * 2), all;
    for (int64_t position = 0; position < 8 * kRate; position += kBlock) {
        for (int i = 0; i < kBlock; i++) block[i * 2] = block[i * 2 + 1] = (float)((position + i) / (double)kRate);
        line.AddBlock(block.data(), kBlock, kRate, kStart + position * 1000000000 / kRate, position);
        Drain(line, all);
    }
    line.Finish(4000000000);
    Drain(line, all);
    Check(all.size() / 2 == 4 * kRate, "length without the pause", all.size() / 2.0 / kRate);
    auto at = [&](double t) { return (double)all[(size_t)(t * kRate) * 2]; };
    Check(std::fabs(at(1.9) - 1.9) < 0.001, "before the pause", at(1.9));
    Check(std::fabs(at(2.1) - 5.1) < 0.001, "after the pause", at(2.1));
    Check(std::fabs(at(3.9) - 6.9) < 0.001, "end", at(3.9));
    Check(std::fabs(at(1.99999)) < 0.05 && std::fabs(at(2.00001)) < 0.05, "faded at the cut", at(2.0));
}

static void Stall() {
    printf("-- device stops for 1 s, then continues\n");
    SSCRAudioTimeline line(kRate);
    line.SetClock(kStart, 0, true);
    Device device;
    std::vector<float> block, all;
    while (device.TrueStart() < kStart + 6e9) {
        if (device.shiftNs == 0 && device.TrueStart() > kStart + 3e9) {
            line.SilenceUntil(device.TrueStart() + 700e6);  // what the writer does while waiting
            device.shiftNs = 1e9;
        }
        int64_t position = device.position;
        int64_t arrival = device.Next(block);
        line.AddBlock(block.data(), kBlock, kRate, arrival, position);
        Drain(line, all);
    }
    double silent = line.SilentFrames() / (double)kRate;
    Check(std::fabs(silent - 1) < 0.03, "one second of silence", silent);
    Check(MaxStep(all) < kToneStep * 1.05, "no clicks", MaxStep(all) / kToneStep);
}

static void SmallShift(double shiftNs) {
    printf("-- every block from 3 s on is off by %g ms\n", shiftNs / 1e6);
    SSCRAudioTimeline line(kRate);
    line.SetClock(kStart, 0, true);
    Device device;
    std::vector<float> block, all;
    double worst = 0;
    while (device.TrueStart() < kStart + 6e9) {
        if (device.TrueStart() > kStart + 3e9) device.shiftNs = shiftNs;
        int64_t position = device.position;
        double end = device.TrueStart() + kBlock * 1e9 / kRate + device.jitterNs / 2;
        int64_t arrival = device.Next(block);
        line.AddBlock(block.data(), kBlock, kRate, arrival, position);
        if (end > kStart + 3.4e9) worst = std::max(worst, std::fabs(line.Position() - end) / 1e6);
        Drain(line, all);
    }
    Check(worst < 8, "aligned again within 0.4 s, worst error after that in ms", worst);
    Check(MaxStep(all) < kToneStep * 1.05, "no clicks", MaxStep(all) / kToneStep);
}

static void EarlyAudio() {
    printf("-- silence went too far, audio overlaps\n");
    SSCRAudioTimeline line(kRate);
    line.SetClock(kStart, 0, true);
    line.SilenceUntil(kStart + 1e9);
    Device device;
    device.jitterNs = 0;
    std::vector<float> block, all;
    while (device.TrueStart() < kStart + 3e9) {
        int64_t position = device.position;
        int64_t arrival = device.Next(block);
        line.AddBlock(block.data(), kBlock, kRate, arrival, position);
    }
    line.Finish(3000000000);
    Drain(line, all);
    Check(all.size() / 2 == 3 * kRate, "exact length", all.size() / 2.0 / kRate);
}

static void LostBlocks() {
    printf("-- five lost blocks\n");
    SSCRAudioTimeline line(kRate);
    line.SetClock(kStart, 0, true);
    Device device;
    device.jitterNs = 0;
    std::vector<float> block, all;
    for (int i = 0; i < 200; i++) {
        int64_t position = device.position;
        int64_t arrival = device.Next(block);
        if (i >= 100 && i < 105) continue;
        line.AddBlock(block.data(), kBlock, kRate, arrival, position);
    }
    Check(line.SilentFrames() == 5 * kBlock, "replaced by the same length of silence", line.SilentFrames());
    Check(std::fabs(line.Position() - device.TrueStart()) < 1e6, "still aligned", line.Position() - device.TrueStart());
}

static void RateChange() {
    printf("-- device changes from 48000 to 44100 Hz\n");
    SSCRAudioTimeline line(kRate);
    line.SetClock(kStart, 0, true);
    std::vector<float> block, all;
    Device first;
    while (first.position < 3 * kRate) {
        int64_t position = first.position;
        int64_t arrival = first.Next(block);
        line.AddBlock(block.data(), kBlock, kRate, arrival, position);
    }
    Device second;
    second.rate = 44100;
    second.phase = first.phase;
    second.shiftNs = first.TrueStart() - kStart;
    while (second.position < 3 * 44100) {
        int64_t position = second.position;
        int64_t arrival = second.Next(block);
        line.AddBlock(block.data(), kBlock, 44100, arrival, first.position + position);
    }
    Drain(line, all);
    // Pitch from zero crossings in the last two seconds.
    int crossings = 0;
    size_t total = all.size() / 2, from = total - 2 * kRate;
    for (size_t i = from; i < total; i++) crossings += all[i * 2] >= 0 && all[i * 2 - 2] < 0;
    Check(std::abs(crossings - 880) <= 3, "same pitch, crossings in 2 s", crossings);
}

static void NoAudio() {
    printf("-- no audio at all\n");
    SSCRAudioTimeline line(kRate);
    line.SetClock(kStart, 0, true);
    line.SilenceUntil(kStart + 1e9);
    line.Finish(2500000000);
    Check(line.ReadyFrames() == 2.5 * kRate, "silent track of the right length", line.ReadyFrames() / (double)kRate);
}

static void Ring() {
    printf("-- ring with two threads\n");
    SSCRAudioRing ring(kRate);
    const int count = 200000;
    std::thread writer([&] {
        std::vector<float> data(256 * 2);
        for (int b = 0; b < count; b++) {
            for (int i = 0; i < 256; i++) data[i * 2] = data[i * 2 + 1] = (float)((b * 256LL + i) % 1000003);
            ring.Write(data.data(), 256, 2, kRate, b);
        }
    });
    int64_t read = 0, bad = 0, last = -1;
    std::vector<float> out;
    SSCRAudioBlock block;
    auto take = [&] {
        while (ring.Read(INT64_MAX, &block, &out)) {
            if (block.position <= last) bad++;
            last = block.position;
            for (int i = 0; i < block.frames; i++) bad += out[i * 2 + 1] != (float)((block.position + i) % 1000003);
            read += block.frames;
        }
    };
    for (int spin = 0; spin < 100000000 && last < (count - 1) * 256LL && read + ring.LostFrames() < count * 256LL; spin++) take();
    writer.join();
    take();
    Check(bad == 0, "no corrupt samples", bad);
    Check(read + ring.LostFrames() == count * 256LL, "every frame is read or counted as lost, lost", ring.LostFrames());

    float surround[6] = {0.1f, 0.2f, 0.1f, 0.9f, 0.05f, 0.1f}, stereo[2];
    SSCRAudioRing::ToStereo(surround, 6, stereo);
    Check(std::fabs(stereo[0] - (0.1 + 0.15 * 0.70710678)) < 1e-5, "5.1 to stereo", stereo[0]);
}

/// Strength of one frequency, 1 for a sine with amplitude 1. Averages windows of 50 ms, because the
/// phase moves slowly while the timeline follows the device's clock.
static double Level(const std::vector<float> &all, double hz, double from, double to) {
    const int64_t window = kRate / 20;
    double sum = 0;
    int count = 0;
    for (int64_t a = (int64_t)(from * kRate); a + window <= (int64_t)(to * kRate); a += window, count++) {
        double re = 0, im = 0;
        for (int64_t i = a; i < a + window; i++) {
            re += all[i * 2] * cos(2 * kPi * hz * i / kRate);
            im += all[i * 2] * sin(2 * kPi * hz * i / kRate);
        }
        sum += 2 * std::hypot(re, im) / window;
    }
    return sum / count;
}

/// Game at 48000 Hz and a microphone at 44100 Hz with another clock, and a pause from 4 to 6 s.
static void Mix(float gameVolume, float micVolume, bool micBreaks) {
    printf("-- game x %g and microphone x %g%s\n", gameVolume, micVolume, micBreaks ? ", microphone gone after 3 s" : "");
    SSCRAudioMixer mixer(kRate);
    auto gameRing = std::make_shared<SSCRAudioRing>(kRate * 3), micRing = std::make_shared<SSCRAudioRing>(kRate * 3);
    mixer.AddSource(gameRing, gameVolume);
    mixer.AddSource(micRing, micVolume);
    mixer.SetClock(kStart, 0, true);
    mixer.SetClock(kStart + 4000000000, 4000000000, false);
    mixer.SetClock(kStart + 6000000000, 4000000000, true);
    mixer.SetClock(kStart + 10000000000, 8000000000, false);

    Device game, mic;
    mic.rate = 44100;
    mic.hz = 1000;
    mic.ppm = 120;
    mic.shiftNs = 400e6;  // opening it takes a moment
    std::vector<float> block, all;
    auto drain = [&] {
        int64_t n = mixer.ReadyFrames();
        const float *mixed = mixer.Take(n);
        all.insert(all.end(), mixed, mixed + n * 2);
    };
    for (int64_t now = kStart; now < kStart + 10200000000; now += 50000000) {
        while (game.TrueStart() + game.jitterNs < now) {
            int64_t arrival = game.Next(block);
            gameRing->Write(block.data(), kBlock, 2, game.rate, arrival);
        }
        while (mic.TrueStart() + mic.jitterNs < now && !(micBreaks && mic.position > 3 * mic.rate)) {
            int64_t arrival = mic.Next(block);
            micRing->Write(block.data(), kBlock, 2, mic.rate, arrival);
        }
        mixer.Collect(now - 50000000);
        mixer.FillStalls(now, 250000000);
        drain();
    }
    mixer.Finish(8000000000);
    drain();
    Check(all.size() / 2 == 8 * kRate, "length without the pause", all.size() / 2.0 / kRate);
    Check(std::fabs(Level(all, 440, 1, 3) - 0.5 * gameVolume) < 0.01, "level of the game", Level(all, 440, 1, 3));
    Check(std::fabs(Level(all, 1000, 1, 3) - 0.5 * micVolume) < 0.02, "level of the microphone", Level(all, 1000, 1, 3));
    Check(std::fabs(Level(all, 440, 5, 7) - 0.5 * gameVolume) < 0.01, "level of the game after the pause", Level(all, 440, 5, 7));
    Check(std::fabs(Level(all, 1000, 5, 7) - (micBreaks ? 0 : 0.5 * micVolume)) < 0.02, "level of the microphone after the pause", Level(all, 1000, 5, 7));
    Check(Level(all, 1000, 0, 0.3) < 0.01, "no microphone before it opens", Level(all, 1000, 0, 0.3));
    Check(mixer.LostFrames() == 0, "nothing lost", mixer.LostFrames());
}

static void OneSource() {
    printf("-- one source at volume 1 is not changed\n");
    SSCRAudioMixer mixer(kRate);
    auto ring = std::make_shared<SSCRAudioRing>(kRate);
    mixer.AddSource(ring, 1);
    mixer.SetClock(kStart, 0, true);
    std::vector<float> block(kBlock * 2, 0.97f);
    for (int i = 0; i < 20; i++) ring->Write(block.data(), kBlock, 2, kRate, kStart + i * (int64_t)kBlock * 1000000000 / kRate);
    mixer.Collect(INT64_MAX);
    int64_t frames = mixer.ReadyFrames();
    const float *out = mixer.Take(frames);
    Check(frames > 15 * kBlock && std::fabs(out[10 * kBlock] - 0.97f) < 1e-6, "a loud sample stays the same", out[10 * kBlock]);

    float last = -2, worst = 0;
    bool rises = true;
    for (float x = -4; x <= 4; x += 0.001f) {
        float y = SSCRAudioMixer::Limit(x);
        rises &= y >= last;
        last = y;
        worst = std::max(worst, std::fabs(y));
    }
    Check(rises && worst <= 1, "the limiter never passes 1", worst);
    Check(SSCRAudioMixer::Limit(0.5f) == 0.5f, "the limiter leaves normal levels alone", SSCRAudioMixer::Limit(0.5f));
}

int main() {
    Drift(0);
    Drift(150);
    Drift(-150);
    Pause();
    Stall();
    SmallShift(60e6);
    SmallShift(-60e6);
    EarlyAudio();
    LostBlocks();
    RateChange();
    NoAudio();
    Ring();
    Mix(0.6f, 0.7f, false);
    Mix(0.8f, 0.7f, true);
    Mix(0, 1, false);
    OneSource();
    printf("%d failures\n", g_failures);
    return g_failures != 0;
}

// GENERATED COPY of Native/Apple/SSCRPlugin.mm. Do not edit.
// C functions called from AppleRecorderBackend.cs, and Unity's plugin hooks.
// Shared by iOS and macOS. Edit only in Native/Apple, then run build_apple.sh.
#import "SSCRRecorder.h"

#include "SSCRAudioRing.h"

#include <atomic>
#include <mutex>
#include <string.h>
#include <time.h>
#include <unistd.h>
#include <unordered_map>

#include "IUnityGraphics.h"
#include "IUnityGraphicsMetal.h"
#include "IUnityInterface.h"

#if !__has_feature(objc_arc)
#error SSCRPlugin.mm must be compiled with -fobjc-arc
#endif

#define SSCR_EXPORT extern "C" __attribute__((visibility("default")))

namespace {

// A frame travels to the render thread as a slot number, so a late event can never touch a
// released recorder: it finds an empty slot or keeps its own strong reference.
struct Slot {
    SSCRRecorder *recorder;
    int64_t timestampNs;
};

const int kSlotCount = 32;

// The audio thread reaches a ring through a fixed table, without locks. A handle holds the entry's
// index and a counter, so a late callback cannot write into a newer recording. A ring is released
// only when no callback is inside `users`.
struct AudioSink {
    std::atomic<int> handle{0};
    std::atomic<int> users{0};
    std::shared_ptr<SSCRAudioRing> ring;
    bool taken = false;  // guarded by g_mutex
};

const int kSinkCount = 16;
AudioSink g_sinks[kSinkCount];

std::mutex g_mutex;  // guards g_slots, g_recorders and g_nextId
Slot g_slots[kSlotCount];
std::unordered_map<int, SSCRRecorder *> g_recorders;
int g_nextId = 1;
int g_nextSink = 1;
std::unordered_map<int, int> g_sinkOfSession;  // guarded by g_mutex
IUnityGraphicsMetalV1 *g_metal = nullptr;

SSCRRecorder *Find(int session) {
    std::lock_guard<std::mutex> lock(g_mutex);
    auto it = g_recorders.find(session);
    return it == g_recorders.end() ? nil : it->second;
}

/// Call with g_mutex held. Returns 0 when every sink is in use.
int OpenSink(std::shared_ptr<SSCRAudioRing> ring) {
    for (int i = 0; i < kSinkCount; i++) {
        AudioSink &sink = g_sinks[i];
        if (sink.taken) continue;
        sink.taken = true;
        sink.ring = std::move(ring);
        int handle = (g_nextSink++ & 0xFFFFFF) * kSinkCount + i;
        sink.handle.store(handle);
        return handle;
    }
    return 0;
}

void CloseSink(int handle) {
    AudioSink &sink = g_sinks[handle % kSinkCount];
    sink.handle.store(0);
    dispatch_async(dispatch_get_global_queue(QOS_CLASS_UTILITY, 0), ^{
        while (sink.users.load() != 0) usleep(1000);
        std::lock_guard<std::mutex> lock(g_mutex);
        sink.ring.reset();
        sink.taken = false;
    });
}

Slot TakeSlot(int index) {
    if (index < 0 || index >= kSlotCount) return {nil, 0};
    std::lock_guard<std::mutex> lock(g_mutex);
    Slot slot = g_slots[index];
    g_slots[index] = {nil, 0};
    return slot;
}

void UNITY_INTERFACE_API OnRenderEvent(int slotIndex) {
    @autoreleasepool {
        Slot slot = TakeSlot(slotIndex);
        if (!slot.recorder) return;
        g_metal->EndCurrentCommandEncoder();
        [slot.recorder encodeFrameAt:slot.timestampNs commandBuffer:g_metal->CurrentCommandBuffer()];
    }
}

void LoadPlugin(IUnityInterfaces *interfaces) {
    g_metal = interfaces ? interfaces->Get<IUnityGraphicsMetalV1>() : nullptr;
}

void UnloadPlugin() { g_metal = nullptr; }

}  // namespace

#if TARGET_OS_IOS
// Plugins share one binary on iOS, so exporting UnityPluginLoad could clash with another plugin.
extern "C" typedef void (*SSCRLoadFunc)(IUnityInterfaces *);
extern "C" typedef void (*SSCRUnloadFunc)();
extern "C" void UnityRegisterRenderingPluginV5(SSCRLoadFunc load, SSCRUnloadFunc unload);

SSCR_EXPORT void SSCR_RegisterPlugin() {
    if (g_metal) return;
    // Unity 6 renamed this to UnityRegisterPlugin, but only the old name exists in 2022.3.
#pragma clang diagnostic push
#pragma clang diagnostic ignored "-Wdeprecated-declarations"
    UnityRegisterRenderingPluginV5(&LoadPlugin, &UnloadPlugin);
#pragma clang diagnostic pop
}
#else
extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API UnityPluginLoad(IUnityInterfaces *interfaces) { LoadPlugin(interfaces); }
extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API UnityPluginUnload() { UnloadPlugin(); }

SSCR_EXPORT void SSCR_RegisterPlugin() {}
#endif

SSCR_EXPORT int SSCR_IsReady() { return g_metal != nullptr; }

/// Returns a session id, or 0 with *errorCode set.
SSCR_EXPORT int SSCR_Create(const SSCRConfig *config, const char *path, void *texturePtr, int *errorCode) {
    @autoreleasepool {
        id<MTLTexture> texture = (__bridge id<MTLTexture>)texturePtr;
        BOOL usable = texture && (int)texture.width == config->width && (int)texture.height == config->height &&
                      (texture.pixelFormat == MTLPixelFormatBGRA8Unorm || texture.pixelFormat == MTLPixelFormatBGRA8Unorm_sRGB);
        if (!usable) {
            *errorCode = SSCRErrorUnsupportedTexture;
            return 0;
        }
        SSCRRecorder *recorder = [[SSCRRecorder alloc] initWithConfig:*config path:@(path) texture:texture];
        int session;
        {
            std::lock_guard<std::mutex> lock(g_mutex);
            if (recorder.audioRing) {
                int sink = OpenSink(recorder.audioRing);
                if (!sink) {
                    *errorCode = SSCRErrorEncoderSetupFailed;
                    return 0;
                }
                g_sinkOfSession[g_nextId] = sink;
            }
            session = g_nextId++;
            g_recorders[session] = recorder;
        }
        [recorder start];
        *errorCode = SSCRErrorNone;
        return session;
    }
}

/// Returns a slot to pass to the render event, or a negative SSCRFrameRequest.
SSCR_EXPORT int SSCR_BeginFrame(int session, int64_t timestampNs) {
    SSCRRecorder *recorder = Find(session);
    if (!recorder) return SSCRFrameClosed;
    SSCRFrameRequest request = [recorder beginFrame];
    if (request != SSCRFrameAccepted) return request;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        for (int i = 0; i < kSlotCount; i++) {
            if (g_slots[i].recorder) continue;
            g_slots[i] = {recorder, timestampNs};
            return i;
        }
    }
    [recorder abortFrame];
    return SSCRFrameDropped;
}

SSCR_EXPORT void SSCR_AbortFrame(int slotIndex) { [TakeSlot(slotIndex).recorder abortFrame]; }

SSCR_EXPORT void SSCR_Stop(int session, int64_t endNs) { [Find(session) stopAt:endNs]; }

SSCR_EXPORT void SSCR_SetClock(int session, int64_t elapsedNs, int running) {
    [Find(session) setClock:elapsedNs running:running != 0];
}

/// Returns the handle for SSCR_WriteAudio, or 0 when the session records no audio.
SSCR_EXPORT int SSCR_GetAudioSink(int session) {
    std::lock_guard<std::mutex> lock(g_mutex);
    auto it = g_sinkOfSession.find(session);
    return it == g_sinkOfSession.end() ? 0 : it->second;
}

/// Audio thread. Does not lock, wait or allocate. A handle that is no longer valid does nothing.
SSCR_EXPORT void SSCR_WriteAudio(int handle, const float *data, int frames, int channels, int sampleRate) {
    if (handle <= 0) return;
    AudioSink &sink = g_sinks[handle % kSinkCount];
    sink.users.fetch_add(1);
    if (sink.handle.load() == handle)
        sink.ring->Write(data, frames, channels, sampleRate, (int64_t)clock_gettime_nsec_np(CLOCK_UPTIME_RAW));
    sink.users.fetch_sub(1);
}

/// Forgets the session. Cancels it first if the file is not complete.
SSCR_EXPORT void SSCR_Release(int session) {
    SSCRRecorder *recorder;
    int sink = 0;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        auto open = g_sinkOfSession.find(session);
        if (open != g_sinkOfSession.end()) {
            sink = open->second;
            g_sinkOfSession.erase(open);
        }
        auto it = g_recorders.find(session);
        if (it == g_recorders.end()) return;
        recorder = it->second;
        g_recorders.erase(it);
    }
    if (sink) CloseSink(sink);
    [recorder cancel];
}

SSCR_EXPORT void SSCR_GetStatus(int session, SSCRStatus *status) {
    SSCRRecorder *recorder = Find(session);
    *status = recorder ? [recorder status] : (SSCRStatus){SSCRStateNone, SSCRErrorNone, 0, 0, 0, 0, 0};
}

/// Copies UTF-8 text without a terminator and returns its length in bytes.
SSCR_EXPORT int SSCR_GetErrorMessage(int session, char *buffer, int capacity) {
    @autoreleasepool {
        NSUInteger used = 0;
        NSString *message = [Find(session) errorMessage];
        [message getBytes:buffer
                maxLength:(NSUInteger)capacity
               usedLength:&used
                 encoding:NSUTF8StringEncoding
                  options:0
                    range:NSMakeRange(0, message.length)
           remainingRange:NULL];
        return (int)used;
    }
}

SSCR_EXPORT UnityRenderingEvent SSCR_GetRenderEventFunc() { return &OnRenderEvent; }

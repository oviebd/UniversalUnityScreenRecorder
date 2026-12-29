// GENERATED COPY of Native/Apple/SSCRPlugin.mm. Do not edit.
// The functions of SSCRApi.h for iOS and macOS, and Unity's plugin hooks.
// Edit only in Native/Apple, then run build_apple.sh.
#import "SSCRGallery.h"
#import "SSCRMicrophone.h"
#import "SSCRRecorder.h"

#include "SSCRAudioSinks.h"
#include "SSCRSaves.h"

#if TARGET_OS_OSX
#import <VideoToolbox/VideoToolbox.h>
#endif

#include <mutex>
#include <string.h>
#include <time.h>
#include <unordered_map>

#include "IUnityGraphics.h"
#include "IUnityGraphicsMetal.h"
#include "IUnityInterface.h"

#if !__has_feature(objc_arc)
#error SSCRPlugin.mm must be compiled with -fobjc-arc
#endif

namespace {

// A frame travels to the render thread as a slot number, so a late event can never touch a
// released recorder: it finds an empty slot or keeps its own strong reference.
struct Slot {
    SSCRRecorder *recorder;
    int64_t timestampNs;
};

const int kSlotCount = 32;

SSCRAudioSinks g_sinks;
SSCRSaves g_saves;

std::mutex g_mutex;  // guards g_slots, g_recorders and g_nextId
Slot g_slots[kSlotCount];
std::unordered_map<int, SSCRRecorder *> g_recorders;
int g_nextId = 1;
std::unordered_map<int, int> g_sinkOfSession;  // guarded by g_mutex
IUnityGraphicsMetalV1 *g_metal = nullptr;

SSCRRecorder *Find(int session) {
    std::lock_guard<std::mutex> lock(g_mutex);
    auto it = g_recorders.find(session);
    return it == g_recorders.end() ? nil : it->second;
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

SSCR_EXPORT int SSCR_GetApiVersion() { return SSCR_API_VERSION; }

#if TARGET_OS_OSX
/// Every Mac can encode HEVC in software, but not fast enough to record a game with it.
static bool HasHevcHardware() {
    CFArrayRef list = NULL;
    if (VTCopyVideoEncoderList(NULL, &list) != noErr || !list) return false;
    for (NSDictionary *encoder in (__bridge_transfer NSArray *)list) {
        if ([encoder[(id)kVTVideoEncoderList_CodecType] unsignedIntValue] == kCMVideoCodecType_HEVC &&
            [encoder[(id)kVTVideoEncoderList_IsHardwareAccelerated] boolValue])
            return true;
    }
    return false;
}

SSCR_EXPORT int SSCR_GetCapabilities() {
    static const bool hevc = HasHevcHardware();
    return SSCRCapabilityMicrophone | SSCRCapabilitySaveToGallery | (hevc ? SSCRCapabilityHevc : 0);
}
SSCR_EXPORT int SSCR_GetMicrophonePermission() { return [SSCRMicrophone permission]; }
SSCR_EXPORT void SSCR_RequestMicrophonePermission() { [SSCRMicrophone requestPermission]; }

SSCR_EXPORT int SSCR_SaveToGallery(const char *path, const char *folder) {
    @autoreleasepool {
        int save = g_saves.Begin();
        [SSCRGallery savePath:@(path) folder:@(folder) onDone:^(SSCRErrorCode error, NSString *text) {
            g_saves.Finish(save, error, text.UTF8String);
        }];
        return save;
    }
}
#else
/// HEVC, the microphone and the gallery are not implemented here yet.
SSCR_EXPORT int SSCR_GetCapabilities() { return 0; }
SSCR_EXPORT int SSCR_GetMicrophonePermission() { return SSCRPermissionDenied; }
SSCR_EXPORT void SSCR_RequestMicrophonePermission() {}
SSCR_EXPORT int SSCR_SaveToGallery(const char *, const char *) { return 0; }
#endif

SSCR_EXPORT int SSCR_GetSaveResult(int save, int *errorCode, char *text, int capacity) {
    return g_saves.Take(save, errorCode, text, capacity);
}

SSCR_EXPORT int SSCR_NeedsCollect() { return 0; }

SSCR_EXPORT int SSCR_Create(const SSCRConfig *config, const char *path, void *texturePtr, int *errorCode) {
    SSCRErrorCode problem = SSCRCheckConfig(*config, SSCR_GetCapabilities());
    if (problem == SSCRErrorNone && config->recordMicrophone && SSCR_GetMicrophonePermission() != SSCRPermissionGranted)
        problem = SSCRErrorMicrophonePermissionDenied;
    if (problem != SSCRErrorNone) {
        *errorCode = problem;
        return 0;
    }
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
            if (recorder.gameRing) {
                int sink = g_sinks.Open(recorder.gameRing);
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

SSCR_EXPORT int SSCR_GetAudioSink(int session) {
    std::lock_guard<std::mutex> lock(g_mutex);
    auto it = g_sinkOfSession.find(session);
    return it == g_sinkOfSession.end() ? 0 : it->second;
}

SSCR_EXPORT void SSCR_WriteAudio(int handle, const float *data, int frames, int channels, int sampleRate) {
    g_sinks.Write(handle, data, frames, channels, sampleRate, (int64_t)clock_gettime_nsec_np(CLOCK_UPTIME_RAW));
}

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
    g_sinks.Close(sink);
    [recorder cancel];
}

SSCR_EXPORT void SSCR_GetStatus(int session, SSCRStatus *status) {
    SSCRRecorder *recorder = Find(session);
    *status = recorder ? [recorder status] : SSCRStatus{};
}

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

SSCR_EXPORT SSCRRenderEvent SSCR_GetRenderEventFunc() { return &OnRenderEvent; }

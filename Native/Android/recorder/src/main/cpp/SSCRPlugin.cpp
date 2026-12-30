// The functions of SSCRApi.h for Android, and Unity's plugin hooks.
#include "SSCRRecorder.h"

#include "SSCRAudioSinks.h"
#include "SSCRJava.h"
#include "SSCRVulkan.h"

#include "IUnityGraphics.h"
#include "IUnityInterface.h"

#include <string.h>

#include <algorithm>
#include <unordered_map>

namespace {

// A frame travels to the render thread as a slot number, so a late event can never touch a
// released recorder: it finds an empty slot or keeps its own strong reference.
struct Slot {
    std::shared_ptr<SSCRRecorder> recorder;
    int64_t timestampNs = 0;
    int buffer = 0;
};

const int kSlotCount = 32;
// Same value as CollectEvent in NativeRecorderBackend.cs.
const int kCollectEvent = 1000;

SSCRAudioSinks g_sinks;

std::mutex g_mutex;  // guards everything below
Slot g_slots[kSlotCount];
std::unordered_map<int, std::shared_ptr<SSCRRecorder>> g_recorders;
std::unordered_map<int, int> g_sinkOfSession;
std::vector<std::shared_ptr<SSCRRecorder>> g_released;  // still own objects in Unity's context or device
int g_nextId = 1;

IUnityInterfaces *g_interfaces = nullptr;
IUnityGraphics *g_graphics = nullptr;

std::shared_ptr<SSCRRecorder> Find(int session) {
    std::lock_guard<std::mutex> lock(g_mutex);
    auto it = g_recorders.find(session);
    return it == g_recorders.end() ? nullptr : it->second;
}

Slot TakeSlot(int index) {
    if (index < 0 || index >= kSlotCount) return {};
    std::lock_guard<std::mutex> lock(g_mutex);
    Slot slot = std::move(g_slots[index]);
    g_slots[index] = {};
    return slot;
}

void OnRenderEvent(int event) {
    if (event == kCollectEvent) {
        std::vector<std::shared_ptr<SSCRRecorder>> released;
        {
            std::lock_guard<std::mutex> lock(g_mutex);
            released.swap(g_released);
        }
        for (const auto &recorder : released) {
            if (recorder->ReleaseCopyTargets()) continue;
            std::lock_guard<std::mutex> lock(g_mutex);
            g_released.push_back(recorder);
        }
        return;
    }
    Slot slot = TakeSlot(event);
    if (slot.recorder) slot.recorder->CopyFrame(slot.buffer, slot.timestampNs);
}

void UNITY_INTERFACE_API OnDeviceEvent(UnityGfxDeviceEventType event) {
    if (event == kUnityGfxDeviceEventInitialize && g_graphics->GetRenderer() == kUnityGfxRendererVulkan)
        SSCRVulkanOpenDevice(g_interfaces);
    else if (event == kUnityGfxDeviceEventShutdown)
        SSCRVulkanCloseDevice();
}

}  // namespace

extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API UnityPluginLoad(IUnityInterfaces *interfaces) {
    g_interfaces = interfaces;
    g_graphics = interfaces ? interfaces->Get<IUnityGraphics>() : nullptr;
    if (!g_graphics) return;
    g_graphics->RegisterDeviceEventCallback(OnDeviceEvent);
    OnDeviceEvent(kUnityGfxDeviceEventInitialize);  // the device exists already
}

extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API UnityPluginUnload() {
    if (g_graphics) g_graphics->UnregisterDeviceEventCallback(OnDeviceEvent);
    SSCRVulkanCloseDevice();
    g_graphics = nullptr;
}

SSCR_EXPORT void SSCR_RegisterPlugin() {}

SSCR_EXPORT int SSCR_IsReady() { return SSCRVulkanIsOpen() ? 2 : 1; }

SSCR_EXPORT int SSCR_NeedsCollect() {
    std::lock_guard<std::mutex> lock(g_mutex);
    return !g_released.empty();
}

SSCR_EXPORT int SSCR_GetApiVersion() { return SSCR_API_VERSION; }

SSCR_EXPORT int SSCR_GetCapabilities() {
    if (!SSCRJavaIsReady()) return 0;
    return SSCRCapabilityMicrophone | SSCRCapabilitySaveToGallery | (SSCRJavaHevcEncoder().empty() ? 0 : SSCRCapabilityHevc);
}

SSCR_EXPORT int SSCR_GetMicrophonePermission() { return SSCRJavaMicrophonePermission(); }
SSCR_EXPORT void SSCR_RequestMicrophonePermission() { SSCRJavaRequestMicrophonePermission(); }

SSCR_EXPORT int SSCR_SaveToGallery(const char *path, const char *folder) {
    int save = SSCRJavaSaves().Begin();
    SSCRJavaSave(save, path, folder);
    return save;
}

SSCR_EXPORT int SSCR_GetSaveResult(int save, int *errorCode, char *text, int capacity) {
    return SSCRJavaSaves().Take(save, errorCode, text, capacity);
}

SSCR_EXPORT int SSCR_Create(const SSCRConfig *config, const char *path, void *texture, int *errorCode) {
    SSCRErrorCode problem = SSCRCheckConfig(*config, SSCR_GetCapabilities());
    if (problem == SSCRErrorNone && config->recordMicrophone && SSCR_GetMicrophonePermission() != SSCRPermissionGranted)
        problem = SSCRErrorMicrophonePermissionDenied;
    if (problem != SSCRErrorNone) {
        *errorCode = problem;
        return 0;
    }
    if (!texture) {
        *errorCode = SSCRErrorUnsupportedTexture;
        return 0;
    }
    auto recorder = std::make_shared<SSCRRecorder>(*config, path, texture, SSCRVulkanIsOpen());
    int session;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        if (recorder->GameRing()) {
            int sink = g_sinks.Open(recorder->GameRing());
            if (!sink) {
                *errorCode = SSCRErrorEncoderSetupFailed;
                return 0;
            }
            g_sinkOfSession[g_nextId] = sink;
        }
        session = g_nextId++;
        g_recorders[session] = recorder;
    }
    recorder->Start();
    *errorCode = SSCRErrorNone;
    return session;
}

SSCR_EXPORT int SSCR_BeginFrame(int session, int64_t timestampNs) {
    auto recorder = Find(session);
    if (!recorder) return SSCRFrameClosed;
    int buffer = recorder->BeginFrame();
    if (buffer < 0) return buffer;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        for (int i = 0; i < kSlotCount; i++) {
            if (g_slots[i].recorder) continue;
            g_slots[i] = {recorder, timestampNs, buffer};
            return i;
        }
    }
    recorder->AbortFrame(buffer);
    return SSCRFrameDropped;
}

SSCR_EXPORT void SSCR_AbortFrame(int index) {
    Slot slot = TakeSlot(index);
    if (slot.recorder) slot.recorder->AbortFrame(slot.buffer);
}

SSCR_EXPORT void SSCR_Stop(int session, int64_t endNs) {
    if (auto recorder = Find(session)) recorder->Stop(endNs);
}

SSCR_EXPORT void SSCR_SetClock(int session, int64_t elapsedNs, int running) {
    if (auto recorder = Find(session)) recorder->SetClock(elapsedNs, running != 0);
}

SSCR_EXPORT int SSCR_GetAudioSink(int session) {
    std::lock_guard<std::mutex> lock(g_mutex);
    auto it = g_sinkOfSession.find(session);
    return it == g_sinkOfSession.end() ? 0 : it->second;
}

SSCR_EXPORT void SSCR_WriteAudio(int handle, const float *data, int frames, int channels, int sampleRate) {
    g_sinks.Write(handle, data, frames, channels, sampleRate, SSCRHostNow());
}

SSCR_EXPORT void SSCR_Release(int session) {
    std::shared_ptr<SSCRRecorder> recorder;
    int sink = 0;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        auto it = g_recorders.find(session);
        if (it == g_recorders.end()) return;
        recorder = std::move(it->second);
        g_recorders.erase(it);
        auto open = g_sinkOfSession.find(session);
        if (open != g_sinkOfSession.end()) {
            sink = open->second;
            g_sinkOfSession.erase(open);
        }
        g_released.push_back(recorder);
    }
    g_sinks.Close(sink);
    recorder->Cancel();
}

SSCR_EXPORT void SSCR_GetStatus(int session, SSCRStatus *status) {
    auto recorder = Find(session);
    *status = recorder ? recorder->Status() : SSCRStatus{};
}

SSCR_EXPORT int SSCR_GetErrorMessage(int session, char *buffer, int capacity) {
    auto recorder = Find(session);
    std::string message = recorder ? recorder->ErrorMessage() : "";
    int length = std::min((int)message.size(), capacity);
    memcpy(buffer, message.data(), (size_t)length);
    return length;
}

SSCR_EXPORT SSCRRenderEvent SSCR_GetRenderEventFunc() { return &OnRenderEvent; }

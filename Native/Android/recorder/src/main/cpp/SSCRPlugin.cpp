// C functions called from NativeRecorderBackend.cs. Same functions as Native/Apple/SSCRPlugin.mm.
#include "SSCRRecorder.h"

#include "SSCRAudioSinks.h"
#include "SSCRVulkan.h"

#include "IUnityGraphics.h"
#include "IUnityInterface.h"

#include <string.h>

#include <algorithm>
#include <unordered_map>

#define SSCR_EXPORT extern "C" __attribute__((visibility("default")))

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

/// 1 when OpenGL ES can be used, 2 when Unity's Vulkan device can.
SSCR_EXPORT int SSCR_IsReady() { return SSCRVulkanIsOpen() ? 2 : 1; }

/// Not zero while the collect event has something left to free.
SSCR_EXPORT int SSCR_NeedsCollect() {
    std::lock_guard<std::mutex> lock(g_mutex);
    return !g_released.empty();
}

/// Returns a session id, or 0 with *errorCode set.
SSCR_EXPORT int SSCR_Create(const SSCRConfig *config, const char *path, void *texture, int *errorCode) {
    if (!texture) {
        *errorCode = SSCRErrorUnsupportedTexture;
        return 0;
    }
    auto recorder = std::make_shared<SSCRRecorder>(*config, path, texture, SSCRVulkanIsOpen());
    int session;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        if (recorder->AudioRing()) {
            int sink = g_sinks.Open(recorder->AudioRing());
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

/// Returns a slot to pass to the render event, or a negative SSCRFrameRequest.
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

/// Returns the handle for SSCR_WriteAudio, or 0 when the session records no audio.
SSCR_EXPORT int SSCR_GetAudioSink(int session) {
    std::lock_guard<std::mutex> lock(g_mutex);
    auto it = g_sinkOfSession.find(session);
    return it == g_sinkOfSession.end() ? 0 : it->second;
}

/// Audio thread. Does not lock, wait or allocate. A handle that is no longer valid does nothing.
SSCR_EXPORT void SSCR_WriteAudio(int handle, const float *data, int frames, int channels, int sampleRate) {
    g_sinks.Write(handle, data, frames, channels, sampleRate, SSCRHostNow());
}

/// Forgets the session. Cancels it first if the file is not complete.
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

/// Copies UTF-8 text without a terminator and returns its length in bytes.
SSCR_EXPORT int SSCR_GetErrorMessage(int session, char *buffer, int capacity) {
    auto recorder = Find(session);
    std::string message = recorder ? recorder->ErrorMessage() : "";
    int length = std::min((int)message.size(), capacity);
    memcpy(buffer, message.data(), (size_t)length);
    return length;
}

SSCR_EXPORT void (*SSCR_GetRenderEventFunc())(int) { return &OnRenderEvent; }

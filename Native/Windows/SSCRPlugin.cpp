// The functions of SSCRApi.h for Windows, and Unity's plugin hooks.
#include "SSCRRecorder.h"

#include "SSCRAudioSinks.h"
#include "SSCRGallery.h"
#include "SSCRMicrophone.h"
#include "SSCRSaves.h"

#include "IUnityGraphics.h"
#include "IUnityGraphicsD3D11.h"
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

SSCRAudioSinks g_sinks;

std::mutex g_mutex;  // guards everything below
Slot g_slots[kSlotCount];
std::unordered_map<int, std::shared_ptr<SSCRRecorder>> g_recorders;
std::unordered_map<int, int> g_sinkOfSession;
int g_nextId = 1;

IUnityInterfaces *g_interfaces = nullptr;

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

/// Unity's device, or null when Unity uses another graphics API.
ID3D11Device *UnityDevice() {
    IUnityGraphics *graphics = g_interfaces ? g_interfaces->Get<IUnityGraphics>() : nullptr;
    if (!graphics || graphics->GetRenderer() != kUnityGfxRendererD3D11) return nullptr;
    IUnityGraphicsD3D11 *d3d = g_interfaces->Get<IUnityGraphicsD3D11>();
    return d3d ? d3d->GetDevice() : nullptr;
}

void UNITY_INTERFACE_API OnRenderEvent(int event) {
    Slot slot = TakeSlot(event);
    if (slot.recorder) slot.recorder->CopyFrame(slot.buffer, slot.timestampNs, UnityDevice());
}

}  // namespace

extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API UnityPluginLoad(IUnityInterfaces *interfaces) {
    g_interfaces = interfaces;
}

extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API UnityPluginUnload() { g_interfaces = nullptr; }

SSCR_EXPORT void SSCR_RegisterPlugin() {}

SSCR_EXPORT int SSCR_IsReady() { return UnityDevice() != nullptr; }

SSCR_EXPORT int SSCR_GetApiVersion() { return SSCR_API_VERSION; }

SSCR_EXPORT int SSCR_GetCapabilities() {
    const int always = SSCRCapabilityMicrophone | SSCRCapabilitySaveToGallery;
    ID3D11Device *device = UnityDevice();
    if (!device) return always;
    static const bool hasHevc = SSCRHasHevcEncoder(device);
    return always | (hasHevc ? SSCRCapabilityHevc : 0);
}

SSCR_EXPORT int SSCR_GetMicrophonePermission() { return SSCRMicrophone::Permission(); }

// Windows does not ask in the name of desktop apps. The user decides in Windows' settings.
SSCR_EXPORT void SSCR_RequestMicrophonePermission() {}

SSCR_EXPORT int SSCR_SaveToGallery(const char *path, const char *folder) { return SSCRSaveToVideos(path, folder); }

SSCR_EXPORT int SSCR_GetSaveResult(int save, int *errorCode, char *text, int capacity) {
    return SSCRGallerySaves().Take(save, errorCode, text, capacity);
}

SSCR_EXPORT int SSCR_NeedsCollect() { return 0; }

SSCR_EXPORT int SSCR_Create(const SSCRConfig *config, const char *path, void *texture, int *errorCode) {
    SSCRErrorCode problem = SSCRCheckConfig(*config, SSCR_GetCapabilities());
    if (problem == SSCRErrorNone && config->recordMicrophone && SSCR_GetMicrophonePermission() != SSCRPermissionGranted)
        problem = SSCRErrorMicrophonePermissionDenied;
    if (problem != SSCRErrorNone) {
        *errorCode = problem;
        return 0;
    }
    ID3D11Device *device = UnityDevice();
    if (!texture || !device) {
        *errorCode = SSCRErrorUnsupportedTexture;
        return 0;
    }
    auto recorder = std::make_shared<SSCRRecorder>(*config, path, device, static_cast<ID3D11Resource *>(texture));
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

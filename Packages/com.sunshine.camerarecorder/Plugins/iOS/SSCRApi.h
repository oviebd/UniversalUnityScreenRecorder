// GENERATED COPY of Native/Shared/SSCRApi.h. Do not edit.
// The contract between C# and every native recorder. All platforms export exactly these functions.
// The C# side is Runtime/Backends/NativeApi.cs. Change both together and raise SSCR_API_VERSION.
#pragma once

#include <stdint.h>

#if defined(_WIN32)
#define SSCR_EXPORT extern "C" __declspec(dllexport)
#else
#define SSCR_EXPORT extern "C" __attribute__((visibility("default")))
#endif

const int32_t SSCR_API_VERSION = 3;

/// Same values as BackendState in IRecorderBackend.cs.
enum SSCRState : int32_t {
    SSCRStateNone = 0,
    SSCRStateStarting = 1,
    SSCRStateRecording = 2,
    SSCRStateFinishing = 3,
    SSCRStateCompleted = 4,
    SSCRStateFailed = 5,
    SSCRStateCancelled = 6,
};

/// Same values as RecorderErrorCode in RecorderException.cs, which also has codes that only C# uses.
enum SSCRErrorCode : int32_t {
    SSCRErrorNone = 0,
    SSCRErrorUnknown = 1,
    SSCRErrorNotSupported = 2,
    SSCRErrorInvalidSettings = 3,
    SSCRErrorNoFrames = 6,
    SSCRErrorPluginNotLoaded = 9,
    SSCRErrorUnsupportedTexture = 10,
    SSCRErrorEncoderSetupFailed = 11,
    SSCRErrorEncodingFailed = 12,
    SSCRErrorMicrophonePermissionDenied = 14,
    SSCRErrorGalleryPermissionDenied = 15,
    SSCRErrorSaveToGalleryFailed = 16,
};

/// Same values as RecorderCodec.cs.
enum SSCRCodec : int32_t {
    SSCRCodecH264 = 0,
    SSCRCodecHevc = 1,
};

/// Bits returned by SSCR_GetCapabilities. Same values as RecorderCapabilities.cs.
enum SSCRCapability : int32_t {
    SSCRCapabilityHevc = 1,
    SSCRCapabilityMicrophone = 2,
    SSCRCapabilitySaveToGallery = 4,
};

/// Answers of SSCR_GetMicrophonePermission. Same values as BackendPermission in IRecorderBackend.cs.
enum SSCRPermission : int32_t {
    SSCRPermissionNotAsked = 0,
    SSCRPermissionGranted = 1,
    SSCRPermissionDenied = 2,
    SSCRPermissionNotDeclared = 3,  // the app lacks the text or the entry that the system requires
};

/// Answers of SSCR_BeginFrame that are not a slot.
enum SSCRFrameRequest : int32_t {
    SSCRFrameAccepted = 0,
    SSCRFrameDropped = -1,
    SSCRFrameNotReady = -2,
    SSCRFrameClosed = -3,
};

/// Same fields as NativeApi.Config.
struct SSCRConfig {
    int32_t width;
    int32_t height;
    int32_t frameRate;
    int32_t videoBitrate;      // of H.264; HEVC uses SSCRHevcBitrate of it
    int32_t videoCodec;        // SSCRCodec
    int32_t recordAudio;       // the game's sound
    int32_t recordMicrophone;
    int32_t audioBitrate;
    int32_t audioSampleRate;
    float gameVolume;          // 1 leaves the sound as it is
    float microphoneVolume;
};
static_assert(sizeof(SSCRConfig) == 44, "NativeApi.Config has the same layout");

/// Same fields as NativeApi.Status.
struct SSCRStatus {
    int32_t state;             // SSCRState
    int32_t errorCode;         // SSCRErrorCode
    int32_t videoCodec;        // SSCRCodec that the file really has
    int64_t framesWritten;
    int64_t framesDropped;
    int64_t audioFramesWritten;
    int64_t audioFramesLost;
    int64_t audioFramesSilent;
};
static_assert(sizeof(SSCRStatus) == 56, "NativeApi.Status has the same layout");

typedef void (*SSCRRenderEvent)(int event);

/// Returns SSCR_API_VERSION. C# calls it first, so a mismatch gives an error and not a crash.
SSCR_EXPORT int SSCR_GetApiVersion();

/// iOS only: tells Unity about the plugin. Does nothing elsewhere.
SSCR_EXPORT void SSCR_RegisterPlugin();

/// 0 when Unity's graphics device cannot be used. Android: 1 is OpenGL ES, 2 is Vulkan.
SSCR_EXPORT int SSCR_IsReady();

/// SSCRCapability bits of this device.
SSCR_EXPORT int SSCR_GetCapabilities();

/// SSCRPermission. Does not ask the user.
SSCR_EXPORT int SSCR_GetMicrophonePermission();

/// Asks the user if that has not happened yet, and returns at once. Watch the permission.
SSCR_EXPORT void SSCR_RequestMicrophonePermission();

/// Starts a recording. Returns a session id, or 0 with *errorCode set. `path` is UTF-8.
SSCR_EXPORT int SSCR_Create(const SSCRConfig *config, const char *path, void *texture, int *errorCode);

/// Reserves a frame. Returns a slot for the render event, or a negative SSCRFrameRequest.
/// Each slot goes to the render event or to SSCR_AbortFrame exactly once.
SSCR_EXPORT int SSCR_BeginFrame(int session, int64_t timestampNs);
SSCR_EXPORT void SSCR_AbortFrame(int slot);

/// Recorded time is at this value now, and runs or stands still.
SSCR_EXPORT void SSCR_SetClock(int session, int64_t elapsedNs, int running);

/// Returns the handle for SSCR_WriteAudio, or 0 when the session records no audio.
SSCR_EXPORT int SSCR_GetAudioSink(int session);

/// Audio thread. Does not lock, wait or allocate. A handle that is no longer valid does nothing.
SSCR_EXPORT void SSCR_WriteAudio(int sink, const float *samples, int frames, int channels, int sampleRate);

/// Finishes the file in the background. Watch the status for the result.
SSCR_EXPORT void SSCR_Stop(int session, int64_t endNs);

/// Forgets the session. Cancels it first if the file is not complete.
SSCR_EXPORT void SSCR_Release(int session);

/// Not zero while the collect event has graphics objects to free. Always 0 except on Android.
SSCR_EXPORT int SSCR_NeedsCollect();

SSCR_EXPORT void SSCR_GetStatus(int session, SSCRStatus *status);

/// Copies UTF-8 text without a terminator and returns its length in bytes.
SSCR_EXPORT int SSCR_GetErrorMessage(int session, char *buffer, int capacity);

/// Copies a finished video in the background to where the user looks for videos: the Movies folder on
/// macOS and Android, Videos on Windows, Photos on iOS. Never replaces a file. `folder` is made inside,
/// may be empty and separates with '/'. iOS ignores it.
/// Returns a save id, or 0 when this device cannot do it.
SSCR_EXPORT int SSCR_SaveToGallery(const char *path, const char *folder);

/// Returns -1 while the copy runs. After that it returns the length of `text` and forgets the id.
/// The UTF-8 text without a terminator is the new place, or the reason when *errorCode is set.
SSCR_EXPORT int SSCR_GetSaveResult(int save, int *errorCode, char *text, int capacity);

/// The function to pass to CommandBuffer.IssuePluginEvent, with a slot as the event.
SSCR_EXPORT SSCRRenderEvent SSCR_GetRenderEventFunc();

/// HEVC needs about three quarters of the bitrate for the same quality. Measured with the hardware
/// encoders of an Apple chip; the 50% that is often named was clearly worse there.
inline int32_t SSCRHevcBitrate(int32_t h264Bitrate) { return (int32_t)((int64_t)h264Bitrate * 3 / 4); }

/// The checks that every SSCR_Create does first. A feature that no recorder has yet is refused,
/// so that it cannot be ignored without anyone noticing.
inline SSCRErrorCode SSCRCheckConfig(const SSCRConfig &config, int capabilities) {
    if (config.videoCodec != SSCRCodecH264 && config.videoCodec != SSCRCodecHevc) return SSCRErrorInvalidSettings;
    if (config.videoCodec == SSCRCodecHevc && !(capabilities & SSCRCapabilityHevc)) return SSCRErrorNotSupported;
    if (config.recordMicrophone && !(capabilities & SSCRCapabilityMicrophone)) return SSCRErrorNotSupported;
    // The mixer, and with it the volume, comes with the microphone.
    if (config.recordAudio && config.gameVolume != 1 && !(capabilities & SSCRCapabilityMicrophone)) return SSCRErrorNotSupported;
    return SSCRErrorNone;
}

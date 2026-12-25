// The Android recorder: MediaCodec and MediaMuxer through the NDK.
#pragma once

#include <EGL/egl.h>
#include <EGL/eglext.h>
#include <GLES3/gl31.h>
#include <android/hardware_buffer.h>
#include <android/native_window.h>
#include <media/NdkMediaCodec.h>
#include <media/NdkMediaMuxer.h>

#include <atomic>
#include <condition_variable>
#include <cstdint>
#include <deque>
#include <memory>
#include <mutex>
#include <string>
#include <vector>

class SSCRAudioRing;
class SSCRAudioTimeline;
class SSCRVulkanFrames;

// Same values as BackendState in IRecorderBackend.cs.
enum SSCRState : int32_t {
    SSCRStateNone = 0,
    SSCRStateStarting = 1,
    SSCRStateRecording = 2,
    SSCRStateFinishing = 3,
    SSCRStateCompleted = 4,
    SSCRStateFailed = 5,
    SSCRStateCancelled = 6,
};

// Same values as RecorderErrorCode in RecorderException.cs.
enum SSCRErrorCode : int32_t {
    SSCRErrorNone = 0,
    SSCRErrorUnknown = 1,
    SSCRErrorNoFrames = 6,
    SSCRErrorPluginNotLoaded = 9,
    SSCRErrorUnsupportedTexture = 10,
    SSCRErrorEncoderSetupFailed = 11,
    SSCRErrorEncodingFailed = 12,
};

struct SSCRConfig {
    int32_t width;
    int32_t height;
    int32_t frameRate;
    int32_t videoBitrate;
    int32_t recordAudio;
    int32_t audioBitrate;
    int32_t audioSampleRate;
};

struct SSCRStatus {
    int32_t state;
    int32_t errorCode;
    int64_t framesWritten;
    int64_t framesDropped;
    int64_t audioFramesWritten;
    int64_t audioFramesLost;
    int64_t audioFramesSilent;
};

enum SSCRFrameRequest : int32_t {
    SSCRFrameDropped = -1,
    SSCRFrameNotReady = -2,
    SSCRFrameClosed = -3,
};

int64_t SSCRHostNow();

/// One recording. A frame is reserved on the main thread and copied on Unity's render thread, with
/// OpenGL ES into a shared GPU buffer and with Vulkan into memory that the CPU can read. The video thread, which has its own EGL context, draws that buffer into
/// the encoder. The writer thread moves encoded data and sound into the file. Only those two
/// private threads ever wait.
class SSCRRecorder : public std::enable_shared_from_this<SSCRRecorder> {
public:
    SSCRRecorder(const SSCRConfig &config, std::string path, void *texture, bool vulkan);
    ~SSCRRecorder();

    /// Opens the encoder on the writer thread. Watch the status for the result.
    void Start();

    /// Reserves a buffer and returns its index, or a negative SSCRFrameRequest. The index must be
    /// passed to CopyFrame or AbortFrame exactly once.
    int BeginFrame();
    void AbortFrame(int buffer);

    /// Render thread, with Unity's context current. Leaves Unity's graphics state as it was.
    void CopyFrame(int buffer, int64_t timestampNs);
    /// Render thread, after Cancel or the end. Frees what belongs to Unity's context or device.
    /// False when the GPU or a thread still needs it; then call this again in a later frame.
    bool ReleaseCopyTargets();

    /// Null when audio is not recorded.
    std::shared_ptr<SSCRAudioRing> AudioRing() const { return _ring; }
    void SetClock(int64_t elapsedNs, bool running);

    void Stop(int64_t endNs);
    /// Stops without keeping the file. Does nothing when the file is already complete.
    void Cancel();

    SSCRStatus Status();
    std::string ErrorMessage();

private:
    static const int kBufferCount = 4;

    struct Buffer {
        AHardwareBuffer *memory = nullptr;
        EGLImageKHR image = EGL_NO_IMAGE_KHR;
        bool used = false;          // guarded by _mutex
        GLuint copyTexture = 0;     // render thread, Unity's context
        GLuint copyFramebuffer = 0;
        GLuint drawTexture = 0;     // video thread
    };
    struct Job {
        int buffer;
        int64_t timestampNs;
        EGLSyncKHR copied;  // not used with Vulkan
    };
    struct ClockMark {
        int64_t hostNs;
        int64_t elapsedNs;
        bool running;
    };
    struct Sample {
        bool audio;
        std::vector<uint8_t> data;
        AMediaCodecBufferInfo info;
    };

    // Writer thread.
    void RunWriter();
    bool OpenFile();
    bool OpenVideoEncoder();
    bool OpenAudioEncoder();
    void WriteUntilDone();
    bool Drain(AMediaCodec *codec, bool audio, int64_t timeoutUs);
    bool Write(bool audio, const uint8_t *data, const AMediaCodecBufferInfo &info);
    bool WriteNow(bool audio, const uint8_t *data, const AMediaCodecBufferInfo &info);
    void CollectAudio(int64_t untilNs);
    void WriteAudio();
    bool FeedAudio(int64_t minimum);
    bool FinishAudio(int64_t stopHostNs, int64_t endNs);
    void Close();

    // Video thread.
    void RunVideo();
    std::string OpenVideoThread();
    std::string OpenSharedBuffers();
    std::string OpenSharedBuffer(Buffer &buffer, uint64_t usage);
    std::string OpenVulkanBuffers();
    /// Waits until the GPU has copied the frame. False when it will not be used.
    bool WaitForCopy(const Job &job);
    bool UploadFrame(int index);
    void DrawFrame(const Job &job);
    void CloseVideoThread();

    bool EnsureCopyTarget(Buffer &buffer);
    EGLSyncKHR CopyWithOpenGl(int index);
    bool CopyWithVulkan(int index);
    /// Any thread. The first problem ends the recording.
    bool Problem(SSCRErrorCode code, const std::string &message);
    bool Ended();
    void EndFrame(int buffer, bool dropped);

    const SSCRConfig _config;
    const std::string _path;
    const GLuint _source;  // OpenGL ES
    const std::unique_ptr<SSCRVulkanFrames> _vulkan;  // null with OpenGL ES
    const EGLDisplay _display;
    std::shared_ptr<SSCRAudioRing> _ring;

    std::mutex _mutex;
    std::condition_variable _changed;
    // Guarded by _mutex.
    SSCRState _state = SSCRStateStarting;
    SSCRErrorCode _problemCode = SSCRErrorNone;
    std::string _problem;
    std::deque<Job> _jobs;
    std::vector<ClockMark> _clockMarks;
    int _inFlight = 0;
    int64_t _written = 0;
    int64_t _dropped = 0;
    int64_t _stopHostNs = 0;
    int64_t _endNs = -1;
    int64_t _lastTimestampNs = -1;
    bool _videoReady = false;
    bool _videoDone = false;
    int64_t _audioWritten = 0;
    int64_t _audioLost = 0;
    int64_t _audioSilent = 0;

    Buffer _buffers[kBufferCount];
    std::atomic<bool> _threadsDone{false};

    // Render thread.
    int _sourceIsSrgb = -1;
    EGLContext _copyContext = EGL_NO_CONTEXT;

    // Set by the writer thread before the video thread starts.
    AMediaCodec *_video = nullptr;
    ANativeWindow *_window = nullptr;

    // Video thread.
    EGLContext _context = EGL_NO_CONTEXT;
    EGLSurface _surface = EGL_NO_SURFACE;
    GLuint _program = 0;
    GLuint _vertexArray = 0;
    Buffer _upload;  // Vulkan only

    // Writer thread.
    int _file = -1;
    bool _createdFile = false;
    AMediaMuxer *_muxer = nullptr;
    bool _muxerStarted = false;
    ssize_t _videoTrack = -1;
    ssize_t _audioTrack = -1;
    std::vector<Sample> _waiting;  // until both tracks are known
    size_t _waitingBytes = 0;
    bool _videoEnded = false;
    bool _audioEnded = false;
    AMediaCodec *_audio = nullptr;
    int _audioRate = 0;
    int64_t _audioDelayUs = 0;
    std::unique_ptr<SSCRAudioTimeline> _timeline;
    std::vector<float> _audioBlock;
    int64_t _audioPosition = 0;
    int64_t _audioDiscarded = 0;
    int64_t _nextAudioNs = 0;
    bool _audioFinished = false;
    bool _audioEndQueued = false;
    int64_t _lastUs[2] = {-1, -1};
};

// The Windows recorder: Direct3D 11 and Media Foundation's Sink Writer.
#pragma once

#include <windows.h>

#include <d3d11_4.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>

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

/// Owns one reference to a COM object.
template <class T>
class SSCRCom {
public:
    SSCRCom() = default;
    SSCRCom(const SSCRCom &other) : _object(other._object) {
        if (_object) _object->AddRef();
    }
    SSCRCom &operator=(SSCRCom other) {
        std::swap(_object, other._object);
        return *this;
    }
    ~SSCRCom() { Reset(); }
    void Reset() {
        T *object = _object;
        _object = nullptr;
        if (object) object->Release();
    }
    T *Get() const { return _object; }
    T *operator->() const { return _object; }
    explicit operator bool() const { return _object != nullptr; }
    /// For functions that return an object. Releases the old one.
    T **Put() {
        Reset();
        return &_object;
    }
    void **PutVoid() { return reinterpret_cast<void **>(Put()); }

private:
    T *_object = nullptr;
};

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

/// One recording. A texture is reserved on the main thread and filled on Unity's render thread. The
/// video thread, which has its own Direct3D device, converts it and passes it to the Sink Writer.
/// The writer thread opens and closes the file and writes the sound. Only those two private
/// threads ever wait.
class SSCRRecorder : public std::enable_shared_from_this<SSCRRecorder> {
public:
    SSCRRecorder(const SSCRConfig &config, std::string path, ID3D11Device *unityDevice, ID3D11Resource *source);
    ~SSCRRecorder();

    /// Opens the encoder on the writer thread. Watch the status for the result.
    void Start();

    /// Reserves a texture and returns its index, or a negative SSCRFrameRequest. The index must be
    /// passed to CopyFrame or AbortFrame exactly once.
    int BeginFrame();
    void AbortFrame(int buffer);

    /// Render thread. `unityDevice` is Unity's current device.
    void CopyFrame(int buffer, int64_t timestampNs, ID3D11Device *unityDevice);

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

    // One texture seen from two devices. Its mutex has key 0 while it is free and 1 once it is filled.
    struct Buffer {
        bool used = false;  // guarded by _mutex
        SSCRCom<ID3D11Texture2D> unityTexture;
        SSCRCom<IDXGIKeyedMutex> unityMutex;
        SSCRCom<IDXGIKeyedMutex> mutex;
        SSCRCom<ID3D11ShaderResourceView> view;
    };
    struct Job {
        int buffer;
        int64_t timestampNs;
    };
    struct ClockMark {
        int64_t hostNs;
        int64_t elapsedNs;
        bool running;
    };

    // Writer thread.
    void RunWriter();
    bool OpenDevice();
    bool OpenBuffers();
    bool OpenConverter();
    /// Returns a description of what failed, or an empty text.
    std::string OpenHardwareFrames();
    std::string OpenSinkWriter(bool hardware);
    std::string OpenVideoStream(bool hardware);
    std::string OpenAudioStream();
    void CloseSinkWriter();
    void CorrectFile();
    void WriteUntilDone();
    void CollectAudio(int64_t untilNs);
    void WriteAudio();
    bool FeedAudio(int64_t minimum);
    bool FinishAudio(int64_t stopHostNs, int64_t endNs);

    // Video thread.
    void RunVideo();
    void EncodeFrame(const Job &job);
    bool NewHardwareSample(SSCRCom<IMFSample> *sample, SSCRCom<ID3D11RenderTargetView> targets[2]);
    bool ReadBack(SSCRCom<IMFSample> *sample);
    void Convert(ID3D11ShaderResourceView *source, ID3D11RenderTargetView *luma, ID3D11RenderTargetView *chroma);
    /// Writes the frame that was held back, because only now it is known how long it lasts.
    bool WriteHeldFrame(int64_t endNs);
    bool WriteSample(IMFSample *sample);
    void WaitForEncoder();

    /// Any thread. The first problem ends the recording. Always returns false.
    bool Problem(SSCRErrorCode code, const std::string &message);
    /// Adds the reason when the graphics device was lost.
    bool DeviceProblem(SSCRErrorCode code, const char *what, HRESULT result);
    bool Ended();
    void SetFlag(bool *flag, bool value);
    void EndFrame(int buffer, bool dropped);

    const SSCRConfig _config;
    const std::string _path;
    SSCRCom<ID3D11Device> _unityDevice;
    SSCRCom<ID3D11Resource> _source;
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
    bool _encoderReady = false;   // the Sink Writer accepts frames
    bool _discardEarly = false;   // the hardware encoder did not open, so its frames are useless
    bool _videoDone = false;
    int64_t _audioWritten = 0;
    int64_t _audioLost = 0;
    int64_t _audioSilent = 0;

    Buffer _buffers[kBufferCount];

    // Made by the writer thread, then used by the video thread.
    SSCRCom<ID3D11Device> _device;
    SSCRCom<ID3D11DeviceContext> _context;
    SSCRCom<ID3D11VertexShader> _vertexShader;
    SSCRCom<ID3D11PixelShader> _lumaShader;
    SSCRCom<ID3D11PixelShader> _chromaShader;
    SSCRCom<IMFSinkWriter> _writer;
    DWORD _videoStream = 0;
    DWORD _audioStream = 0;
    // Hardware encoder: NV12 textures.
    SSCRCom<IMFDXGIDeviceManager> _deviceManager;
    SSCRCom<IMFVideoSampleAllocatorEx> _allocator;
    // Software encoder: two planes that are read back.
    struct Plane {
        SSCRCom<ID3D11Texture2D> texture;
        SSCRCom<ID3D11RenderTargetView> target;
        SSCRCom<ID3D11Texture2D> staging;
    };
    Plane _planes[2];

    // Video thread.
    SSCRCom<IMFSample> _held;
    int64_t _heldNs = 0;
    std::deque<SSCRCom<IMFSample>> _early;  // converted while the encoder was still opening
    int64_t _firstNs = 0;  // times of the first two frames in the file
    int64_t _secondNs = -1;

    // Writer thread.
    SSCRCom<IMFByteStream> _file;
    bool _createdFile = false;
    int _audioRate = 0;
    std::unique_ptr<SSCRAudioTimeline> _timeline;
    std::vector<float> _audioBlock;
    int64_t _audioPosition = 0;
    int64_t _nextAudioNs = 0;
    bool _audioFinished = false;
};

#include "SSCRRecorder.h"

#include "SSCRAudioMixer.h"
#include "SSCRMicrophone.h"
#include "SSCRMp4Fix.h"
#include "SSCRText.h"

#include <codecapi.h>
#include <d3dcompiler.h>
#include <mferror.h>
#include <mftransform.h>

#include <math.h>
#include <stdio.h>
#include <string.h>

#include <algorithm>
#include <chrono>
#include <thread>

namespace {

const int64_t kMs = 1000000;
const int64_t kSecond = 1000 * kMs;

// How long a stop waits for frames that never reach the render thread.
const int64_t kFrameWaitNs = 500 * kMs;
const DWORD kGpuWaitMs = 1000;
// Frames that may wait in the encoder before the video thread slows down. Encoders keep a few
// frames for themselves, so after a short wait the frame is passed on anyway.
const uint64_t kQueuedFrames = 16;
const int64_t kQueueWaitNs = 250 * kMs;
// With this many the encoder is stuck.
const uint64_t kMaxQueuedFrames = 60;
const int64_t kStuckNs = 5 * kSecond;
// Hardware encoders need up to half a second to open. Frames that wait for that, as NV12 textures.
const size_t kMaxEarlyFrames = 30;

// Same values as in Native/Apple/SSCRRecorder.mm, where they are explained.
const int kRingSeconds = 3;
const int64_t kAudioIntervalNs = 50 * kMs;
const int64_t kAudioDelayNs = 50 * kMs;
const int64_t kAudioStallNs = 250 * kMs;
const int64_t kAudioStopWaitNs = 100 * kMs;
const int64_t kMinAudioChunk = 1024;

std::string Failed(const char *what, HRESULT result) { return SSCRFormat("%s failed (0x%08lx).", what, (unsigned long)result); }

/// Test aids, switched on with the value 1 of an environment variable.
bool IsSet(const char *variable) {
    char value[4] = "";
    return GetEnvironmentVariableA(variable, value, sizeof(value)) == 1 && value[0] == '1';
}
/// Skips the hardware encoder.
bool WantsSoftwareEncoder() { return IsSet("SSCR_SOFTWARE_ENCODER"); }
/// Lets the encoder use B-frames, as if it ignored our wish.
bool WantsBFrames() { return IsSet("SSCR_BFRAMES"); }
/// Also takes Microsoft's slow HEVC encoder, to test the files on a PC without a better one.
bool WantsAnyHevcEncoder() { return IsSet("SSCR_ANY_HEVC"); }

void NameThread(const wchar_t *name) {
    // Not in every Windows 10 version.
    using Function = HRESULT(WINAPI *)(HANDLE, PCWSTR);
    auto set = reinterpret_cast<Function>(
        reinterpret_cast<void *>(GetProcAddress(GetModuleHandleW(L"kernel32.dll"), "SetThreadDescription")));
    if (set) set(GetCurrentThread(), name);
}

/// Functions that are looked up at run time, so that a game also starts on Windows "N" editions,
/// which come without Media Foundation.
struct Api {
    decltype(&::MFStartup) startup;
    decltype(&::MFShutdown) shutdown;
    decltype(&::MFCreateFile) createFile;
    decltype(&::MFCreateAttributes) createAttributes;
    decltype(&::MFCreateMediaType) createMediaType;
    decltype(&::MFCreateSample) createSample;
    decltype(&::MFCreateMemoryBuffer) createMemoryBuffer;
    decltype(&::MFCreateDXGIDeviceManager) createDeviceManager;
    decltype(&::MFCreateVideoSampleAllocatorEx) createAllocator;
    decltype(&::MFCreateSinkWriterFromURL) createSinkWriter;
    decltype(&::MFTEnumEx) findTransforms;
    decltype(&::D3DCompile) compile;
    std::string missing;
};

const Api &GetApi() {
    static const Api api = [] {
        Api a = {};
        auto load = [&a](const wchar_t *library, const char *name, auto *function) {
            HMODULE module = LoadLibraryExW(library, nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
            void *address = module ? reinterpret_cast<void *>(GetProcAddress(module, name)) : nullptr;
            if (!address && a.missing.empty()) a.missing = name;
            *function = reinterpret_cast<std::remove_pointer_t<decltype(function)>>(address);
        };
        load(L"mfplat.dll", "MFStartup", &a.startup);
        load(L"mfplat.dll", "MFShutdown", &a.shutdown);
        load(L"mfplat.dll", "MFCreateFile", &a.createFile);
        load(L"mfplat.dll", "MFCreateAttributes", &a.createAttributes);
        load(L"mfplat.dll", "MFCreateMediaType", &a.createMediaType);
        load(L"mfplat.dll", "MFCreateSample", &a.createSample);
        load(L"mfplat.dll", "MFCreateMemoryBuffer", &a.createMemoryBuffer);
        load(L"mfplat.dll", "MFCreateDXGIDeviceManager", &a.createDeviceManager);
        load(L"mfplat.dll", "MFCreateVideoSampleAllocatorEx", &a.createAllocator);
        load(L"mfreadwrite.dll", "MFCreateSinkWriterFromURL", &a.createSinkWriter);
        load(L"mfplat.dll", "MFTEnumEx", &a.findTransforms);
        load(L"d3dcompiler_47.dll", "D3DCompile", &a.compile);
        return a;
    }();
    return api;
}

// One triangle that covers the whole target. The pixels are the gamma-encoded values that belong
// in the video, so this is plain BT.709 with limited range. Chroma lies on the left luma column.
const char *const kShaders = R"(
Texture2D<float4> source : register(t0);

float4 VertexMain(uint id : SV_VertexID) : SV_Position {
    return float4(id == 2 ? 3 : -1, id == 1 ? 3 : -1, 0, 1);  // clockwise, else it is culled
}

float Luma(float3 c) { return dot(c, float3(0.2126, 0.7152, 0.0722)); }

float LumaMain(float4 position : SV_Position) : SV_Target {
    return (16 + 219 * Luma(source.Load(int3(position.xy, 0)).rgb)) / 255;
}

float3 Row(int2 p) {
    int left = max(p.x - 1, 0);
    return (source.Load(int3(left, p.y, 0)).rgb + 2 * source.Load(int3(p, 0)).rgb +
            source.Load(int3(p.x + 1, p.y, 0)).rgb) / 4;
}

float2 ChromaMain(float4 position : SV_Position) : SV_Target {
    int2 p = int2(position.xy) * 2;
    float3 c = (Row(p) + Row(p + int2(0, 1))) / 2;
    return (128 + 224 * float2((c.b - Luma(c)) / 1.8556, (c.r - Luma(c)) / 1.5748)) / 255;
})";

/// Sets what the encoder's input and output have in common.
HRESULT DescribeVideo(IMFMediaType *type, const GUID &format, const SSCRConfig &config) {
    HRESULT result = type->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
    if (SUCCEEDED(result)) result = type->SetGUID(MF_MT_SUBTYPE, format);
    if (SUCCEEDED(result)) result = type->SetUINT64(MF_MT_FRAME_SIZE, ((UINT64)config.width << 32) | (UINT32)config.height);
    if (SUCCEEDED(result)) result = type->SetUINT64(MF_MT_FRAME_RATE, ((UINT64)config.frameRate << 32) | 1);
    if (SUCCEEDED(result)) result = type->SetUINT64(MF_MT_PIXEL_ASPECT_RATIO, (1ull << 32) | 1);
    if (SUCCEEDED(result)) result = type->SetUINT32(MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive);
    if (SUCCEEDED(result)) result = type->SetUINT32(MF_MT_VIDEO_PRIMARIES, MFVideoPrimaries_BT709);
    if (SUCCEEDED(result)) result = type->SetUINT32(MF_MT_TRANSFER_FUNCTION, MFVideoTransFunc_709);
    if (SUCCEEDED(result)) result = type->SetUINT32(MF_MT_YUV_MATRIX, MFVideoTransferMatrix_BT709);
    if (SUCCEEDED(result)) result = type->SetUINT32(MF_MT_VIDEO_NOMINAL_RANGE, MFNominalRange_16_235);
    return result;
}

HRESULT DescribeInput(IMFMediaType *type, const SSCRConfig &config) {
    HRESULT result = DescribeVideo(type, MFVideoFormat_NV12, config);
    if (SUCCEEDED(result)) result = type->SetUINT32(MF_MT_DEFAULT_STRIDE, (UINT32)config.width);
    if (SUCCEEDED(result)) result = type->SetUINT32(MF_MT_ALL_SAMPLES_INDEPENDENT, TRUE);
    return result;
}

}  // namespace

void SSCRLog(const std::string &text) {
    static const std::wstring path = [] {
        wchar_t name[1024];
        DWORD length = GetEnvironmentVariableW(L"SSCR_LOG", name, 1024);
        return std::wstring(name, length < 1024 ? length : 0);
    }();
    if (path.empty()) return;
    static std::mutex mutex;
    std::lock_guard<std::mutex> lock(mutex);
    FILE *file = _wfopen(path.c_str(), L"a");
    if (!file) return;
    fprintf(file, "%10.3f %s\n", (double)SSCRHostNow() / 1e9, text.c_str());
    fclose(file);
}

int64_t SSCRHostNow() {
    static const int64_t frequency = [] {
        LARGE_INTEGER value;
        QueryPerformanceFrequency(&value);
        return (int64_t)value.QuadPart;
    }();
    LARGE_INTEGER now;
    QueryPerformanceCounter(&now);
    // Split so that the multiplication cannot overflow.
    return now.QuadPart / frequency * kSecond + now.QuadPart % frequency * kSecond / frequency;
}

bool SSCRHasHevcEncoder(ID3D11Device *device) {
    const Api &api = GetApi();
    SSCRCom<IDXGIDevice> dxgi;
    SSCRCom<IDXGIAdapter> adapter;
    DXGI_ADAPTER_DESC card = {};
    if (!api.missing.empty() || FAILED(device->QueryInterface(__uuidof(IDXGIDevice), dxgi.PutVoid())) ||
        FAILED(dxgi->GetAdapter(adapter.Put())) || FAILED(adapter->GetDesc(&card)))
        return false;
    if (FAILED(api.startup(MF_VERSION, MFSTARTUP_LITE))) return false;

    const MFT_REGISTER_TYPE_INFO hevc = {MFMediaType_Video, MFVideoFormat_HEVC};
    IMFActivate **encoders = nullptr;
    UINT32 count = 0;
    bool found = false;
    // A laptop can have two GPUs, and only the encoder of Unity's GPU can read our textures.
    const std::wstring vendor = SSCRWide(SSCRFormat("VEN_%04X", card.VendorId));
    if (SUCCEEDED(api.findTransforms(MFT_CATEGORY_VIDEO_ENCODER, MFT_ENUM_FLAG_HARDWARE | MFT_ENUM_FLAG_SORTANDFILTER, nullptr, &hevc,
                                     &encoders, &count))) {
        for (UINT32 i = 0; i < count; i++) {
            wchar_t name[128] = L"", maker[32] = L"";
            encoders[i]->GetString(MFT_FRIENDLY_NAME_Attribute, name, 128, nullptr);
            encoders[i]->GetString(MFT_ENUM_HARDWARE_VENDOR_ID_Attribute, maker, 32, nullptr);
            SSCRLog(SSCRFormat("found HEVC encoder %ls, %ls", name, maker));
            found |= lstrcmpiW(maker, vendor.c_str()) == 0;
            encoders[i]->Release();
        }
        CoTaskMemFree(encoders);
    }
    api.shutdown();
    return found || WantsAnyHevcEncoder();
}

SSCRRecorder::SSCRRecorder(const SSCRConfig &config, std::string path, ID3D11Device *unityDevice, ID3D11Resource *source)
    : _config(config), _path(std::move(path)), _codec((SSCRCodec)config.videoCodec) {
    unityDevice->AddRef();
    *_unityDevice.Put() = unityDevice;
    source->AddRef();
    *_source.Put() = source;
    // Room for the microphone's rate too, which is known only when it opens.
    const int64_t capacity = (int64_t)std::max(config.audioSampleRate, 48000) * kRingSeconds;
    if (config.recordAudio) _gameRing = std::make_shared<SSCRAudioRing>(capacity);
    if (config.recordMicrophone) _microphoneRing = std::make_shared<SSCRAudioRing>(capacity);
}

SSCRRecorder::~SSCRRecorder() {
    if (!_device) return;
    // Direct3D really frees textures and views only when the commands that used them are flushed.
    _held.Reset();
    _early.clear();
    CloseSinkWriter();
    _vertexShader.Reset();
    _lumaShader.Reset();
    _chromaShader.Reset();
    for (Buffer &buffer : _buffers) buffer = Buffer();
    if (_context) {
        _context->ClearState();
        _context->Flush();
        _context.Reset();
    }
    // Shows in the log whether something still holds on to our device.
    ID3D11Device *device = _device.Get();
    device->AddRef();
    _device.Reset();
    SSCRLog(SSCRFormat("released, %lu references to the device left", device->Release()));
}

void SSCRRecorder::Start() {
    std::thread([self = shared_from_this()] { self->RunWriter(); }).detach();
}

bool SSCRRecorder::Problem(SSCRErrorCode code, const std::string &message) {
    SSCRLog("problem: " + message);
    {
        std::lock_guard<std::mutex> lock(_mutex);
        if (_problemCode == SSCRErrorNone) {
            _problemCode = code;
            _problem = message;
        }
    }
    _changed.notify_all();
    return false;
}

bool SSCRRecorder::DeviceProblem(SSCRErrorCode code, const char *what, HRESULT result) {
    HRESULT ours = _device ? _device->GetDeviceRemovedReason() : S_OK;
    HRESULT unitys = _unityDevice->GetDeviceRemovedReason();
    if (FAILED(ours) || FAILED(unitys))
        return Problem(code, SSCRFormat("The graphics device was lost, for example because its driver was updated or reset (0x%08lx).",
                                    (unsigned long)(FAILED(unitys) ? unitys : ours)));
    return Problem(code, Failed(what, result));
}

/// True when the file will not be kept.
bool SSCRRecorder::Ended() {
    std::lock_guard<std::mutex> lock(_mutex);
    return _state == SSCRStateCancelled || _problemCode != SSCRErrorNone;
}

void SSCRRecorder::SetFlag(bool *flag, bool value) {
    {
        std::lock_guard<std::mutex> lock(_mutex);
        *flag = value;
    }
    _changed.notify_all();
}

// ---------------------------------------------------------------- Main thread

int SSCRRecorder::BeginFrame() {
    std::lock_guard<std::mutex> lock(_mutex);
    if (_problemCode != SSCRErrorNone) return SSCRFrameClosed;
    if (_state == SSCRStateStarting) return SSCRFrameNotReady;
    if (_state != SSCRStateRecording) return SSCRFrameClosed;
    for (int i = 0; i < kBufferCount; i++) {
        if (_buffers[i].used) continue;
        _buffers[i].used = true;
        _inFlight++;
        return i;
    }
    _dropped++;
    return SSCRFrameDropped;
}

void SSCRRecorder::AbortFrame(int buffer) { EndFrame(buffer, true); }

void SSCRRecorder::EndFrame(int buffer, bool dropped) {
    {
        std::lock_guard<std::mutex> lock(_mutex);
        _buffers[buffer].used = false;
        _inFlight--;
        if (dropped) _dropped++;
    }
    _changed.notify_all();
}

void SSCRRecorder::SetClock(int64_t elapsedNs, bool running) {
    if (!_gameRing && !_microphoneRing) return;
    std::lock_guard<std::mutex> lock(_mutex);
    _clockMarks.push_back({SSCRHostNow(), elapsedNs, running});
}

void SSCRRecorder::Stop(int64_t endNs) {
    {
        std::lock_guard<std::mutex> lock(_mutex);
        if (_state != SSCRStateStarting && _state != SSCRStateRecording) return;
        _state = SSCRStateFinishing;
        _stopHostNs = SSCRHostNow();
        _endNs = endNs;
    }
    _changed.notify_all();
}

void SSCRRecorder::Cancel() {
    {
        std::lock_guard<std::mutex> lock(_mutex);
        if (_state == SSCRStateCompleted || _state == SSCRStateFailed) return;
        _state = SSCRStateCancelled;
    }
    _changed.notify_all();
}

SSCRStatus SSCRRecorder::Status() {
    std::lock_guard<std::mutex> lock(_mutex);
    return {_state,  _state == SSCRStateFailed ? _problemCode : SSCRErrorNone, _codec,
            _written, _dropped, _audioWritten, _audioLost, _audioSilent};
}

std::string SSCRRecorder::ErrorMessage() {
    std::lock_guard<std::mutex> lock(_mutex);
    return _problem;
}

// ---------------------------------------------------------------- Render thread

void SSCRRecorder::CopyFrame(int index, int64_t timestampNs, ID3D11Device *unityDevice) {
    bool usable = false;
    if (unityDevice != _unityDevice.Get()) {
        Problem(SSCRErrorEncodingFailed, "Unity replaced its graphics device.");
    } else if (!Ended()) {
        Buffer &buffer = _buffers[index];
        // The texture was reserved, so it is free and this does not wait.
        HRESULT result = buffer.unityMutex->AcquireSync(0, 0);
        if (result == S_OK) {
            SSCRCom<ID3D11DeviceContext> context;
            unityDevice->GetImmediateContext(context.Put());
            context->CopySubresourceRegion(buffer.unityTexture.Get(), 0, 0, 0, 0, _source.Get(), 0, nullptr);
            result = buffer.unityMutex->ReleaseSync(1);
        }
        usable = result == S_OK;
        if (!usable) DeviceProblem(SSCRErrorEncodingFailed, "Copying a frame", result);
    }
    if (usable) {
        std::lock_guard<std::mutex> lock(_mutex);
        usable = !_videoDone;  // else too late, the encoder is closed
        if (usable) _jobs.push_back({index, timestampNs});
    }
    if (usable)
        _changed.notify_all();
    else
        AbortFrame(index);
}

// ---------------------------------------------------------------- Video thread

void SSCRRecorder::RunVideo() {
    NameThread(L"SSCR Video");
    CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    {
        std::lock_guard<std::mutex> lock(_mutex);
        // From here on frames are accepted.
        if (_problemCode == SSCRErrorNone && _state == SSCRStateStarting) _state = SSCRStateRecording;
    }

    std::unique_lock<std::mutex> lock(_mutex);
    while (_state != SSCRStateCancelled && _problemCode == SSCRErrorNone && !_discardEarly) {
        if (!_jobs.empty()) {
            Job job = _jobs.front();
            _jobs.pop_front();
            lock.unlock();
            EncodeFrame(job);
            lock.lock();
        } else if (_state == SSCRStateFinishing) {
            const bool complete = _inFlight == 0 || SSCRHostNow() > _stopHostNs + kFrameWaitNs;
            if (complete && (_encoderReady || _lastTimestampNs < 0)) break;
            _changed.wait_for(lock, std::chrono::milliseconds(10));
        } else {
            _changed.wait(lock);
        }
    }
    if (_discardEarly) {
        // This thread is started again for the software encoder and takes over the waiting jobs.
        _dropped += (int64_t)_early.size() + (_held ? 1 : 0);
        _lastTimestampNs = -1;
        lock.unlock();
        _early.clear();
        _held.Reset();
        CoUninitialize();
        return;
    }
    std::deque<Job> unused;
    unused.swap(_jobs);
    bool finish = _state == SSCRStateFinishing && _problemCode == SSCRErrorNone;
    if (finish && _lastTimestampNs < 0) {
        _problemCode = SSCRErrorNoFrames;
        _problem = "Recording stopped before the first frame was captured.";
        finish = false;
    }
    int64_t endNs = _endNs > _lastTimestampNs ? _endNs : _lastTimestampNs + kSecond / _config.frameRate;
    _endNs = endNs;
    _videoDone = true;
    lock.unlock();

    for (const Job &job : unused) EndFrame(job.buffer, true);
    if (finish) WriteHeldFrame(endNs);
    _held.Reset();
    _early.clear();
    CoUninitialize();
}

void SSCRRecorder::EncodeFrame(const Job &job) {
    Buffer &buffer = _buffers[job.buffer];
    int64_t last;
    {
        std::lock_guard<std::mutex> lock(_mutex);
        last = _lastTimestampNs;
    }
    // The video starts with its first picture, even if earlier ones were lost with an encoder that did
    // not open. Media Foundation counts in 100 ns.
    const int64_t timestampNs = last < 0 ? 0 : job.timestampNs;
    bool usable = timestampNs / 100 > last / 100 || last < 0;

    WaitForEncoder();
    SSCRCom<IMFSample> sample;
    SSCRCom<ID3D11RenderTargetView> targets[2];
    if (usable && _allocator) usable = NewHardwareSample(&sample, targets);
    if (usable && !_allocator) {
        targets[0] = _planes[0].target;
        targets[1] = _planes[1].target;
    }

    // Also when the frame is not used, because this makes the texture free again.
    HRESULT result = buffer.mutex->AcquireSync(1, kGpuWaitMs);
    if (result == S_OK) {
        if (usable) Convert(buffer.view.Get(), targets[0].Get(), targets[1].Get());
        result = buffer.mutex->ReleaseSync(0);
    }
    if (result != S_OK) usable = DeviceProblem(SSCRErrorEncodingFailed, "Waiting for a copied frame", result);
    if (usable && !_allocator) usable = ReadBack(&sample);
    EndFrame(job.buffer, !usable);
    if (!usable || !WriteHeldFrame(timestampNs)) return;
    _held = sample;
    _heldNs = timestampNs;
    std::lock_guard<std::mutex> lock(_mutex);
    _lastTimestampNs = timestampNs;
}

/// Frames wait in the Sink Writer, which would accept any number of them.
void SSCRRecorder::WaitForEncoder() {
    const int64_t start = SSCRHostNow();
    {
        std::lock_guard<std::mutex> lock(_mutex);
        if (!_encoderReady) return;
    }
    while (!Ended()) {
        MF_SINK_WRITER_STATISTICS statistics = {};
        statistics.cb = sizeof(statistics);
        if (FAILED(_writer->GetStatistics(_videoStream, &statistics))) return;
        uint64_t queued = statistics.qwNumSamplesReceived - std::min(statistics.qwNumSamplesEncoded, statistics.qwNumSamplesReceived);
        int64_t waited = SSCRHostNow() - start;
        if (queued < kQueuedFrames || (queued < kMaxQueuedFrames && waited > kQueueWaitNs)) return;
        if (waited > kStuckNs) {
            Problem(SSCRErrorEncodingFailed, "The video encoder stopped responding.");
            return;
        }
        Sleep(2);
    }
}

bool SSCRRecorder::NewHardwareSample(SSCRCom<IMFSample> *sample, SSCRCom<ID3D11RenderTargetView> targets[2]) {
    HRESULT result = _allocator->AllocateSample(sample->Put());
    for (int64_t start = SSCRHostNow(); result == MF_E_SAMPLEALLOCATOR_EMPTY && !Ended() && SSCRHostNow() < start + kStuckNs;) {
        Sleep(2);
        result = _allocator->AllocateSample(sample->Put());
    }
    SSCRCom<IMFMediaBuffer> media;
    SSCRCom<IMFDXGIBuffer> dxgi;
    SSCRCom<ID3D11Texture2D> texture;
    UINT slice = 0;
    if (SUCCEEDED(result)) result = (*sample)->GetBufferByIndex(0, media.Put());
    if (SUCCEEDED(result)) result = media->QueryInterface(__uuidof(IMFDXGIBuffer), dxgi.PutVoid());
    if (SUCCEEDED(result)) result = dxgi->GetResource(__uuidof(ID3D11Texture2D), texture.PutVoid());
    if (SUCCEEDED(result)) result = dxgi->GetSubresourceIndex(&slice);
    // The view's format selects the plane.
    const DXGI_FORMAT formats[] = {DXGI_FORMAT_R8_UNORM, DXGI_FORMAT_R8G8_UNORM};
    for (int i = 0; i < 2 && SUCCEEDED(result); i++) {
        D3D11_RENDER_TARGET_VIEW_DESC view = {};
        view.Format = formats[i];
        view.ViewDimension = D3D11_RTV_DIMENSION_TEXTURE2DARRAY;
        view.Texture2DArray.FirstArraySlice = slice;
        view.Texture2DArray.ArraySize = 1;
        result = _device->CreateRenderTargetView(texture.Get(), &view, targets[i].Put());
    }
    // Some encoders want to know how much of the buffer is filled.
    DWORD length = 0;
    if (SUCCEEDED(result) && SUCCEEDED(media->GetMaxLength(&length))) media->SetCurrentLength(length);
    return SUCCEEDED(result) || DeviceProblem(SSCRErrorEncodingFailed, "Creating a video frame", result);
}

void SSCRRecorder::Convert(ID3D11ShaderResourceView *source, ID3D11RenderTargetView *luma, ID3D11RenderTargetView *chroma) {
    ID3D11DeviceContext *c = _context.Get();
    c->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    c->VSSetShader(_vertexShader.Get(), nullptr, 0);
    c->PSSetShaderResources(0, 1, &source);
    ID3D11RenderTargetView *targets[] = {luma, chroma};
    ID3D11PixelShader *shaders[] = {_lumaShader.Get(), _chromaShader.Get()};
    for (int i = 0; i < 2; i++) {
        D3D11_VIEWPORT viewport = {0, 0, (float)(_config.width >> i), (float)(_config.height >> i), 0, 1};
        c->RSSetViewports(1, &viewport);
        c->OMSetRenderTargets(1, &targets[i], nullptr);
        c->PSSetShader(shaders[i], nullptr, 0);
        c->Draw(3, 0);
    }
    c->ClearState();
}

/// Copies the two planes into memory. This waits for the GPU, but only on this thread.
bool SSCRRecorder::ReadBack(SSCRCom<IMFSample> *sample) {
    const DWORD row = (DWORD)_config.width, rows = (DWORD)_config.height, size = row * rows * 3 / 2;
    SSCRCom<IMFMediaBuffer> buffer;
    BYTE *out = nullptr;
    HRESULT result = GetApi().createMemoryBuffer(size, buffer.Put());
    if (SUCCEEDED(result)) result = buffer->Lock(&out, nullptr, nullptr);
    if (SUCCEEDED(result)) {
        for (Plane &plane : _planes) _context->CopyResource(plane.staging.Get(), plane.texture.Get());
        for (int i = 0; i < 2 && SUCCEEDED(result); i++) {
            D3D11_MAPPED_SUBRESOURCE mapped;
            result = _context->Map(_planes[i].staging.Get(), 0, D3D11_MAP_READ, 0, &mapped);
            if (FAILED(result)) break;
            for (DWORD y = 0; y < rows >> i; y++, out += row)
                memcpy(out, (const BYTE *)mapped.pData + (size_t)y * mapped.RowPitch, row);
            _context->Unmap(_planes[i].staging.Get(), 0);
        }
        buffer->Unlock();
    }
    if (SUCCEEDED(result)) result = buffer->SetCurrentLength(size);
    if (SUCCEEDED(result)) result = GetApi().createSample(sample->Put());
    if (SUCCEEDED(result)) result = (*sample)->AddBuffer(buffer.Get());
    return SUCCEEDED(result) || DeviceProblem(SSCRErrorEncodingFailed, "Reading a video frame", result);
}

bool SSCRRecorder::WriteHeldFrame(int64_t endNs) {
    if (!_held) return true;
    HRESULT result = _held->SetSampleTime(_heldNs / 100);
    if (SUCCEEDED(result)) result = _held->SetSampleDuration(std::max<int64_t>(1, endNs / 100 - _heldNs / 100));
    SSCRCom<IMFSample> sample = _held;
    _held.Reset();
    if (FAILED(result)) return DeviceProblem(SSCRErrorEncodingFailed, "Encoding a video frame", result);
    {
        std::lock_guard<std::mutex> lock(_mutex);
        if (!_encoderReady) {
            if (_early.size() < kMaxEarlyFrames)
                _early.push_back(sample);
            else
                _dropped++;
            return true;
        }
    }
    if (!_early.empty()) SSCRLog(SSCRFormat("%d frames waited for the encoder", (int)_early.size()));
    for (; !_early.empty(); _early.pop_front())
        if (!WriteSample(_early.front().Get())) return false;
    return WriteSample(sample.Get());
}

bool SSCRRecorder::WriteSample(IMFSample *sample) {
    LONGLONG time = 0;
    sample->GetSampleTime(&time);
    HRESULT result = _writer->WriteSample(_videoStream, sample);
    if (FAILED(result)) return DeviceProblem(SSCRErrorEncodingFailed, "Encoding a video frame", result);
    std::lock_guard<std::mutex> lock(_mutex);
    if (++_written == 1) {
        _firstNs = time * 100;
        SSCRLog("first video frame written");
    } else if (_written == 2) {
        _secondNs = time * 100;
        SSCRLog(SSCRFormat("second video frame written, recorded at %.4f s", (double)_secondNs / 1e9));
    }
    return true;
}

// ---------------------------------------------------------------- Writer thread

void SSCRRecorder::RunWriter() {
    NameThread(L"SSCR Writer");
    CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    const Api &api = GetApi();
    bool started = false;
    if (!api.missing.empty()) {
        Problem(SSCRErrorEncoderSetupFailed,
                SSCRFormat("Windows' media features are missing (%s). On Windows N editions, install the Media Feature Pack.",
                       api.missing.c_str()));
    } else {
        HRESULT result = api.startup(MF_VERSION, MFSTARTUP_LITE);
        started = SUCCEEDED(result);
        if (!started) Problem(SSCRErrorEncoderSetupFailed, Failed("Starting Media Foundation", result));
    }

    std::thread video;
    if (started && OpenDevice() && OpenBuffers() && OpenConverter() && !Ended() && OpenEncoder(&video)) {
        // Opening it takes a moment, so the microphone joins a recording that already runs.
        if (_microphoneRing)
            _microphone = std::make_unique<SSCRMicrophone>(
                _microphoneRing, [this](SSCRErrorCode code, const std::string &problem) { Problem(code, problem); });
        WriteUntilDone();
    }
    _microphone.reset();
    if (video.joinable()) video.join();

    if (_writer && !Ended()) {
        SSCRLog("finishing the file");
        HRESULT result = _writer->Finalize();
        if (FAILED(result))
            DeviceProblem(SSCRErrorEncodingFailed, "Completing the file (the disk may be full)", result);
    }
    CloseSinkWriter();

    bool keep;
    {
        std::lock_guard<std::mutex> lock(_mutex);
        keep = _state != SSCRStateCancelled && _problemCode == SSCRErrorNone;
    }
    if (!keep && _createdFile) DeleteFileW(SSCRWide(_path).c_str());
    if (keep) CorrectFile();
    for (Buffer &buffer : _buffers) {
        buffer.mutex.Reset();
        buffer.view.Reset();
    }
    if (_context) _context->ClearState();
    if (started) api.shutdown();
    CoUninitialize();
    SSCRLog(keep ? "completed" : "not kept");
    std::lock_guard<std::mutex> lock(_mutex);
    if (_state == SSCRStateCancelled) return;
    _state = keep ? SSCRStateCompleted : SSCRStateFailed;
}

bool SSCRRecorder::OpenEncoder(std::thread *video) {
    struct Choice {
        SSCRCodec codec;
        bool hardware;
        const char *name;
    };
    const Choice choices[] = {
        {SSCRCodecHevc, true, "the HEVC encoder of the graphics card"},
        {SSCRCodecH264, true, "GPU frames"},
        {SSCRCodecH264, false, "the software encoder"},
    };
    std::string problem;
    for (const Choice &choice : choices) {
        if (choice.codec == SSCRCodecHevc && _config.videoCodec != SSCRCodecHevc) continue;
        if (choice.hardware && WantsSoftwareEncoder()) continue;
        {
            std::lock_guard<std::mutex> lock(_mutex);
            _codec = choice.codec;  // C# tells the developer when it is not the wanted one
        }
        problem = choice.hardware ? OpenHardwareFrames() : "";
        if (problem.empty()) {
            // Opening a hardware encoder takes long, so frames are accepted and converted meanwhile.
            if (choice.hardware) *video = std::thread([this] { RunVideo(); });
            problem = OpenSinkWriter(choice.hardware);
        }
        if (problem.empty()) {
            SSCRLog(std::string("recording with ") + choice.name);
            SetFlag(&_encoderReady, true);
            if (!video->joinable()) *video = std::thread([this] { RunVideo(); });
            return true;
        }

        SSCRLog(std::string(choice.name) + ": " + problem);
        if (video->joinable()) {
            SetFlag(&_discardEarly, true);
            video->join();
            SetFlag(&_discardEarly, false);
        }
        CloseSinkWriter();
        if (_createdFile) DeleteFileW(SSCRWide(_path).c_str());
        _createdFile = false;
        if (Ended()) return false;
    }
    return Problem(SSCRErrorEncoderSetupFailed, SSCRFormat("The encoder could not be opened. %s", problem.c_str()));
}

/// Our own device on the GPU that Unity uses.
bool SSCRRecorder::OpenDevice() {
    SSCRCom<IDXGIDevice> dxgi;
    SSCRCom<IDXGIAdapter> adapter;
    HRESULT result = _unityDevice->QueryInterface(__uuidof(IDXGIDevice), dxgi.PutVoid());
    if (SUCCEEDED(result)) result = dxgi->GetAdapter(adapter.Put());
    if (FAILED(result)) return Problem(SSCRErrorEncoderSetupFailed, Failed("Finding the graphics card", result));
    DXGI_ADAPTER_DESC description = {};
    adapter->GetDesc(&description);
    SSCRLog(SSCRFormat("graphics card %ls, vendor 0x%04x", description.Description, description.VendorId));

    const UINT flags[] = {D3D11_CREATE_DEVICE_BGRA_SUPPORT | D3D11_CREATE_DEVICE_VIDEO_SUPPORT, D3D11_CREATE_DEVICE_BGRA_SUPPORT};
    for (UINT flag : flags) {
        result = D3D11CreateDevice(adapter.Get(), D3D_DRIVER_TYPE_UNKNOWN, nullptr, flag, nullptr, 0, D3D11_SDK_VERSION,
                                   _device.Put(), nullptr, _context.Put());
        if (SUCCEEDED(result)) break;
    }
    // The encoder uses the device from its own threads.
    SSCRCom<ID3D10Multithread> threads;
    if (SUCCEEDED(result)) result = _device->QueryInterface(__uuidof(ID3D10Multithread), threads.PutVoid());
    if (FAILED(result)) return Problem(SSCRErrorEncoderSetupFailed, Failed("Creating a Direct3D 11 device", result));
    threads->SetMultithreadProtected(TRUE);
    return true;
}

bool SSCRRecorder::OpenBuffers() {
    SSCRCom<ID3D11Texture2D> source;
    D3D11_TEXTURE2D_DESC description = {};
    if (SUCCEEDED(_source->QueryInterface(__uuidof(ID3D11Texture2D), source.PutVoid()))) source->GetDesc(&description);
    const bool isBgra = description.Format == DXGI_FORMAT_B8G8R8A8_TYPELESS || description.Format == DXGI_FORMAT_B8G8R8A8_UNORM ||
                        description.Format == DXGI_FORMAT_B8G8R8A8_UNORM_SRGB;
    if (!isBgra || description.SampleDesc.Count != 1 || description.Width != (UINT)_config.width ||
        description.Height != (UINT)_config.height)
        return Problem(SSCRErrorUnsupportedTexture, SSCRFormat("Unexpected source texture: %ux%u, format %d, %u samples.",
                                                           description.Width, description.Height, (int)description.Format,
                                                           description.SampleDesc.Count));

    description = {};
    description.Width = (UINT)_config.width;
    description.Height = (UINT)_config.height;
    description.MipLevels = description.ArraySize = description.SampleDesc.Count = 1;
    description.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
    description.BindFlags = D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_RENDER_TARGET;
    description.MiscFlags = D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX;
    for (Buffer &buffer : _buffers) {
        SSCRCom<ID3D11Texture2D> texture;
        SSCRCom<IDXGIResource> resource;
        HANDLE handle = nullptr;
        HRESULT result = _device->CreateTexture2D(&description, nullptr, texture.Put());
        if (SUCCEEDED(result)) result = _device->CreateShaderResourceView(texture.Get(), nullptr, buffer.view.Put());
        if (SUCCEEDED(result)) result = texture->QueryInterface(__uuidof(IDXGIKeyedMutex), buffer.mutex.PutVoid());
        if (SUCCEEDED(result)) result = texture->QueryInterface(__uuidof(IDXGIResource), resource.PutVoid());
        if (SUCCEEDED(result)) result = resource->GetSharedHandle(&handle);
        // Creating resources is allowed on any thread; only the context belongs to the render thread.
        if (SUCCEEDED(result)) result = _unityDevice->OpenSharedResource(handle, __uuidof(ID3D11Texture2D), buffer.unityTexture.PutVoid());
        if (SUCCEEDED(result)) result = buffer.unityTexture->QueryInterface(__uuidof(IDXGIKeyedMutex), buffer.unityMutex.PutVoid());
        if (FAILED(result)) return DeviceProblem(SSCRErrorEncoderSetupFailed, "Sharing textures with Unity", result);
    }
    return true;
}

bool SSCRRecorder::OpenConverter() {
    HRESULT result = S_OK;
    auto compile = [&result](const char *entry, const char *target, SSCRCom<ID3DBlob> *code) {
        SSCRCom<ID3DBlob> errors;
        if (SUCCEEDED(result))
            result = GetApi().compile(kShaders, strlen(kShaders), "SSCR", nullptr, nullptr, entry, target,
                                      D3DCOMPILE_OPTIMIZATION_LEVEL3, 0, code->Put(), errors.Put());
        if (errors) SSCRLog(std::string("shader: ") + (const char *)errors->GetBufferPointer());
    };
    SSCRCom<ID3DBlob> vertex, luma, chroma;
    compile("VertexMain", "vs_4_0", &vertex);
    compile("LumaMain", "ps_4_0", &luma);
    compile("ChromaMain", "ps_4_0", &chroma);
    if (SUCCEEDED(result)) result = _device->CreateVertexShader(vertex->GetBufferPointer(), vertex->GetBufferSize(), nullptr, _vertexShader.Put());
    if (SUCCEEDED(result)) result = _device->CreatePixelShader(luma->GetBufferPointer(), luma->GetBufferSize(), nullptr, _lumaShader.Put());
    if (SUCCEEDED(result)) result = _device->CreatePixelShader(chroma->GetBufferPointer(), chroma->GetBufferSize(), nullptr, _chromaShader.Put());
    return SUCCEEDED(result) || DeviceProblem(SSCRErrorEncoderSetupFailed, "Building the color conversion", result);
}

/// Prepares NV12 textures that a hardware encoder can read.
std::string SSCRRecorder::OpenHardwareFrames() {
    const Api &api = GetApi();
    UINT token = 0;
    HRESULT result = api.createDeviceManager(&token, _deviceManager.Put());
    if (SUCCEEDED(result)) result = _deviceManager->ResetDevice(_device.Get(), token);
    if (FAILED(result)) return Failed("Sharing the graphics device with the encoder", result);

    SSCRCom<IMFMediaType> type;
    SSCRCom<IMFAttributes> usage;
    result = api.createMediaType(type.Put());
    if (SUCCEEDED(result)) result = DescribeInput(type.Get(), _config);
    if (SUCCEEDED(result)) result = api.createAllocator(__uuidof(IMFVideoSampleAllocatorEx), _allocator.PutVoid());
    if (SUCCEEDED(result)) result = _allocator->SetDirectXManager(_deviceManager.Get());
    if (SUCCEEDED(result)) result = api.createAttributes(usage.Put(), 2);
    if (SUCCEEDED(result)) result = usage->SetUINT32(MF_SA_D3D11_BINDFLAGS, D3D11_BIND_RENDER_TARGET);
    if (SUCCEEDED(result)) result = usage->SetUINT32(MF_SA_D3D11_USAGE, D3D11_USAGE_DEFAULT);
    if (SUCCEEDED(result)) result = _allocator->InitializeSampleAllocatorEx(4, (DWORD)kMaxQueuedFrames + 8, usage.Get(), type.Get());
    if (FAILED(result)) return Failed("Creating NV12 textures", result);

    // Finds out now whether this GPU can draw into them. A problem here only selects the other encoder.
    SSCRCom<IMFSample> sample;
    SSCRCom<IMFMediaBuffer> media;
    SSCRCom<IMFDXGIBuffer> dxgi;
    SSCRCom<ID3D11Texture2D> texture;
    SSCRCom<ID3D11RenderTargetView> view;
    result = _allocator->AllocateSample(sample.Put());
    if (SUCCEEDED(result)) result = sample->GetBufferByIndex(0, media.Put());
    if (SUCCEEDED(result)) result = media->QueryInterface(__uuidof(IMFDXGIBuffer), dxgi.PutVoid());
    if (SUCCEEDED(result)) result = dxgi->GetResource(__uuidof(ID3D11Texture2D), texture.PutVoid());
    D3D11_RENDER_TARGET_VIEW_DESC description = {};
    description.Format = DXGI_FORMAT_R8G8_UNORM;
    description.ViewDimension = D3D11_RTV_DIMENSION_TEXTURE2DARRAY;
    description.Texture2DArray.ArraySize = 1;
    if (SUCCEEDED(result)) result = _device->CreateRenderTargetView(texture.Get(), &description, view.Put());
    return FAILED(result) ? Failed("Drawing into NV12 textures", result) : "";
}

std::string SSCRRecorder::OpenSinkWriter(bool hardware) {
    const Api &api = GetApi();
    // Refuses a file that exists, also when it was created after C# looked.
    HRESULT result = api.createFile(MF_ACCESSMODE_READWRITE, MF_OPENMODE_FAIL_IF_EXIST, MF_FILEFLAGS_NONE, SSCRWide(_path).c_str(), _file.Put());
    if (FAILED(result)) return Failed("Creating the file", result);
    _createdFile = true;

    SSCRCom<IMFAttributes> attributes;
    result = api.createAttributes(attributes.Put(), 4);
    if (SUCCEEDED(result)) result = attributes->SetGUID(MF_TRANSCODE_CONTAINERTYPE, MFTranscodeContainerType_MPEG4);
    // WaitForEncoder limits the queue instead. The built-in limit could make sound and video wait for each other.
    if (SUCCEEDED(result)) result = attributes->SetUINT32(MF_SINK_WRITER_DISABLE_THROTTLING, TRUE);
    if (SUCCEEDED(result)) result = attributes->SetUINT32(MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, hardware);
    if (SUCCEEDED(result) && hardware) result = attributes->SetUnknown(MF_SINK_WRITER_D3D_MANAGER, _deviceManager.Get());
    if (SUCCEEDED(result)) result = api.createSinkWriter(nullptr, _file.Get(), attributes.Get(), _writer.Put());
    if (FAILED(result)) return Failed("Creating the MP4 writer", result);

    std::string problem = OpenVideoStream(hardware);
    if (problem.empty() && (_gameRing || _microphoneRing)) problem = OpenAudioStream();
    if (!problem.empty()) return problem;
    result = _writer->BeginWriting();
    return FAILED(result) ? Failed("Starting the encoders", result) : "";
}

std::string SSCRRecorder::OpenVideoStream(bool hardware) {
    const Api &api = GetApi();
    const bool hevc = _codec == SSCRCodecHevc;  // only this thread changes it
    const char *name = hevc ? "HEVC" : "H.264";
    const int32_t bitrate = hevc ? SSCRHevcBitrate(_config.videoBitrate) : _config.videoBitrate;
    const UINT32 keyFrames = (UINT32)_config.frameRate * 2;
    SSCRCom<IMFMediaType> output, input;
    HRESULT result = api.createMediaType(output.Put());
    if (SUCCEEDED(result)) result = DescribeVideo(output.Get(), hevc ? MFVideoFormat_HEVC : MFVideoFormat_H264, _config);
    if (SUCCEEDED(result)) result = output->SetUINT32(MF_MT_AVG_BITRATE, (UINT32)bitrate);
    if (SUCCEEDED(result)) result = output->SetUINT32(MF_MT_MPEG2_PROFILE, hevc ? (UINT32)eAVEncH265VProfile_Main_420_8 : (UINT32)eAVEncH264VProfile_High);
    if (SUCCEEDED(result)) result = output->SetUINT32(MF_MT_MAX_KEYFRAME_SPACING, keyFrames);
    if (SUCCEEDED(result)) result = _writer->AddStream(output.Get(), &_videoStream);
    if (FAILED(result)) return Failed(hevc ? "Adding the HEVC track" : "Adding the H.264 track", result);

    result = api.createMediaType(input.Put());
    if (SUCCEEDED(result)) result = DescribeInput(input.Get(), _config);
    SSCRCom<IMFAttributes> encoder;
    if (SUCCEEDED(result)) result = api.createAttributes(encoder.Put(), 2);
    if (SUCCEEDED(result)) result = encoder->SetUINT32(CODECAPI_AVEncMPVGOPSize, keyFrames);
    // Because of B-frames, the MP4 writer would show every picture one frame late.
    if (SUCCEEDED(result) && !WantsBFrames()) result = encoder->SetUINT32(CODECAPI_AVEncMPVDefaultBPictureCount, 0);
    if (FAILED(result)) return Failed("Describing the video", result);
    result = _writer->SetInputMediaType(_videoStream, input.Get(), encoder.Get());
    if (FAILED(result)) {
        // Some encoders reject these options. CorrectFile handles B-frames then.
        SSCRLog(Failed("Opening the encoder with options", result));
        result = _writer->SetInputMediaType(_videoStream, input.Get(), nullptr);
    }
    if (FAILED(result))
        return SSCRFormat("The %s encoder does not accept %dx%d at %d fps and %d bit/s (0x%08lx).", name, _config.width, _config.height,
                      _config.frameRate, bitrate, (unsigned long)result);

    if (hevc && !WantsAnyHevcEncoder() && !UsesHardware()) return "Windows chose a software encoder for HEVC, which is too slow.";
    if (hardware) return "";
    const DXGI_FORMAT formats[] = {DXGI_FORMAT_R8_UNORM, DXGI_FORMAT_R8G8_UNORM};
    for (int i = 0; i < 2 && SUCCEEDED(result); i++) {
        D3D11_TEXTURE2D_DESC description = {};
        description.Width = (UINT)_config.width >> i;
        description.Height = (UINT)_config.height >> i;
        description.MipLevels = description.ArraySize = description.SampleDesc.Count = 1;
        description.Format = formats[i];
        description.BindFlags = D3D11_BIND_RENDER_TARGET;
        result = _device->CreateTexture2D(&description, nullptr, _planes[i].texture.Put());
        if (SUCCEEDED(result)) result = _device->CreateRenderTargetView(_planes[i].texture.Get(), nullptr, _planes[i].target.Put());
        description.BindFlags = 0;
        description.Usage = D3D11_USAGE_STAGING;
        description.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        if (SUCCEEDED(result)) result = _device->CreateTexture2D(&description, nullptr, _planes[i].staging.Put());
    }
    return FAILED(result) ? Failed("Creating textures for the software encoder", result) : "";
}

bool SSCRRecorder::UsesHardware() {
    SSCRCom<IMFSinkWriterEx> writer;
    if (FAILED(_writer->QueryInterface(__uuidof(IMFSinkWriterEx), writer.PutVoid()))) return true;  // cannot be told
    for (DWORD i = 0;; i++) {
        GUID category = {};
        SSCRCom<IMFTransform> transform;
        SSCRCom<IMFAttributes> attributes;
        if (FAILED(writer->GetTransformForStream(_videoStream, i, &category, transform.Put()))) return false;
        if (category != MFT_CATEGORY_VIDEO_ENCODER) continue;
        // Every hardware encoder works asynchronously, and Microsoft's own do not.
        UINT32 async = 0;
        return SUCCEEDED(transform->GetAttributes(attributes.Put())) && attributes &&
               SUCCEEDED(attributes->GetUINT32(MF_TRANSFORM_ASYNC, &async)) && async;
    }
}

std::string SSCRRecorder::OpenAudioStream() {
    const Api &api = GetApi();
    // Same rates as on the other platforms. The mixer converts other rates.
    _audioRate = _config.audioSampleRate == 44100 ? 44100 : 48000;
    _mixer = std::make_unique<SSCRAudioMixer>(_audioRate);
    if (_gameRing) _mixer->AddSource(_gameRing, _config.gameVolume);
    if (_microphoneRing) _mixer->AddSource(_microphoneRing, _config.microphoneVolume);

    SSCRCom<IMFMediaType> types[2];
    HRESULT result = S_OK;
    for (int i = 0; i < 2 && SUCCEEDED(result); i++) {
        result = api.createMediaType(types[i].Put());
        if (SUCCEEDED(result)) result = types[i]->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Audio);
        if (SUCCEEDED(result)) result = types[i]->SetGUID(MF_MT_SUBTYPE, i ? MFAudioFormat_PCM : MFAudioFormat_AAC);
        if (SUCCEEDED(result)) result = types[i]->SetUINT32(MF_MT_AUDIO_SAMPLES_PER_SECOND, (UINT32)_audioRate);
        if (SUCCEEDED(result)) result = types[i]->SetUINT32(MF_MT_AUDIO_NUM_CHANNELS, 2);
        if (SUCCEEDED(result)) result = types[i]->SetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE, 16);
        // C# has already chosen one of the bitrates that Windows supports.
        if (SUCCEEDED(result))
            result = types[i]->SetUINT32(MF_MT_AUDIO_AVG_BYTES_PER_SECOND, (UINT32)(i ? _audioRate * 4 : _config.audioBitrate / 8));
    }
    if (SUCCEEDED(result)) result = types[1]->SetUINT32(MF_MT_AUDIO_BLOCK_ALIGNMENT, 4);
    if (SUCCEEDED(result)) result = _writer->AddStream(types[0].Get(), &_audioStream);
    if (SUCCEEDED(result)) result = _writer->SetInputMediaType(_audioStream, types[1].Get(), nullptr);
    return FAILED(result) ? SSCRFormat("The AAC encoder does not accept %d Hz and %d bit/s (0x%08lx).", _audioRate,
                                   _config.audioBitrate, (unsigned long)result)
                          : "";
}

void SSCRRecorder::CloseSinkWriter() {
    _writer.Reset();
    if (_file) _file->Close();
    _file.Reset();
    if (_allocator) _allocator->UninitializeSampleAllocator();
    _allocator.Reset();
    _deviceManager.Reset();
    for (Plane &plane : _planes) plane = Plane();
    _mixer.reset();
}

/// Adds the color label and removes a delay of the pictures, see SSCRMp4Fix. A file that cannot be
/// corrected still plays, so problems are only logged.
void SSCRRecorder::CorrectFile() {
    HANDLE file = INVALID_HANDLE_VALUE;
    // A virus scanner may hold a new file for a moment.
    for (int i = 0; i < 20 && file == INVALID_HANDLE_VALUE; i++) {
        if (i > 0) Sleep(25);
        file = CreateFileW(SSCRWide(_path).c_str(), GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ, nullptr, OPEN_EXISTING, 0, nullptr);
    }
    if (file == INVALID_HANDLE_VALUE) return SSCRLog(SSCRFormat("correcting the file: cannot open it (%lu)", GetLastError()));

    auto seek = [file](int64_t at) {
        LARGE_INTEGER position;
        position.QuadPart = at;
        return SetFilePointerEx(file, position, nullptr, FILE_BEGIN) != 0;
    };
    auto read = [&](int64_t at, uint8_t *data, DWORD size) {
        DWORD done = 0;
        return seek(at) && ReadFile(file, data, size, &done, nullptr) && done == size;
    };
    auto write = [&](int64_t at, const uint8_t *data, size_t size) {
        DWORD done = 0;
        return seek(at) && WriteFile(file, data, (DWORD)size, &done, nullptr) && done == size;
    };

    LARGE_INTEGER end = {};
    GetFileSizeEx(file, &end);
    int64_t at = 0, size = 0;
    bool found = false;
    uint8_t head[16];
    while (!found && at + 16 <= end.QuadPart && read(at, head, 16)) {
        auto number = [&head](int from, int count) {
            uint64_t value = 0;
            for (int i = 0; i < count; i++) value = value << 8 | head[from + i];
            return (int64_t)value;
        };
        size = number(0, 4);
        if (size == 1) size = number(8, 8);
        if (size < 8 || size > end.QuadPart - at) break;
        found = memcmp(head + 4, "moov", 4) == 0;
        if (!found) at += size;
    }

    const char *outcome = "no index found";
    std::vector<uint8_t> moov(found && size < (1 << 28) ? (size_t)size : 0);
    if (!moov.empty() && read(at, moov.data(), (DWORD)size)) {
        SSCRMp4Fix fix(std::move(moov));
        // Only the last box can grow.
        if (!fix.Apply(_firstNs, _secondNs, at + size == end.QuadPart)) {
            outcome = "nothing to do";
        } else {
            // The new end is written first. If the disk is full, the file stays as it was.
            const std::vector<uint8_t> &data = fix.Data();
            const size_t old = (size_t)size;
            if (!write(end.QuadPart, data.data() + old, data.size() - old)) {
                if (seek(end.QuadPart)) SetEndOfFile(file);
                outcome = "cannot extend it";
            } else {
                outcome = write(at, data.data(), old) ? "done" : "cannot write";
            }
            SSCRLog(SSCRFormat("pictures moved by %.1f ms, color label %s", (double)-fix.ShiftNs() / 1e6, fix.Labelled() ? "added" : "not added"));
        }
    }
    CloseHandle(file);
    SSCRLog(std::string("correcting the file: ") + outcome);
}

/// The sound is written here. The video thread writes the pictures.
void SSCRRecorder::WriteUntilDone() {
    while (true) {
        int64_t stopHostNs, endNs;
        {
            std::unique_lock<std::mutex> lock(_mutex);
            _changed.wait_for(lock, std::chrono::milliseconds(_mixer && !_videoDone ? 10 : 20));
            if (_state == SSCRStateCancelled || _problemCode != SSCRErrorNone) return;
            stopHostNs = _stopHostNs;
            endNs = _videoDone ? _endNs : -1;
        }
        if (!_mixer) {
            if (endNs >= 0) return;
            continue;
        }
        WriteAudio();
        if (endNs >= 0 && FinishAudio(stopHostNs, endNs)) return;
    }
}

void SSCRRecorder::CollectAudio(int64_t untilNs) {
    std::vector<ClockMark> marks;
    {
        std::lock_guard<std::mutex> lock(_mutex);
        marks.swap(_clockMarks);
    }
    for (const ClockMark &mark : marks) _mixer->SetClock(mark.hostNs, mark.elapsedNs, mark.running);
    _mixer->Collect(untilNs);
}

void SSCRRecorder::WriteAudio() {
    int64_t now = SSCRHostNow();
    if (_audioFinished || now < _nextAudioNs) return;
    _nextAudioNs = now + kAudioIntervalNs;
    CollectAudio(now - kAudioDelayNs);
    _mixer->FillStalls(now, kAudioStallNs);
    FeedAudio(kMinAudioChunk);
}

bool SSCRRecorder::FeedAudio(int64_t minimum) {
    const Api &api = GetApi();
    while (_mixer->ReadyFrames() >= minimum && _mixer->ReadyFrames() > 0) {
        int64_t frames = std::min<int64_t>(_mixer->ReadyFrames(), _audioRate / 10);
        const DWORD size = (DWORD)(frames * 2 * (int64_t)sizeof(int16_t));
        SSCRCom<IMFMediaBuffer> buffer;
        SSCRCom<IMFSample> sample;
        BYTE *bytes = nullptr;
        HRESULT result = api.createMemoryBuffer(size, buffer.Put());
        if (SUCCEEDED(result)) result = buffer->Lock(&bytes, nullptr, nullptr);
        if (SUCCEEDED(result)) {
            auto *out = reinterpret_cast<int16_t *>(bytes);
            const float *in = _mixer->Take(frames);
            for (int64_t i = 0; i < frames * 2; i++)
                out[i] = (int16_t)lrintf(std::max(-1.0f, std::min(1.0f, in[i])) * 32767.0f);
            buffer->Unlock();
            result = buffer->SetCurrentLength(size);
        }
        const int64_t start = _audioPosition * 10000000 / _audioRate, end = (_audioPosition + frames) * 10000000 / _audioRate;
        if (SUCCEEDED(result)) result = api.createSample(sample.Put());
        if (SUCCEEDED(result)) result = sample->AddBuffer(buffer.Get());
        if (SUCCEEDED(result)) result = sample->SetSampleTime(start);
        if (SUCCEEDED(result)) result = sample->SetSampleDuration(end - start);
        if (SUCCEEDED(result)) result = _writer->WriteSample(_audioStream, sample.Get());
        if (FAILED(result)) return Problem(SSCRErrorEncodingFailed, Failed("Encoding sound", result));
        _audioPosition += frames;
    }
    std::lock_guard<std::mutex> lock(_mutex);
    _audioWritten = _audioPosition;
    _audioLost = _mixer->LostFrames();
    _audioSilent = _mixer->SilentFrames();
    return true;
}

/// Called repeatedly after the last video frame. Waits for the last sound and pads it to the end of
/// the video. True when there is nothing left to do.
bool SSCRRecorder::FinishAudio(int64_t stopHostNs, int64_t endNs) {
    if (!_audioFinished) {
        CollectAudio(stopHostNs);
        if (_mixer->Position() < stopHostNs && SSCRHostNow() < stopHostNs + kAudioStopWaitNs) return false;
        _mixer->Finish(endNs);
        _audioFinished = true;
    }
    FeedAudio(1);
    return true;
}

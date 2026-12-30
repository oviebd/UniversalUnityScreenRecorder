#include "SSCRRecorder.h"

#include "SSCRAudioMixer.h"
#include "SSCRJava.h"
#include "SSCRMicrophone.h"
#include "SSCRVulkan.h"

#include <GLES2/gl2ext.h>
#include <android/log.h>
#include <errno.h>
#include <fcntl.h>
#include <math.h>
#include <pthread.h>
#include <stdarg.h>
#include <stdio.h>
#include <string.h>
#include <time.h>
#include <unistd.h>

#include <algorithm>
#include <chrono>
#include <thread>

namespace {

const int64_t kMs = 1000000;
const int64_t kSecond = 1000 * kMs;

// How long a stop waits for frames that never reach the render thread, for example because the
// app went to the background.
const int64_t kFrameWaitNs = 500 * kMs;
// How long finishing may take in total before it is reported as an error.
const int64_t kFinishLimitNs = 10 * kSecond;
const int64_t kGpuWaitNs = 1 * kSecond;
const int64_t kDrainWaitUs = 5000;
// Encoded data held while a track format is still unknown.
const size_t kMaxWaitingBytes = 32 << 20;

// Same values as in Native/Apple/SSCRRecorder.mm, where they are explained.
const int kRingSeconds = 3;
const int64_t kAudioIntervalNs = 50 * kMs;
const int64_t kAudioDelayNs = 50 * kMs;
const int64_t kAudioStallNs = 250 * kMs;
const int64_t kAudioStopWaitNs = 100 * kMs;
const int64_t kMinAudioChunk = 1024;
// Android's AAC encoder starts with this many filler samples and does not say so in the file.
// Measured with a click: exactly 2048 at 44.1 and 48 kHz.
const int kAacDelaySamples = 2048;

// Values of android.media.MediaFormat and MediaCodecInfo. The NDK names need API 28.
const int kBitrateModeConstant = 2;
const int kColorFormatSurface = 0x7F000789;
// Hardware encoders may turn RGB into BT.601 video whatever standard is asked for (a Galaxy S21
// does), so BT.601 is the only label that fits everywhere. The PAL variant has nearly the same
// primaries as sRGB; the NTSC one would shift colors in color-managed players.
const int kColorStandardBt601Pal = 2;
const int kColorRangeLimited = 2;
const int kColorTransferSdrVideo = 3;
const int kAvcProfileHigh = 8;
const int kAacProfileLc = 2;
const uint32_t kFlagCodecConfig = 2;
const uint32_t kFlagEndOfStream = 4;

struct Egl {
    PFNEGLGETNATIVECLIENTBUFFERANDROIDPROC getNativeClientBuffer;
    PFNEGLCREATEIMAGEKHRPROC createImage;
    PFNEGLDESTROYIMAGEKHRPROC destroyImage;
    PFNEGLCREATESYNCKHRPROC createSync;
    PFNEGLDESTROYSYNCKHRPROC destroySync;
    PFNEGLCLIENTWAITSYNCKHRPROC clientWaitSync;
    PFNEGLPRESENTATIONTIMEANDROIDPROC presentationTime;
    PFNGLEGLIMAGETARGETTEXTURE2DOESPROC imageTargetTexture;

    bool Complete() const {
        return getNativeClientBuffer && createImage && destroyImage && createSync && destroySync &&
               clientWaitSync && presentationTime && imageTargetTexture;
    }
};

const Egl &GetEgl() {
    static const Egl egl = [] {
        Egl e;
#define SSCR_LOAD(field, name) e.field = reinterpret_cast<decltype(e.field)>(eglGetProcAddress(name))
        SSCR_LOAD(getNativeClientBuffer, "eglGetNativeClientBufferANDROID");
        SSCR_LOAD(createImage, "eglCreateImageKHR");
        SSCR_LOAD(destroyImage, "eglDestroyImageKHR");
        SSCR_LOAD(createSync, "eglCreateSyncKHR");
        SSCR_LOAD(destroySync, "eglDestroySyncKHR");
        SSCR_LOAD(clientWaitSync, "eglClientWaitSyncKHR");
        SSCR_LOAD(presentationTime, "eglPresentationTimeANDROID");
        SSCR_LOAD(imageTargetTexture, "glEGLImageTargetTexture2DOES");
#undef SSCR_LOAD
        return e;
    }();
    return egl;
}

std::string Format(const char *format, ...) __attribute__((format(printf, 1, 2)));
std::string Format(const char *format, ...) {
    char text[512];
    va_list arguments;
    va_start(arguments, format);
    vsnprintf(text, sizeof(text), format, arguments);
    va_end(arguments);
    return text;
}

// One triangle that covers the whole target.
const char *const kVertexShader = R"(#version 300 es
void main() {
    vec2 p = vec2(float((gl_VertexID << 1) & 2), float(gl_VertexID & 2));
    gl_Position = vec4(p * 2.0 - 1.0, 0.0, 1.0);
})";

// Copies the bytes. Sampling an sRGB texture decodes it, so that is undone here.
const char *const kCopyShader = R"(#version 300 es
precision highp float;
uniform highp sampler2D source;
uniform bool encode;
out vec4 color;
void main() {
    color = texelFetch(source, ivec2(gl_FragCoord.xy), 0);
    if (encode) {
        vec3 curve = 1.055 * pow(max(color.rgb, vec3(0.0031308)), vec3(1.0 / 2.4)) - 0.055;
        color.rgb = mix(color.rgb * 12.92, curve, step(vec3(0.0031308), color.rgb));
    }
})";

// The buffer has the top row first, but GL windows start at the bottom.
const char *const kDrawShader = R"(#version 300 es
precision highp float;
uniform highp sampler2D source;
out vec4 color;
void main() {
    ivec2 p = ivec2(gl_FragCoord.xy);
    p.y = textureSize(source, 0).y - 1 - p.y;
    color = vec4(texelFetch(source, p, 0).rgb, 1.0);
})";

/// Returns 0 and fills `problem` on failure.
GLuint BuildProgram(const char *fragment, std::string *problem) {
    GLuint program = glCreateProgram();
    const char *sources[] = {kVertexShader, fragment};
    const GLenum types[] = {GL_VERTEX_SHADER, GL_FRAGMENT_SHADER};
    char log[256] = "";
    for (int i = 0; i < 2; i++) {
        GLuint shader = glCreateShader(types[i]);
        glShaderSource(shader, 1, &sources[i], nullptr);
        glCompileShader(shader);
        GLint ok = 0;
        glGetShaderiv(shader, GL_COMPILE_STATUS, &ok);
        if (!ok) glGetShaderInfoLog(shader, sizeof(log), nullptr, log);
        glAttachShader(program, shader);
        glDeleteShader(shader);
    }
    glLinkProgram(program);
    GLint ok = 0;
    glGetProgramiv(program, GL_LINK_STATUS, &ok);
    if (ok) return program;
    if (!log[0]) glGetProgramInfoLog(program, sizeof(log), nullptr, log);
    glDeleteProgram(program);
    *problem = Format("Could not build a shader: %s", log);
    return 0;
}

/// The copy program in Unity's context. Render thread only. Kept for the next recording.
struct Copier {
    EGLContext context = EGL_NO_CONTEXT;
    GLuint program = 0;
    GLuint vertexArray = 0;
    GLint encode = -1;

    bool Prepare(std::string *problem) {
        EGLContext current = eglGetCurrentContext();
        if (context == current && program && glIsProgram(program)) return true;
        program = BuildProgram(kCopyShader, problem);
        if (!program) return false;
        context = current;
        encode = glGetUniformLocation(program, "encode");
        glGenVertexArrays(1, &vertexArray);
        return true;
    }
};
Copier g_copier;

/// Puts back everything that CopyFrame changes in Unity's context.
class SavedState {
public:
    SavedState() {
        glGetIntegerv(GL_DRAW_FRAMEBUFFER_BINDING, &_framebuffer);
        glGetIntegerv(GL_CURRENT_PROGRAM, &_program);
        glGetIntegerv(GL_VERTEX_ARRAY_BINDING, &_vertexArray);
        glGetIntegerv(GL_VIEWPORT, _viewport);
        glGetIntegerv(GL_ACTIVE_TEXTURE, &_unit);
        glActiveTexture(GL_TEXTURE0);
        glGetIntegerv(GL_TEXTURE_BINDING_2D, &_texture);
        glGetIntegerv(GL_SAMPLER_BINDING, &_sampler);
        glGetBooleanv(GL_COLOR_WRITEMASK, _mask);
        for (int i = 0; i < kSwitches; i++) {
            _enabled[i] = glIsEnabled(kSwitch[i]);
            if (_enabled[i]) glDisable(kSwitch[i]);
        }
    }
    ~SavedState() {
        for (int i = 0; i < kSwitches; i++)
            if (_enabled[i]) glEnable(kSwitch[i]);
        glColorMask(_mask[0], _mask[1], _mask[2], _mask[3]);
        glBindSampler(0, (GLuint)_sampler);
        glBindTexture(GL_TEXTURE_2D, (GLuint)_texture);
        glActiveTexture((GLenum)_unit);
        glViewport(_viewport[0], _viewport[1], _viewport[2], _viewport[3]);
        glBindVertexArray((GLuint)_vertexArray);
        glUseProgram((GLuint)_program);
        glBindFramebuffer(GL_DRAW_FRAMEBUFFER, (GLuint)_framebuffer);
    }
    SavedState(const SavedState &) = delete;
    SavedState &operator=(const SavedState &) = delete;

private:
    static const int kSwitches = 8;
    static constexpr GLenum kSwitch[kSwitches] = {
        GL_BLEND, GL_CULL_FACE, GL_DEPTH_TEST, GL_STENCIL_TEST, GL_SCISSOR_TEST,
        GL_SAMPLE_ALPHA_TO_COVERAGE, GL_SAMPLE_COVERAGE, GL_RASTERIZER_DISCARD};
    GLint _framebuffer, _program, _vertexArray, _viewport[4], _unit, _texture, _sampler;
    GLboolean _mask[4];
    GLboolean _enabled[kSwitches];
};
constexpr GLenum SavedState::kSwitch[];

/// The lowest H.264 level that allows this size, rate and bitrate, as in MediaCodecInfo.
int AvcLevel(const SSCRConfig &c) {
    struct Level { int value; int64_t blocksPerSecond; int blocks; int64_t highBitrate; };
    static const Level levels[] = {
        {0x100, 40500, 1620, 12500000},    // 3
        {0x200, 108000, 3600, 17500000},   // 3.1
        {0x400, 216000, 5120, 25000000},   // 3.2
        {0x800, 245760, 8192, 25000000},   // 4
        {0x1000, 245760, 8192, 62500000},  // 4.1
        {0x2000, 522240, 8704, 62500000},  // 4.2
        {0x4000, 589824, 22080, 168750000},   // 5
        {0x8000, 983040, 36864, 300000000},   // 5.1
        {0x10000, 2073600, 36864, 300000000}, // 5.2
    };
    int blocks = ((c.width + 15) / 16) * ((c.height + 15) / 16);
    for (const Level &level : levels)
        if (blocks <= level.blocks && (int64_t)blocks * c.frameRate <= level.blocksPerSecond &&
            c.videoBitrate <= level.highBitrate)
            return level.value;
    return 0;
}

}  // namespace

int64_t SSCRHostNow() {
    timespec now;
    clock_gettime(CLOCK_MONOTONIC, &now);
    return now.tv_sec * kSecond + now.tv_nsec;
}

SSCRRecorder::SSCRRecorder(const SSCRConfig &config, std::string path, void *texture, bool vulkan)
    : _config(config), _path(std::move(path)), _source(vulkan ? 0 : (GLuint)reinterpret_cast<uintptr_t>(texture)),
      _vulkan(vulkan ? new SSCRVulkanFrames(texture, config.width, config.height, kBufferCount) : nullptr), _display(eglGetDisplay(EGL_DEFAULT_DISPLAY)),
      _codec((SSCRCodec)config.videoCodec) {
    const int64_t capacity = (int64_t)std::max(config.audioSampleRate, 48000) * kRingSeconds;
    if (config.recordAudio) _gameRing = std::make_shared<SSCRAudioRing>(capacity);
    if (config.recordMicrophone) _microphoneRing = std::make_shared<SSCRAudioRing>(capacity);
}

SSCRRecorder::~SSCRRecorder() {
    // Textures made from an image keep its memory alive on their own.
    auto release = [this](Buffer &buffer) {
        if (buffer.image != EGL_NO_IMAGE_KHR) GetEgl().destroyImage(_display, buffer.image);
        if (buffer.memory) AHardwareBuffer_release(buffer.memory);
    };
    for (Buffer &buffer : _buffers) release(buffer);
    release(_upload);
}

void SSCRRecorder::Start() {
    std::thread([self = shared_from_this()] { self->RunWriter(); }).detach();
}

bool SSCRRecorder::Problem(SSCRErrorCode code, const std::string &message) {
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

/// True when the file will not be kept.
bool SSCRRecorder::Ended() {
    std::lock_guard<std::mutex> lock(_mutex);
    return _state == SSCRStateCancelled || _problemCode != SSCRErrorNone;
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

bool SSCRRecorder::EnsureCopyTarget(Buffer &buffer) {
    if (buffer.copyFramebuffer) return true;
    glGenTextures(1, &buffer.copyTexture);
    glBindTexture(GL_TEXTURE_2D, buffer.copyTexture);
    GetEgl().imageTargetTexture(GL_TEXTURE_2D, buffer.image);
    glGenFramebuffers(1, &buffer.copyFramebuffer);
    glBindFramebuffer(GL_DRAW_FRAMEBUFFER, buffer.copyFramebuffer);
    glFramebufferTexture2D(GL_DRAW_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_TEXTURE_2D, buffer.copyTexture, 0);
    GLenum status = glCheckFramebufferStatus(GL_DRAW_FRAMEBUFFER);
    if (status == GL_FRAMEBUFFER_COMPLETE) return true;
    return Problem(SSCRErrorUnsupportedTexture,
                   Format("The GPU driver cannot draw into a shared buffer (0x%x).", status));
}

/// Returns EGL_NO_SYNC_KHR when nothing was copied.
EGLSyncKHR SSCRRecorder::CopyWithOpenGl(int index) {
    EGLSyncKHR copied = EGL_NO_SYNC_KHR;
    EGLContext current = eglGetCurrentContext();
    // Objects made in a context that Unity has replaced no longer exist.
    if (_copyContext == EGL_NO_CONTEXT) _copyContext = current;
    if (current != EGL_NO_CONTEXT && current == _copyContext && !Ended()) {
        SavedState saved;
        std::string problem;
        Buffer &buffer = _buffers[index];
        if (!g_copier.Prepare(&problem)) {
            Problem(SSCRErrorEncodingFailed, problem);
        } else if (EnsureCopyTarget(buffer)) {
            glBindTexture(GL_TEXTURE_2D, _source);
            glBindSampler(0, 0);
            if (_sourceIsSrgb < 0) {
                GLint format = 0;
                glGetTexLevelParameteriv(GL_TEXTURE_2D, 0, GL_TEXTURE_INTERNAL_FORMAT, &format);
                _sourceIsSrgb = format == GL_SRGB8_ALPHA8;
            }
            glBindFramebuffer(GL_DRAW_FRAMEBUFFER, buffer.copyFramebuffer);
            glViewport(0, 0, _config.width, _config.height);
            glColorMask(GL_TRUE, GL_TRUE, GL_TRUE, GL_TRUE);
            glUseProgram(g_copier.program);
            glUniform1i(g_copier.encode, _sourceIsSrgb);
            glBindVertexArray(g_copier.vertexArray);
            glDrawArrays(GL_TRIANGLES, 0, 3);
            copied = GetEgl().createSync(_display, EGL_SYNC_FENCE_KHR, nullptr);
            glFlush();  // so that the fence can be reached
        }
    }
    return copied;
}

bool SSCRRecorder::CopyWithVulkan(int index) {
    if (Ended()) return false;
    std::string problem = _vulkan->Record(index);
    return problem.empty() || Problem(SSCRErrorEncodingFailed, problem);
}

void SSCRRecorder::CopyFrame(int index, int64_t timestampNs) {
    EGLSyncKHR copied = EGL_NO_SYNC_KHR;
    bool usable;
    if (_vulkan) {
        usable = CopyWithVulkan(index);
    } else {
        copied = CopyWithOpenGl(index);
        usable = copied != EGL_NO_SYNC_KHR;
    }
    if (usable) {
        std::lock_guard<std::mutex> lock(_mutex);
        usable = !_videoDone;  // else too late, the encoder is closed
        if (usable) _jobs.push_back({index, timestampNs, copied});
    }
    if (!usable) {
        if (copied != EGL_NO_SYNC_KHR) GetEgl().destroySync(_display, copied);
        AbortFrame(index);
        return;
    }
    _changed.notify_all();
}

bool SSCRRecorder::ReleaseCopyTargets() {
    if (_vulkan) return _threadsDone && _vulkan->Close();
    if (_copyContext == EGL_NO_CONTEXT || eglGetCurrentContext() != _copyContext) return true;
    for (Buffer &buffer : _buffers) {
        if (buffer.copyFramebuffer) glDeleteFramebuffers(1, &buffer.copyFramebuffer);
        if (buffer.copyTexture) glDeleteTextures(1, &buffer.copyTexture);
        buffer.copyFramebuffer = buffer.copyTexture = 0;
    }
    return true;
}

// ---------------------------------------------------------------- Video thread

void SSCRRecorder::RunVideo() {
    pthread_setname_np(pthread_self(), "SSCR Video");
    std::string problem = OpenVideoThread();
    if (!problem.empty()) Problem(SSCRErrorEncoderSetupFailed, problem);
    {
        std::lock_guard<std::mutex> lock(_mutex);
        _videoReady = true;
        // From here on frames are accepted.
        if (_problemCode == SSCRErrorNone && _state == SSCRStateStarting) _state = SSCRStateRecording;
    }

    std::unique_lock<std::mutex> lock(_mutex);
    while (_state != SSCRStateCancelled && _problemCode == SSCRErrorNone) {
        if (!_jobs.empty()) {
            Job job = _jobs.front();
            _jobs.pop_front();
            lock.unlock();
            DrawFrame(job);
            lock.lock();
        } else if (_state == SSCRStateFinishing) {
            if (_inFlight == 0 || SSCRHostNow() > _stopHostNs + kFrameWaitNs) break;
            _changed.wait_for(lock, std::chrono::milliseconds(10));
        } else {
            _changed.wait(lock);
        }
    }
    _videoDone = true;
    std::deque<Job> unused;
    unused.swap(_jobs);
    bool finish = _state == SSCRStateFinishing && _problemCode == SSCRErrorNone;
    if (finish && _lastTimestampNs < 0) {
        _problemCode = SSCRErrorNoFrames;
        _problem = "Recording stopped before the first frame was captured.";
        finish = false;
    }
    lock.unlock();

    for (const Job &job : unused) {
        if (!_vulkan) GetEgl().destroySync(_display, job.copied);
        EndFrame(job.buffer, true);
    }
    CloseVideoThread();
    if (finish) {
        media_status_t status = AMediaCodec_signalEndOfInputStream(_video);
        if (status != AMEDIA_OK)
            Problem(SSCRErrorEncodingFailed, Format("The video encoder did not accept the end of the video (%d).", status));
    }
}

/// Returns an empty text on success.
std::string SSCRRecorder::OpenVideoThread() {
    const Egl &egl = GetEgl();
    if (!egl.Complete()) return "This device lacks an EGL extension that recording needs.";

    const EGLint attributes[] = {EGL_RED_SIZE, 8, EGL_GREEN_SIZE, 8, EGL_BLUE_SIZE, 8, EGL_ALPHA_SIZE, 8,
                                 EGL_RENDERABLE_TYPE, EGL_OPENGL_ES3_BIT, EGL_SURFACE_TYPE, EGL_WINDOW_BIT,
                                 EGL_RECORDABLE_ANDROID, EGL_TRUE, EGL_NONE};
    EGLConfig config;
    EGLint count = 0;
    if (!eglInitialize(_display, nullptr, nullptr) || !eglChooseConfig(_display, attributes, &config, 1, &count) || count < 1)
        return Format("No EGL configuration can draw into the video encoder (0x%x).", eglGetError());
    const EGLint version[] = {EGL_CONTEXT_CLIENT_VERSION, 3, EGL_NONE};
    _context = eglCreateContext(_display, config, EGL_NO_CONTEXT, version);
    if (_context == EGL_NO_CONTEXT) return Format("eglCreateContext failed (0x%x).", eglGetError());
    _surface = eglCreateWindowSurface(_display, config, _window, nullptr);
    if (_surface == EGL_NO_SURFACE) return Format("The video encoder's surface was rejected (0x%x).", eglGetError());
    if (!eglMakeCurrent(_display, _surface, _surface, _context)) return Format("eglMakeCurrent failed (0x%x).", eglGetError());

    std::string problem;
    _program = BuildProgram(kDrawShader, &problem);
    if (!_program) return problem;
    glGenVertexArrays(1, &_vertexArray);
    glBindVertexArray(_vertexArray);
    glUseProgram(_program);
    glViewport(0, 0, _config.width, _config.height);
    glDisable(GL_DITHER);

    problem = _vulkan ? OpenVulkanBuffers() : OpenSharedBuffers();
    if (!problem.empty()) return problem;
    GLenum error = glGetError();
    return error == GL_NO_ERROR ? "" : Format("OpenGL ES setup failed (0x%x).", error);
}

std::string SSCRRecorder::OpenVulkanBuffers() {
    std::string problem = _vulkan->Open();
    if (!problem.empty()) return problem;
    // One is enough: every draw is complete before the next upload.
    // "Rarely" gives memory without a CPU cache. That saves flushing it, about 2.5 ms per 1080p frame on a Galaxy S21.
    return OpenSharedBuffer(_upload, AHARDWAREBUFFER_USAGE_GPU_SAMPLED_IMAGE | AHARDWAREBUFFER_USAGE_CPU_WRITE_RARELY);
}

std::string SSCRRecorder::OpenSharedBuffers() {
    for (Buffer &buffer : _buffers) {
        std::string problem = OpenSharedBuffer(buffer, AHARDWAREBUFFER_USAGE_GPU_SAMPLED_IMAGE | AHARDWAREBUFFER_USAGE_GPU_COLOR_OUTPUT);
        if (!problem.empty()) return problem;
    }
    return "";
}

std::string SSCRRecorder::OpenSharedBuffer(Buffer &buffer, uint64_t usage) {
    const Egl &egl = GetEgl();
    AHardwareBuffer_Desc description = {};
    description.width = (uint32_t)_config.width;
    description.height = (uint32_t)_config.height;
    description.layers = 1;
    description.format = AHARDWAREBUFFER_FORMAT_R8G8B8A8_UNORM;
    description.usage = usage;
    int result = AHardwareBuffer_allocate(&description, &buffer.memory);
    if (result != 0) return Format("Could not allocate a %dx%d GPU buffer (%d).", _config.width, _config.height, result);
    const EGLint keep[] = {EGL_IMAGE_PRESERVED_KHR, EGL_TRUE, EGL_NONE};
    buffer.image = egl.createImage(_display, EGL_NO_CONTEXT, EGL_NATIVE_BUFFER_ANDROID,
                                   egl.getNativeClientBuffer(buffer.memory), keep);
    if (buffer.image == EGL_NO_IMAGE_KHR) return Format("eglCreateImageKHR failed (0x%x).", eglGetError());
    glGenTextures(1, &buffer.drawTexture);
    glBindTexture(GL_TEXTURE_2D, buffer.drawTexture);
    egl.imageTargetTexture(GL_TEXTURE_2D, buffer.image);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_NEAREST);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_NEAREST);
    return "";
}

bool SSCRRecorder::WaitForCopy(const Job &job) {
    if (!_vulkan) {
        EGLint waited = GetEgl().clientWaitSync(_display, job.copied, 0, (EGLTimeKHR)kGpuWaitNs);
        GetEgl().destroySync(_display, job.copied);
        return waited == EGL_CONDITION_SATISFIED_KHR;
    }
    // Unity submits the copy at the end of its frame, which can take long while a scene loads.
    // Other frames are dropped meanwhile.
    while (true) {
        SSCRVulkanFrames::Progress progress = _vulkan->Check(job.buffer);
        if (progress == SSCRVulkanFrames::Copied) return true;
        if (progress == SSCRVulkanFrames::Lost) return Problem(SSCRErrorEncodingFailed, "Unity's Vulkan device was lost.");
        {
            std::lock_guard<std::mutex> lock(_mutex);
            if (_state == SSCRStateCancelled || _problemCode != SSCRErrorNone) return false;
            if (_state == SSCRStateFinishing && SSCRHostNow() > _stopHostNs + kFrameWaitNs) return false;
        }
        usleep(1000);
    }
}

/// Copies the frame with the CPU, because not every OpenGL ES driver can read Vulkan's memory.
bool SSCRRecorder::UploadFrame(int index) {
    AHardwareBuffer_Desc description;
    AHardwareBuffer_describe(_upload.memory, &description);
    void *target = nullptr;
    int result = AHardwareBuffer_lock(_upload.memory, AHARDWAREBUFFER_USAGE_CPU_WRITE_RARELY, -1, nullptr, &target);
    if (result != 0 || !target) return Problem(SSCRErrorEncodingFailed, Format("Could not write to a GPU buffer (%d).", result));
    size_t row = (size_t)_config.width * 4, targetRow = (size_t)description.stride * 4;
    bool copied = _vulkan->Read(index, [&](const void *pixels) {
        for (int y = 0; y < _config.height; y++)
            memcpy((uint8_t *)target + y * targetRow, (const uint8_t *)pixels + y * row, row);
    });
    AHardwareBuffer_unlock(_upload.memory, nullptr);
    return copied;
}

void SSCRRecorder::DrawFrame(const Job &job) {
    const Egl &egl = GetEgl();
    bool copied = WaitForCopy(job);
    int64_t last;
    {
        std::lock_guard<std::mutex> lock(_mutex);
        last = _lastTimestampNs;
    }
    // MediaCodec counts microseconds, and two frames must not share one.
    bool usable = copied && (last < 0 || job.timestampNs / 1000 > last / 1000);
    if (usable && _vulkan) usable = UploadFrame(job.buffer);
    if (usable) {
        // Binding also makes what others wrote to the buffer visible.
        glBindTexture(GL_TEXTURE_2D, _vulkan ? _upload.drawTexture : _buffers[job.buffer].drawTexture);
        glDrawArrays(GL_TRIANGLES, 0, 3);
        EGLSyncKHR drawn = egl.createSync(_display, EGL_SYNC_FENCE_KHR, nullptr);
        egl.presentationTime(_display, _surface, job.timestampNs);
        // Blocks while the encoder is behind. Then all buffers fill up and frames are dropped.
        usable = eglSwapBuffers(_display, _surface) == EGL_TRUE;
        if (!usable) Problem(SSCRErrorEncodingFailed, Format("The video encoder did not accept a frame (0x%x).", eglGetError()));
        if (drawn != EGL_NO_SYNC_KHR) {
            egl.clientWaitSync(_display, drawn, 0, (EGLTimeKHR)kGpuWaitNs);
            egl.destroySync(_display, drawn);
        }
    }
    if (usable) {
        std::lock_guard<std::mutex> lock(_mutex);
        _lastTimestampNs = job.timestampNs;
    }
    EndFrame(job.buffer, !usable);
}

void SSCRRecorder::CloseVideoThread() {
    // Some drivers keep objects that are not deleted before their context.
    if (_context != EGL_NO_CONTEXT && eglGetCurrentContext() == _context) {
        for (Buffer &buffer : _buffers) glDeleteTextures(1, &buffer.drawTexture);
        glDeleteTextures(1, &_upload.drawTexture);
        glDeleteVertexArrays(1, &_vertexArray);
        glDeleteProgram(_program);
        glFinish();
    }
    eglMakeCurrent(_display, EGL_NO_SURFACE, EGL_NO_SURFACE, EGL_NO_CONTEXT);
    if (_surface != EGL_NO_SURFACE) eglDestroySurface(_display, _surface);
    if (_context != EGL_NO_CONTEXT) eglDestroyContext(_display, _context);
    _surface = EGL_NO_SURFACE;
    _context = EGL_NO_CONTEXT;
    eglReleaseThread();
}

// ---------------------------------------------------------------- Writer thread

void SSCRRecorder::RunWriter() {
    pthread_setname_np(pthread_self(), "SSCR Writer");
    std::thread video;
    if (OpenFile() && OpenVideoEncoder() && ((!_gameRing && !_microphoneRing) || OpenAudioEncoder())) {
        video = std::thread([this] { RunVideo(); });
        // Opening it takes a moment, so the microphone joins a recording that already runs.
        if (_microphoneRing)
            _microphone = std::make_unique<SSCRMicrophone>(
                _microphoneRing, [this](const std::string &problem) { Problem(SSCRErrorNotSupported, problem); });
        WriteUntilDone();
    }

    _microphone.reset();
    // Stopping the encoder also frees a video thread that waits for it.
    if (Ended() && _video) AMediaCodec_stop(_video);
    if (video.joinable()) video.join();
    _threadsDone = true;
    Close();

    bool keep;
    {
        std::lock_guard<std::mutex> lock(_mutex);
        keep = _state != SSCRStateCancelled && _problemCode == SSCRErrorNone;
        if (keep) _state = SSCRStateCompleted;
    }
    if (keep) return;
    if (_createdFile) unlink(_path.c_str());
    std::lock_guard<std::mutex> lock(_mutex);
    if (_state != SSCRStateCancelled) _state = SSCRStateFailed;
}

bool SSCRRecorder::OpenFile() {
    _file = open(_path.c_str(), O_CREAT | O_EXCL | O_RDWR | O_CLOEXEC, 0644);
    if (_file < 0) return Problem(SSCRErrorEncoderSetupFailed, Format("Cannot create the file: %s.", strerror(errno)));
    _createdFile = true;
    _muxer = AMediaMuxer_new(_file, AMEDIAMUXER_OUTPUT_FORMAT_MPEG_4);
    return _muxer || Problem(SSCRErrorEncoderSetupFailed, "MediaMuxer could not be created.");
}

bool SSCRRecorder::OpenVideoEncoder() {
    std::string problem;
    if (_config.videoCodec == SSCRCodecHevc) {
        problem = OpenVideoEncoder(SSCRCodecHevc, 0);
        if (problem.empty()) return true;
        __android_log_print(ANDROID_LOG_INFO, "SSCR", "%s", problem.c_str());
        CloseVideoEncoder();
        std::lock_guard<std::mutex> lock(_mutex);
        _codec = SSCRCodecH264;  // C# tells the developer
    }
    int level = AvcLevel(_config);
    if (level) problem = OpenVideoEncoder(SSCRCodecH264, level);
    if (!level || !problem.empty()) {
        // Some encoders reject a profile, level or bitrate mode, so this leaves the choice to them.
        CloseVideoEncoder();
        problem = OpenVideoEncoder(SSCRCodecH264, 0);
    }
    return problem.empty() || Problem(SSCRErrorEncoderSetupFailed, problem);
}

std::string SSCRRecorder::OpenVideoEncoder(SSCRCodec codec, int level) {
    const bool hevc = codec == SSCRCodecHevc;
    const char *name = hevc ? "HEVC" : "H.264";
    const char *mime = hevc ? "video/hevc" : "video/avc";
    const int bitrate = hevc ? SSCRHevcBitrate(_config.videoBitrate) : _config.videoBitrate;
    _video = hevc ? AMediaCodec_createCodecByName(SSCRJavaHevcEncoder().c_str()) : AMediaCodec_createEncoderByType(mime);
    if (!_video) return Format("This device has no %s encoder.", name);
    AMediaFormat *format = AMediaFormat_new();
    AMediaFormat_setString(format, "mime", mime);
    AMediaFormat_setInt32(format, "width", _config.width);
    AMediaFormat_setInt32(format, "height", _config.height);
    AMediaFormat_setInt32(format, "color-format", kColorFormatSurface);
    AMediaFormat_setInt32(format, "bitrate", bitrate);
    AMediaFormat_setInt32(format, "frame-rate", _config.frameRate);
    AMediaFormat_setInt32(format, "i-frame-interval", 2);
    AMediaFormat_setInt32(format, "max-bframes", 0);
    AMediaFormat_setInt32(format, "priority", 0);
    AMediaFormat_setInt32(format, "color-standard", kColorStandardBt601Pal);
    AMediaFormat_setInt32(format, "color-range", kColorRangeLimited);
    AMediaFormat_setInt32(format, "color-transfer", kColorTransferSdrVideo);
    // With a variable bitrate, phones may use several times the bitrate that was asked for.
    if (hevc || level) AMediaFormat_setInt32(format, "bitrate-mode", kBitrateModeConstant);
    if (level) {
        AMediaFormat_setInt32(format, "profile", kAvcProfileHigh);
        AMediaFormat_setInt32(format, "level", level);
    }
    media_status_t status = AMediaCodec_configure(_video, format, nullptr, nullptr, AMEDIACODEC_CONFIGURE_FLAG_ENCODE);
    AMediaFormat_delete(format);
    if (status != AMEDIA_OK)
        return Format("The %s encoder does not accept %dx%d at %d fps and %d bit/s (%d).", name, _config.width,
                      _config.height, _config.frameRate, bitrate, status);
    status = AMediaCodec_createInputSurface(_video, &_window);
    if (status != AMEDIA_OK || !_window) return Format("The %s encoder has no input surface (%d).", name, status);
    status = AMediaCodec_start(_video);
    return status == AMEDIA_OK ? "" : Format("The %s encoder did not start (%d).", name, status);
}

void SSCRRecorder::CloseVideoEncoder() {
    if (_video) AMediaCodec_delete(_video);
    if (_window) ANativeWindow_release(_window);
    _video = nullptr;
    _window = nullptr;
}

bool SSCRRecorder::OpenAudioEncoder() {
    // Same rates as on iOS and macOS. The mixer converts other rates.
    _audioRate = _config.audioSampleRate == 44100 ? 44100 : 48000;
    _mixer = std::make_unique<SSCRAudioMixer>(_audioRate);
    if (_gameRing) _mixer->AddSource(_gameRing, _config.gameVolume);
    if (_microphoneRing) _mixer->AddSource(_microphoneRing, _config.microphoneVolume);
    _audio = AMediaCodec_createEncoderByType("audio/mp4a-latm");
    if (!_audio) return Problem(SSCRErrorEncoderSetupFailed, "This device has no AAC encoder.");
    AMediaFormat *format = AMediaFormat_new();
    AMediaFormat_setString(format, "mime", "audio/mp4a-latm");
    AMediaFormat_setInt32(format, "sample-rate", _audioRate);
    AMediaFormat_setInt32(format, "channel-count", 2);
    AMediaFormat_setInt32(format, "bitrate", _config.audioBitrate);
    AMediaFormat_setInt32(format, "aac-profile", kAacProfileLc);
    AMediaFormat_setInt32(format, "max-input-size", 16384);
    media_status_t status = AMediaCodec_configure(_audio, format, nullptr, nullptr, AMEDIACODEC_CONFIGURE_FLAG_ENCODE);
    AMediaFormat_delete(format);
    if (status == AMEDIA_OK) status = AMediaCodec_start(_audio);
    return status == AMEDIA_OK ||
           Problem(SSCRErrorEncoderSetupFailed,
                   Format("The AAC encoder does not accept %d Hz and %d bit/s (%d).", _audioRate, _config.audioBitrate, status));
}

void SSCRRecorder::WriteUntilDone() {
    while (!Ended()) {
        // This wait also sets the pace of the loop.
        if (!Drain(_video, false, _videoEnded ? 0 : kDrainWaitUs)) return;
        if (_videoEnded && _audio) usleep(1000);
        if (_audio) {
            WriteAudio();
            if (!Drain(_audio, true, 0)) return;
        }

        int64_t stopHostNs, endNs, last;
        bool videoDone;
        {
            std::lock_guard<std::mutex> lock(_mutex);
            if (_state != SSCRStateFinishing) continue;
            stopHostNs = _stopHostNs;
            last = _lastTimestampNs;
            endNs = _endNs > last ? _endNs : last + kSecond / _config.frameRate;
            videoDone = _videoDone && last >= 0;
        }
        if (_audio && videoDone && !FinishAudio(stopHostNs, endNs)) return;
        if (_videoEnded && (!_audio || _audioEnded)) {
            if (!_muxerStarted) {
                Problem(SSCRErrorEncodingFailed, "An encoder produced no data.");
                return;
            }
            // An empty last sample tells the muxer how long the last frame stays.
            AMediaCodecBufferInfo end = {0, 0, endNs / 1000, kFlagEndOfStream};
            uint8_t nothing = 0;
            AMediaMuxer_writeSampleData(_muxer, (size_t)_videoTrack, &nothing, &end);
            return;
        }
        if (SSCRHostNow() > stopHostNs + kFinishLimitNs) {
            Problem(SSCRErrorEncodingFailed, "The encoders did not finish in time.");
            return;
        }
    }
}

/// Moves everything that is ready from an encoder to the file. False ends the recording.
bool SSCRRecorder::Drain(AMediaCodec *codec, bool audio, int64_t timeoutUs) {
    bool &ended = audio ? _audioEnded : _videoEnded;
    while (!ended) {
        AMediaCodecBufferInfo info;
        ssize_t index = AMediaCodec_dequeueOutputBuffer(codec, &info, timeoutUs);
        timeoutUs = 0;
        if (index == AMEDIACODEC_INFO_TRY_AGAIN_LATER) return true;
        if (index == AMEDIACODEC_INFO_OUTPUT_BUFFERS_CHANGED) continue;
        if (index == AMEDIACODEC_INFO_OUTPUT_FORMAT_CHANGED) {
            ssize_t &track = audio ? _audioTrack : _videoTrack;
            if (track >= 0) continue;  // only details changed, and the muxer has started
            AMediaFormat *format = AMediaCodec_getOutputFormat(codec);
            if (audio) {
                int32_t delay = 0;
                if (!AMediaFormat_getInt32(format, "encoder-delay", &delay) || delay <= 0) delay = kAacDelaySamples;
                _audioDelayUs = (int64_t)delay * 1000000 / _audioRate;
            }
            track = AMediaMuxer_addTrack(_muxer, format);
            AMediaFormat_delete(format);
            if (track < 0)
                return Problem(SSCRErrorEncodingFailed, Format("MediaMuxer rejected the %s track (%d).", audio ? "audio" : "video", (int)track));
            if (_videoTrack < 0 || (_audio && _audioTrack < 0)) continue;
            media_status_t status = AMediaMuxer_start(_muxer);
            if (status != AMEDIA_OK) return Problem(SSCRErrorEncodingFailed, Format("MediaMuxer did not start (%d).", status));
            _muxerStarted = true;
            for (const Sample &sample : _waiting)
                if (!WriteNow(sample.audio, sample.data.data(), sample.info)) return false;
            _waiting.clear();
            continue;
        }
        if (index < 0) return Problem(SSCRErrorEncodingFailed, Format("The %s encoder failed (%d).", audio ? "AAC" : "video", (int)index));

        size_t size = 0;
        uint8_t *data = AMediaCodec_getOutputBuffer(codec, (size_t)index, &size);
        bool ok = true;
        // The codec configuration is already part of the track format.
        if (data && info.size > 0 && !(info.flags & kFlagCodecConfig)) ok = Write(audio, data + info.offset, info);
        if (info.flags & kFlagEndOfStream) ended = true;
        AMediaCodec_releaseOutputBuffer(codec, (size_t)index, false);
        if (!ok) return false;
    }
    return true;
}

bool SSCRRecorder::Write(bool audio, const uint8_t *data, const AMediaCodecBufferInfo &original) {
    AMediaCodecBufferInfo info = original;
    info.offset = 0;
    info.flags &= ~kFlagEndOfStream;
    if (audio) {
        // Leave out the filler. Times are rounded, so a packet may start just before zero.
        info.presentationTimeUs -= _audioDelayUs;
        if (info.presentationTimeUs < -1000) return true;
        info.presentationTimeUs = std::max<int64_t>(0, info.presentationTimeUs);
    }
    if (_muxerStarted) return WriteNow(audio, data, info);
    _waitingBytes += (size_t)info.size;
    if (_waitingBytes > kMaxWaitingBytes) return Problem(SSCRErrorEncodingFailed, "An encoder did not report its format.");
    _waiting.push_back({audio, std::vector<uint8_t>(data, data + info.size), info});
    return true;
}

bool SSCRRecorder::WriteNow(bool audio, const uint8_t *data, const AMediaCodecBufferInfo &info) {
    // The muxer does not accept times that go backwards.
    if (info.presentationTimeUs <= _lastUs[audio]) return true;
    _lastUs[audio] = info.presentationTimeUs;
    media_status_t status = AMediaMuxer_writeSampleData(_muxer, (size_t)(audio ? _audioTrack : _videoTrack), data, &info);
    if (status != AMEDIA_OK)
        return Problem(SSCRErrorEncodingFailed, Format("Writing to the file failed (%d). The storage may be full.", status));
    if (audio) return true;
    std::lock_guard<std::mutex> lock(_mutex);
    _written++;
    return true;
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

/// Gives the encoder what it takes now and keeps the rest.
bool SSCRRecorder::FeedAudio(int64_t minimum) {
    while (_mixer->ReadyFrames() >= minimum && _mixer->ReadyFrames() > 0) {
        ssize_t index = AMediaCodec_dequeueInputBuffer(_audio, 0);
        int64_t frames = _mixer->ReadyFrames();
        if (index < 0) {
            if (frames < (int64_t)_audioRate * kRingSeconds) break;
            _mixer->Take(frames);
            _audioDiscarded += frames;  // the encoder is stuck, so do not queue without limit
        } else {
            size_t capacity = 0;
            auto *out = reinterpret_cast<int16_t *>(AMediaCodec_getInputBuffer(_audio, (size_t)index, &capacity));
            frames = std::min(frames, (int64_t)(capacity / (2 * sizeof(int16_t))));
            const float *in = _mixer->Take(frames);
            for (int64_t i = 0; i < frames * 2; i++)
                out[i] = (int16_t)lrintf(std::max(-1.0f, std::min(1.0f, in[i])) * 32767.0f);
            media_status_t status = AMediaCodec_queueInputBuffer(_audio, (size_t)index, 0, (size_t)frames * 2 * sizeof(int16_t),
                                                                 (uint64_t)(_audioPosition * 1000000 / _audioRate), 0);
            if (status != AMEDIA_OK) return Problem(SSCRErrorEncodingFailed, Format("The AAC encoder failed (%d).", status));
        }
        _audioPosition += frames;
    }
    std::lock_guard<std::mutex> lock(_mutex);
    _audioWritten = _audioPosition - _audioDiscarded;
    _audioLost = _mixer->LostFrames() + _audioDiscarded;
    _audioSilent = _mixer->SilentFrames();
    return true;
}

/// Called repeatedly after the last video frame. Waits for the last sound, pads it to the end of
/// the video and tells the encoder that it was the last.
bool SSCRRecorder::FinishAudio(int64_t stopHostNs, int64_t endNs) {
    if (_audioEndQueued) return true;
    if (!_audioFinished) {
        CollectAudio(stopHostNs);
        if (_mixer->Position() < stopHostNs && SSCRHostNow() < stopHostNs + kAudioStopWaitNs) return true;
        _mixer->Finish(endNs);
        _audioFinished = true;
    }
    if (!FeedAudio(1)) return false;
    if (_mixer->ReadyFrames() > 0) return true;
    ssize_t index = AMediaCodec_dequeueInputBuffer(_audio, 0);
    if (index < 0) return true;
    media_status_t status = AMediaCodec_queueInputBuffer(_audio, (size_t)index, 0, 0,
                                                         (uint64_t)(_audioPosition * 1000000 / _audioRate), kFlagEndOfStream);
    if (status != AMEDIA_OK) return Problem(SSCRErrorEncodingFailed, Format("The AAC encoder failed (%d).", status));
    _audioEndQueued = true;
    return true;
}

/// The video thread has ended. Completes the file if it is wanted.
void SSCRRecorder::Close() {
    if (_audio) {
        AMediaCodec_stop(_audio);
        AMediaCodec_delete(_audio);
    }
    if (_video) {
        AMediaCodec_stop(_video);
        AMediaCodec_delete(_video);
    }
    if (_window) ANativeWindow_release(_window);
    if (_muxer) {
        if (_muxerStarted) {
            media_status_t status = AMediaMuxer_stop(_muxer);
            if (status != AMEDIA_OK && !Ended())
                Problem(SSCRErrorEncodingFailed, Format("The file could not be completed (%d). The storage may be full.", status));
        }
        AMediaMuxer_delete(_muxer);
    }
    if (_file >= 0) close(_file);
    _audio = _video = nullptr;
    _window = nullptr;
    _muxer = nullptr;
    _file = -1;
}

// GENERATED COPY of Native/Apple/SSCRRecorder.mm. Do not edit.
// Shared by iOS and macOS. Edit only in Native/Apple, then run build_apple.sh.
#import "SSCRRecorder.h"

#import "SSCRMicrophone.h"
#include "SSCRAudioMixer.h"

#import <AVFoundation/AVFoundation.h>
#import <TargetConditionals.h>
#if TARGET_OS_IOS
#import <UIKit/UIKit.h>
#endif

#include <mutex>
#include <time.h>
#include <vector>

#if !__has_feature(objc_arc)
#error SSCRRecorder.mm must be compiled with -fobjc-arc
#endif

namespace {

// Frames between reservation and append. More only adds latency and memory.
const int kMaxFramesInFlight = 4;
// Pixel buffers alive at once, including the ones the encoder still holds.
const int kMaxPixelBuffers = 10;
// How long a stop waits for frames whose GPU work never reports back.
const double kStopTimeoutSeconds = 2.0;
const int32_t kNsPerSecond = 1000000000;

// Sound waits in the ring this long, also while the encoder opens.
const int kRingSeconds = 3;
const int64_t kAudioIntervalNs = 50 * NSEC_PER_MSEC;
// Blocks are used only after this delay, so a pause that falls inside one is already known.
const int64_t kAudioDelayNs = 50 * NSEC_PER_MSEC;
// When no sound arrives for this long, silence is written so the writer does not hold back video.
const int64_t kAudioStallNs = 250 * NSEC_PER_MSEC;
// How long a stop waits for the last sound.
const int64_t kAudioStopWaitNs = 100 * NSEC_PER_MSEC;
const int64_t kMinAudioChunk = 1024;
const int64_t kMaxAudioChunk = 8192;

struct ClockMark {
    int64_t hostNs;
    int64_t elapsedNs;
    bool running;
};

int64_t HostNow() { return (int64_t)clock_gettime_nsec_np(CLOCK_UPTIME_RAW); }

CMTime TimeFromNs(int64_t ns) { return CMTimeMake(ns, kNsPerSecond); }

}  // namespace

@implementation SSCRRecorder {
    SSCRConfig _config;
    NSString *_path;
    id<MTLTexture> _source;
    dispatch_queue_t _queue;

    // Guarded by _mutex.
    std::mutex _mutex;
    SSCRState _state;
    SSCRErrorCode _errorCode;
    NSString *_errorMessage;
    SSCRCodec _codec;
    int64_t _written;
    int64_t _dropped;
    int _inFlight;
    std::vector<ClockMark> _clockMarks;
    int64_t _stopHostNs;
    BOOL _inBackground;
    int64_t _audioLost;
    int64_t _audioSilent;
    int64_t _audioWritten;

    // Null when that sound is not recorded.
    std::shared_ptr<SSCRAudioRing> _gameRing;
    std::shared_ptr<SSCRAudioRing> _microphoneRing;

    // Set up on _queue before the state becomes Recording. The render thread reads them after that.
    AVAssetWriter *_writer;
    AVAssetWriterInput *_input;
    AVAssetWriterInputPixelBufferAdaptor *_adaptor;
    CVMetalTextureCacheRef _textureCache;
    NSDictionary *_poolLimits;

    // Used only on _queue.
    int64_t _lastTimestampNs;
    int64_t _endNs;
    BOOL _finishStarted;
    AVAssetWriterInput *_audioInput;
    CMAudioFormatDescriptionRef _audioFormat;
    dispatch_source_t _audioTimer;
    std::unique_ptr<SSCRAudioMixer> _mixer;
    int64_t _audioPosition;
    int64_t _audioDiscarded;
#if TARGET_OS_OSX
    SSCRMicrophone *_microphone;
#endif

#if TARGET_OS_IOS
    // Used only on the main thread.
    UIBackgroundTaskIdentifier _backgroundTask;
#endif
}

- (instancetype)initWithConfig:(SSCRConfig)config path:(NSString *)path texture:(id<MTLTexture>)texture {
    self = [super init];
    if (self) {
        _config = config;
        _path = [path copy];
        _source = texture;
        _state = SSCRStateStarting;
        _errorMessage = @"";
        _codec = (SSCRCodec)config.videoCodec;
        _lastTimestampNs = -1;
        _endNs = -1;
        _queue = dispatch_queue_create("com.sunshine.camerarecorder.writer",
                                       dispatch_queue_attr_make_with_qos_class(DISPATCH_QUEUE_SERIAL, QOS_CLASS_USER_INITIATED, 0));
        int64_t ringFrames = (int64_t)config.audioSampleRate * kRingSeconds;
        if (config.recordAudio) _gameRing = std::make_shared<SSCRAudioRing>(ringFrames);
        if (config.recordMicrophone) _microphoneRing = std::make_shared<SSCRAudioRing>(ringFrames);
        _poolLimits = @{(id)kCVPixelBufferPoolAllocationThresholdKey : @(kMaxPixelBuffers)};
#if TARGET_OS_IOS
        _backgroundTask = UIBackgroundTaskInvalid;
        [[NSNotificationCenter defaultCenter] addObserver:self
                                                 selector:@selector(applicationDidEnterBackground)
                                                     name:UIApplicationDidEnterBackgroundNotification
                                                   object:nil];
#endif
    }
    return self;
}

- (void)dealloc {
#if TARGET_OS_IOS
    [[NSNotificationCenter defaultCenter] removeObserver:self];
#endif
    [self stopAudio];
    if (_audioFormat) CFRelease(_audioFormat);
    if (_textureCache) CFRelease(_textureCache);
}

#pragma mark - Start

- (void)start {
    dispatch_async(_queue, ^{
        @autoreleasepool {
            {
                std::lock_guard<std::mutex> lock(self->_mutex);
                if (self->_state != SSCRStateStarting) return;
            }
            [self startMicrophone];
            NSString *problem = nil;
            @try {
                problem = [self openWriter];
            } @catch (NSException *exception) {
                problem = exception.reason ?: exception.name;
            }
            if (problem) {
                [self failWithCode:SSCRErrorEncoderSetupFailed message:problem];
                return;
            }
            [self startAudioTimer];
            std::lock_guard<std::mutex> lock(self->_mutex);
            if (self->_state == SSCRStateStarting) self->_state = SSCRStateRecording;
        }
    });
}

- (NSDictionary *)videoSettingsFor:(SSCRCodec)codec {
    BOOL hevc = codec == SSCRCodecHevc;
    NSMutableDictionary *compression = [@{
        AVVideoAverageBitRateKey : @(hevc ? SSCRHevcBitrate(_config.videoBitrate) : _config.videoBitrate),
        AVVideoExpectedSourceFrameRateKey : @(_config.frameRate),
        AVVideoMaxKeyFrameIntervalKey : @(_config.frameRate * 2),
        AVVideoAllowFrameReorderingKey : @NO,
    } mutableCopy];
    // HEVC uses its Main profile by itself for 8-bit pictures.
    if (!hevc) compression[AVVideoProfileLevelKey] = AVVideoProfileLevelH264HighAutoLevel;
    return @{
        AVVideoCodecKey : hevc ? AVVideoCodecTypeHEVC : AVVideoCodecTypeH264,
        AVVideoWidthKey : @(_config.width),
        AVVideoHeightKey : @(_config.height),
        AVVideoColorPropertiesKey : @{
            AVVideoColorPrimariesKey : AVVideoColorPrimaries_ITU_R_709_2,
            AVVideoTransferFunctionKey : AVVideoTransferFunction_ITU_R_709_2,
            AVVideoYCbCrMatrixKey : AVVideoYCbCrMatrix_ITU_R_709_2,
        },
        AVVideoCompressionPropertiesKey : compression,
    };
}

/// Returns nil on success, otherwise a description of the problem.
- (NSString *)openWriter {
    CVReturn cacheResult = CVMetalTextureCacheCreate(kCFAllocatorDefault, nil, _source.device, nil, &_textureCache);
    if (cacheResult != kCVReturnSuccess)
        return [NSString stringWithFormat:@"CVMetalTextureCacheCreate failed (%d).", cacheResult];

    NSError *error = nil;
    _writer = [[AVAssetWriter alloc] initWithURL:[NSURL fileURLWithPath:_path] fileType:AVFileTypeMPEG4 error:&error];
    if (!_writer) return [self describe:error];

    SSCRCodec codec = (SSCRCodec)_config.videoCodec;
    NSDictionary *settings = [self videoSettingsFor:codec];
    BOOL accepted = [_writer canApplyOutputSettings:settings forMediaType:AVMediaTypeVideo];
    if (!accepted && codec == SSCRCodecHevc) {
        codec = SSCRCodecH264;
        settings = [self videoSettingsFor:codec];
        accepted = [_writer canApplyOutputSettings:settings forMediaType:AVMediaTypeVideo];
        std::lock_guard<std::mutex> lock(_mutex);
        _codec = codec;
    }
    if (!accepted)
        return [NSString stringWithFormat:@"The H.264 encoder does not accept %dx%d at %d fps and %d bit/s.",
                                          _config.width, _config.height, _config.frameRate, _config.videoBitrate];

    _input = [AVAssetWriterInput assetWriterInputWithMediaType:AVMediaTypeVideo outputSettings:settings];
    _input.expectsMediaDataInRealTime = YES;
    _adaptor = [AVAssetWriterInputPixelBufferAdaptor
        assetWriterInputPixelBufferAdaptorWithAssetWriterInput:_input
                                   sourcePixelBufferAttributes:@{
                                       (id)kCVPixelBufferPixelFormatTypeKey : @(kCVPixelFormatType_32BGRA),
                                       (id)kCVPixelBufferWidthKey : @(_config.width),
                                       (id)kCVPixelBufferHeightKey : @(_config.height),
                                       (id)kCVPixelBufferMetalCompatibilityKey : @YES,
                                       (id)kCVPixelBufferIOSurfacePropertiesKey : @{},
                                   }];
    if (![_writer canAddInput:_input]) return @"AVAssetWriter does not accept the video input.";
    [_writer addInput:_input];
    if (_gameRing || _microphoneRing) {
        NSString *problem = [self addAudioInput];
        if (problem) return problem;
    }
    if (![_writer startWriting]) return [self describe:_writer.error];
    [_writer startSessionAtSourceTime:kCMTimeZero];
    if (!_adaptor.pixelBufferPool) return @"AVAssetWriter did not create a pixel buffer pool.";
    return nil;
}

#pragma mark - Audio

- (std::shared_ptr<SSCRAudioRing>)gameRing {
    return _gameRing;
}

- (void)setClock:(int64_t)elapsedNs running:(BOOL)running {
    if (!_gameRing && !_microphoneRing) return;
    std::lock_guard<std::mutex> lock(_mutex);
    _clockMarks.push_back({HostNow(), elapsedNs, (bool)running});
}

/// Returns nil on success, otherwise a description of the problem.
- (NSString *)addAudioInput {
    int rate = _config.audioSampleRate;
    // AAC at low rates allows only low bitrates, so other rates are converted by the writer.
    NSDictionary *settings = @{
        AVFormatIDKey : @(kAudioFormatMPEG4AAC),
        AVSampleRateKey : @(rate == 44100 ? 44100.0 : 48000.0),
        AVNumberOfChannelsKey : @2,
        AVEncoderBitRateKey : @(_config.audioBitrate),
    };
    if (![_writer canApplyOutputSettings:settings forMediaType:AVMediaTypeAudio])
        return [NSString stringWithFormat:@"The AAC encoder does not accept %d bit/s.", _config.audioBitrate];

    AudioStreamBasicDescription pcm = {};
    pcm.mSampleRate = rate;
    pcm.mFormatID = kAudioFormatLinearPCM;
    pcm.mFormatFlags = kAudioFormatFlagsNativeFloatPacked;
    pcm.mBytesPerPacket = pcm.mBytesPerFrame = 2 * sizeof(float);
    pcm.mFramesPerPacket = 1;
    pcm.mChannelsPerFrame = 2;
    pcm.mBitsPerChannel = 32;
    OSStatus status = CMAudioFormatDescriptionCreate(kCFAllocatorDefault, &pcm, 0, NULL, 0, NULL, NULL, &_audioFormat);
    if (status != noErr) return [NSString stringWithFormat:@"CMAudioFormatDescriptionCreate failed (%d).", (int)status];

    _audioInput = [AVAssetWriterInput assetWriterInputWithMediaType:AVMediaTypeAudio outputSettings:settings];
    _audioInput.expectsMediaDataInRealTime = YES;
    if (![_writer canAddInput:_audioInput]) return @"AVAssetWriter does not accept the audio input.";
    [_writer addInput:_audioInput];
    _mixer = std::make_unique<SSCRAudioMixer>(rate);
    if (_gameRing) _mixer->AddSource(_gameRing, _config.gameVolume);
    if (_microphoneRing) _mixer->AddSource(_microphoneRing, _config.microphoneVolume);
    return nil;
}

/// Queue only. Opening it takes a moment, so the microphone joins a recording that already runs.
- (void)startMicrophone {
#if TARGET_OS_OSX
    if (!_microphoneRing) return;
    __weak SSCRRecorder *weakSelf = self;
    dispatch_queue_t queue = _queue;
    _microphone = [[SSCRMicrophone alloc] initWithRing:_microphoneRing
                                             onProblem:^(NSString *reason) {
                                                 dispatch_async(queue, ^{
                                                     [weakSelf failWithCode:SSCRErrorNotSupported message:reason];
                                                 });
                                             }];
    [_microphone start];
#endif
}

- (void)stopAudio {
    if (_audioTimer) dispatch_source_cancel(_audioTimer);
#if TARGET_OS_OSX
    [_microphone stop];
#endif
}

- (void)startAudioTimer {
    if (!_mixer) return;
    __weak SSCRRecorder *weakSelf = self;
    _audioTimer = dispatch_source_create(DISPATCH_SOURCE_TYPE_TIMER, 0, 0, _queue);
    dispatch_source_set_timer(_audioTimer, DISPATCH_TIME_NOW, (uint64_t)kAudioIntervalNs, kAudioIntervalNs / 5);
    dispatch_source_set_event_handler(_audioTimer, ^{
        @autoreleasepool {
            [weakSelf writeAudio];
        }
    });
    dispatch_resume(_audioTimer);
}

/// Queue only. Moves sound that arrived up to `untilNs` from the rings into the mixer.
- (void)collectAudioUntil:(int64_t)untilNs {
    std::vector<ClockMark> marks;
    {
        std::lock_guard<std::mutex> lock(_mutex);
        marks.swap(_clockMarks);
    }
    for (const ClockMark &mark : marks) _mixer->SetClock(mark.hostNs, mark.elapsedNs, mark.running);
    _mixer->Collect(untilNs);
}

/// Queue only.
- (void)writeAudio {
    if (!_mixer || _finishStarted || _writer.status != AVAssetWriterStatusWriting) return;
    int64_t now = HostNow();
    [self collectAudioUntil:now - kAudioDelayNs];
    _mixer->FillStalls(now, kAudioStallNs);
    [self appendAudioAtLeast:kMinAudioChunk];
}

/// Queue only. Appends what the encoder takes now and keeps the rest.
- (void)appendAudioAtLeast:(int64_t)minimum {
    while (_mixer->ReadyFrames() >= minimum && _mixer->ReadyFrames() > 0) {
        int64_t frames = std::min(_mixer->ReadyFrames(), kMaxAudioChunk);
        if (!_audioInput.readyForMoreMediaData) {
            if (_mixer->ReadyFrames() < (int64_t)_config.audioSampleRate * kRingSeconds) break;
            _mixer->Take(frames);  // the encoder is stuck, so do not queue without limit
            _audioDiscarded += frames;
        } else {
            NSString *problem = [self appendAudio:_mixer->Take(frames) frames:frames];
            if (problem) {
                [self failWithCode:SSCRErrorEncodingFailed message:problem];
                return;
            }
        }
        _audioPosition += frames;
    }
    std::lock_guard<std::mutex> lock(_mutex);
    _audioWritten = _audioPosition - _audioDiscarded;
    _audioLost = _mixer->LostFrames() + _audioDiscarded;
    _audioSilent = _mixer->SilentFrames();
}

/// Returns nil on success, otherwise a description of the problem.
- (NSString *)appendAudio:(const float *)stereo frames:(int64_t)frames {
    size_t bytes = (size_t)frames * 2 * sizeof(float);
    CMBlockBufferRef data = NULL;
    CMSampleBufferRef sample = NULL;
    OSStatus status = CMBlockBufferCreateWithMemoryBlock(kCFAllocatorDefault, NULL, bytes, kCFAllocatorDefault, NULL, 0,
                                                         bytes, kCMBlockBufferAssureMemoryNowFlag, &data);
    if (status == noErr) status = CMBlockBufferReplaceDataBytes(stereo, data, 0, bytes);
    if (status == noErr)
        status = CMAudioSampleBufferCreateReadyWithPacketDescriptions(kCFAllocatorDefault, data, _audioFormat, frames,
                                                                      CMTimeMake(_audioPosition, _config.audioSampleRate),
                                                                      NULL, &sample);
    NSString *problem = nil;
    if (status != noErr) {
        problem = [NSString stringWithFormat:@"Could not create an audio buffer (%d).", (int)status];
    } else {
        @try {
            if (![_audioInput appendSampleBuffer:sample]) problem = [self describe:_writer.error];
        } @catch (NSException *exception) {
            problem = exception.reason ?: exception.name;
        }
    }
    if (sample) CFRelease(sample);
    if (data) CFRelease(data);
    return problem;
}

/// Queue only. Finishes the file as soon as the sound up to the stop has arrived.
- (void)finishAfterLastSound {
    if (_mixer && !_finishStarted && _writer.status == AVAssetWriterStatusWriting) {
        int64_t stopHostNs;
        BOOL hurry;
        {
            std::lock_guard<std::mutex> lock(_mutex);
            if (_state != SSCRStateFinishing) return;
            stopHostNs = _stopHostNs;
            hurry = _inBackground;
        }
        [self collectAudioUntil:stopHostNs];
        if (!hurry && _mixer->Position() < stopHostNs && HostNow() < stopHostNs + kAudioStopWaitNs) {
            __weak SSCRRecorder *weakSelf = self;
            dispatch_after(dispatch_time(DISPATCH_TIME_NOW, 10 * NSEC_PER_MSEC), _queue, ^{
                [weakSelf finishAfterLastSound];
            });
            return;
        }
    }
    [self finishFile];
}

/// Queue only. Writes the remaining sound and pads it to the end of the video.
- (void)finishAudioAt:(int64_t)endNs {
    _mixer->Finish(endNs);
    int64_t deadline = HostNow() + kNsPerSecond;
    [self appendAudioAtLeast:1];
    // The writer needs a moment when a lot is left. This blocks only the private queue.
    while (_mixer->ReadyFrames() > 0 && _writer.status == AVAssetWriterStatusWriting && HostNow() < deadline) {
        usleep(2000);
        [self appendAudioAtLeast:1];
    }
}

#pragma mark - Frames

- (SSCRFrameRequest)beginFrame {
    std::lock_guard<std::mutex> lock(_mutex);
    if (_state == SSCRStateStarting) return SSCRFrameNotReady;
    if (_state != SSCRStateRecording) return SSCRFrameClosed;
    if (_inFlight >= kMaxFramesInFlight || !_input.readyForMoreMediaData) {
        _dropped++;
        return SSCRFrameDropped;
    }
    _inFlight++;
    return SSCRFrameAccepted;
}

- (void)abortFrame {
    dispatch_async(_queue, ^{
        [self frameEndedAsDropped:YES];
    });
}

- (void)encodeFrameAt:(int64_t)timestampNs commandBuffer:(id<MTLCommandBuffer>)commandBuffer {
    CVPixelBufferRef pixelBuffer = NULL;
    CVMetalTextureRef wrapper = NULL;
    id<MTLBlitCommandEncoder> blit = nil;

    // Fails when the encoder still holds every buffer, which is a normal reason to drop a frame.
    CVReturn result = commandBuffer
        ? CVPixelBufferPoolCreatePixelBufferWithAuxAttributes(kCFAllocatorDefault, _adaptor.pixelBufferPool,
                                                              (__bridge CFDictionaryRef)_poolLimits, &pixelBuffer)
        : kCVReturnError;
    if (result == kCVReturnSuccess) {
        // Same pixel format as the source, so the copy moves bytes and never converts color.
        result = CVMetalTextureCacheCreateTextureFromImage(kCFAllocatorDefault, _textureCache, pixelBuffer, nil,
                                                           _source.pixelFormat, _config.width, _config.height, 0, &wrapper);
    }
    id<MTLTexture> target = result == kCVReturnSuccess ? CVMetalTextureGetTexture(wrapper) : nil;
    if (target) blit = [commandBuffer blitCommandEncoder];
    if (!blit) {
        if (wrapper) CFRelease(wrapper);
        if (pixelBuffer) CVPixelBufferRelease(pixelBuffer);
        [self abortFrame];
        return;
    }

    [blit copyFromTexture:_source
              sourceSlice:0
              sourceLevel:0
             sourceOrigin:MTLOriginMake(0, 0, 0)
               sourceSize:MTLSizeMake(_config.width, _config.height, 1)
                toTexture:target
         destinationSlice:0
         destinationLevel:0
        destinationOrigin:MTLOriginMake(0, 0, 0)];
    [blit endEncoding];

    [commandBuffer addCompletedHandler:^(id<MTLCommandBuffer> finished) {
        BOOL copied = finished.status == MTLCommandBufferStatusCompleted;
        dispatch_async(self->_queue, ^{
            @autoreleasepool {
                BOOL appended = copied && [self append:pixelBuffer at:timestampNs];
                CFRelease(wrapper);
                CVPixelBufferRelease(pixelBuffer);
                [self frameEndedAsDropped:!appended];
            }
        });
    }];
}

/// Queue only. The GPU has finished writing the buffer.
- (BOOL)append:(CVPixelBufferRef)pixelBuffer at:(int64_t)timestampNs {
    if (_finishStarted || _writer.status != AVAssetWriterStatusWriting) return NO;
    if (timestampNs <= _lastTimestampNs || !_input.readyForMoreMediaData) return NO;

    // Same tags as the output, so only the RGB to YCbCr matrix is applied.
    CVBufferSetAttachment(pixelBuffer, kCVImageBufferColorPrimariesKey, kCVImageBufferColorPrimaries_ITU_R_709_2, kCVAttachmentMode_ShouldPropagate);
    CVBufferSetAttachment(pixelBuffer, kCVImageBufferTransferFunctionKey, kCVImageBufferTransferFunction_ITU_R_709_2, kCVAttachmentMode_ShouldPropagate);
    CVBufferSetAttachment(pixelBuffer, kCVImageBufferYCbCrMatrixKey, kCVImageBufferYCbCrMatrix_ITU_R_709_2, kCVAttachmentMode_ShouldPropagate);

    BOOL appended = NO;
    NSString *problem = nil;
    @try {
        appended = [_adaptor appendPixelBuffer:pixelBuffer withPresentationTime:TimeFromNs(timestampNs)];
        if (!appended) problem = [self describe:_writer.error];
    } @catch (NSException *exception) {
        problem = exception.reason ?: exception.name;
    }
    if (!appended) {
        [self failWithCode:SSCRErrorEncodingFailed message:problem];
        return NO;
    }
    _lastTimestampNs = timestampNs;
    std::lock_guard<std::mutex> lock(_mutex);
    _written++;
    return YES;
}

/// Queue only.
- (void)frameEndedAsDropped:(BOOL)dropped {
    BOOL finish;
    {
        std::lock_guard<std::mutex> lock(_mutex);
        _inFlight--;
        if (dropped) _dropped++;
        finish = _state == SSCRStateFinishing && _inFlight == 0;
    }
    if (finish) [self finishAfterLastSound];
}

#pragma mark - Stop

- (void)stopAt:(int64_t)endNs {
    {
        std::lock_guard<std::mutex> lock(_mutex);
        if (_state != SSCRStateStarting && _state != SSCRStateRecording) return;
        _state = SSCRStateFinishing;
        _stopHostNs = HostNow();
    }
    // Runs after a start that is still in progress, because the queue is serial.
    dispatch_async(_queue, ^{
        self->_endNs = endNs;
        BOOL idle;
        {
            std::lock_guard<std::mutex> lock(self->_mutex);
            idle = self->_state == SSCRStateFinishing && self->_inFlight == 0;
        }
        if (idle) [self finishAfterLastSound];
    });
    // Weak, so a finished recording does not keep its buffers alive until the timeout.
    __weak SSCRRecorder *weakSelf = self;
    dispatch_after(dispatch_time(DISPATCH_TIME_NOW, (int64_t)(kStopTimeoutSeconds * NSEC_PER_SEC)), _queue, ^{
        [weakSelf finishFile];
    });
}

/// Queue only. Safe to call more than once.
- (void)finishFile {
    {
        std::lock_guard<std::mutex> lock(_mutex);
        if (_state != SSCRStateFinishing || _finishStarted) return;
        _finishStarted = YES;
    }
    if (_lastTimestampNs < 0) {
        [self failWithCode:SSCRErrorNoFrames message:@"Recording stopped before the first frame was captured."];
        return;
    }
    if (_writer.status != AVAssetWriterStatusWriting) {
        [self failWithCode:SSCRErrorEncodingFailed message:[self describe:_writer.error]];
        return;
    }

    int64_t frameNs = kNsPerSecond / _config.frameRate;
    int64_t endNs = _endNs > _lastTimestampNs ? _endNs : _lastTimestampNs + frameNs;
    [self stopAudio];
    if (_mixer) {
        [self finishAudioAt:endNs];
        if (_writer.status != AVAssetWriterStatusWriting) {
            [self failWithCode:SSCRErrorEncodingFailed message:[self describe:_writer.error]];
            return;
        }
    }
    [_writer endSessionAtSourceTime:TimeFromNs(endNs)];
    [_input markAsFinished];
    [_audioInput markAsFinished];
    [_writer finishWritingWithCompletionHandler:^{
        dispatch_async(self->_queue, ^{
            if (self->_writer.status != AVAssetWriterStatusCompleted) {
                [self failWithCode:SSCRErrorEncodingFailed message:[self describe:self->_writer.error]];
                return;
            }
            BOOL cancelled;
            {
                std::lock_guard<std::mutex> lock(self->_mutex);
                cancelled = self->_state == SSCRStateCancelled;
                if (!cancelled) self->_state = SSCRStateCompleted;
            }
            if (cancelled) [self deleteFile];
            [self endBackgroundTask];
        });
    }];
}

- (void)cancel {
    {
        std::lock_guard<std::mutex> lock(_mutex);
        if (_state == SSCRStateCompleted || _state == SSCRStateFailed || _state == SSCRStateCancelled) return;
        _state = SSCRStateCancelled;
    }
    dispatch_async(_queue, ^{
        // Once finishing has started, its completion handler deletes the file instead.
        if (!self->_finishStarted) [self discardWriter];
        [self endBackgroundTask];
    });
}

/// Queue only.
- (void)failWithCode:(SSCRErrorCode)code message:(NSString *)message {
    BOOL report;
    {
        std::lock_guard<std::mutex> lock(_mutex);
        report = _state != SSCRStateCancelled && _state != SSCRStateFailed;
    }
    // Clean up first, so no partial file is left once C# sees the failure.
    [self discardWriter];
    if (report) {
        std::lock_guard<std::mutex> lock(_mutex);
        if (_state != SSCRStateCancelled) {
            _errorCode = code;
            _errorMessage = [message copy] ?: @"Unknown error.";
            _state = SSCRStateFailed;
        }
    }
    [self endBackgroundTask];
}

/// Queue only. The path did not exist before this recording, so the file is ours to delete.
- (void)discardWriter {
    [self stopAudio];
    if (!_writer) return;
    if (_writer.status == AVAssetWriterStatusWriting) [_writer cancelWriting];
    [self deleteFile];
}

- (void)deleteFile {
    [[NSFileManager defaultManager] removeItemAtPath:_path error:nil];
}

#pragma mark - iOS background

#if TARGET_OS_IOS
// iOS may take the encoder away in the background, which would lose the whole file.
// Finish it now, inside the extra time iOS grants.
- (void)applicationDidEnterBackground {
    {
        std::lock_guard<std::mutex> lock(_mutex);
        if (_state != SSCRStateStarting && _state != SSCRStateRecording && _state != SSCRStateFinishing) return;
        _inBackground = YES;
    }
    if (_backgroundTask == UIBackgroundTaskInvalid) {
        __weak SSCRRecorder *weakSelf = self;
        _backgroundTask = [UIApplication.sharedApplication beginBackgroundTaskWithName:@"SSCR finish recording"
                                                                     expirationHandler:^{
                                                                         [weakSelf endBackgroundTaskOnMain];
                                                                     }];
    }
    NSLog(@"[CameraRecorder] App entered the background. Finishing the recording.");
    [self stopAt:-1];
}

- (void)endBackgroundTaskOnMain {
    if (_backgroundTask == UIBackgroundTaskInvalid) return;
    [UIApplication.sharedApplication endBackgroundTask:_backgroundTask];
    _backgroundTask = UIBackgroundTaskInvalid;
}
#endif

- (void)endBackgroundTask {
#if TARGET_OS_IOS
    dispatch_async(dispatch_get_main_queue(), ^{
        [self endBackgroundTaskOnMain];
    });
#endif
}

#pragma mark - Status

- (SSCRStatus)status {
    std::lock_guard<std::mutex> lock(_mutex);
    return (SSCRStatus){_state, _errorCode, _codec, _written, _dropped, _audioWritten, _audioLost, _audioSilent};
}

- (NSString *)errorMessage {
    std::lock_guard<std::mutex> lock(_mutex);
    return _errorMessage;
}

- (NSString *)describe:(NSError *)error {
    if (!error) return @"AVAssetWriter reported no details.";
    NSError *cause = error.userInfo[NSUnderlyingErrorKey];
    NSString *text = [NSString stringWithFormat:@"%@ (%@ %ld)", error.localizedDescription, error.domain, (long)error.code];
    return cause ? [text stringByAppendingFormat:@", caused by %@ %ld", cause.domain, (long)cause.code] : text;
}

@end

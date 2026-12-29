// GENERATED COPY of Native/Apple/SSCRMicrophone.mm. Do not edit.
// Edit only in Native/Apple, then run build_apple.sh.
#import "SSCRMicrophone.h"

#import <TargetConditionals.h>
#if TARGET_OS_OSX

#import <AVFoundation/AVFoundation.h>

#include <vector>

#if !__has_feature(objc_arc)
#error SSCRMicrophone.mm must be compiled with -fobjc-arc
#endif

namespace {

const int64_t kRetryNs = NSEC_PER_SEC;

}  // namespace

@interface SSCRMicrophone () <AVCaptureAudioDataOutputSampleBufferDelegate>
/// Set on the control queue and read on the sample queue, so it is atomic.
@property(atomic, strong) AVCaptureSession *session;
@end

@implementation SSCRMicrophone {
    std::shared_ptr<SSCRAudioRing> _ring;
    dispatch_queue_t _control;  // opening a microphone blocks, so it has its own queue
    dispatch_queue_t _samples;

    // Used only on _control.
    void (^_onProblem)(NSString *);
    AVCaptureDevice *_device;
    BOOL _stopped;

    // Used only on _samples.
    std::vector<float> _copy;
}

+ (SSCRPermission)permission {
    // Without this text macOS ends the app as soon as it asks for the microphone.
    if (![NSBundle.mainBundle objectForInfoDictionaryKey:@"NSMicrophoneUsageDescription"]) return SSCRPermissionNotDeclared;
    switch ([AVCaptureDevice authorizationStatusForMediaType:AVMediaTypeAudio]) {
        case AVAuthorizationStatusNotDetermined: return SSCRPermissionNotAsked;
        case AVAuthorizationStatusAuthorized: return SSCRPermissionGranted;
        default: return SSCRPermissionDenied;
    }
}

+ (void)requestPermission {
    if ([self permission] != SSCRPermissionNotAsked) return;
    [AVCaptureDevice requestAccessForMediaType:AVMediaTypeAudio completionHandler:^(BOOL) {}];
}

- (instancetype)initWithRing:(std::shared_ptr<SSCRAudioRing>)ring onProblem:(void (^)(NSString *))onProblem {
    self = [super init];
    if (self) {
        _ring = std::move(ring);
        _onProblem = [onProblem copy];
        dispatch_queue_attr_t priority = dispatch_queue_attr_make_with_qos_class(DISPATCH_QUEUE_SERIAL, QOS_CLASS_USER_INITIATED, 0);
        _control = dispatch_queue_create("com.sunshine.camerarecorder.microphone", priority);
        _samples = dispatch_queue_create("com.sunshine.camerarecorder.microphone.samples", priority);
    }
    return self;
}

- (void)dealloc {
    [NSNotificationCenter.defaultCenter removeObserver:self];
}

- (void)start {
    dispatch_async(_control, ^{
        if (self->_stopped) return;
        NSString *problem = [self open];
        if (problem) self->_onProblem(problem);
        self->_onProblem = nil;
    });
}

- (void)stop {
    dispatch_async(_control, ^{
        self->_stopped = YES;
        self->_onProblem = nil;
        [self close];
    });
}

/// Control queue. Returns nil on success, otherwise a description of the problem.
- (NSString *)open {
    _device = [AVCaptureDevice defaultDeviceWithMediaType:AVMediaTypeAudio];
    if (!_device) return @"No microphone is connected.";

    NSError *error = nil;
    AVCaptureDeviceInput *input = [AVCaptureDeviceInput deviceInputWithDevice:_device error:&error];
    if (!input) return error.localizedDescription ?: @"The microphone could not be opened.";

    AVCaptureAudioDataOutput *output = [[AVCaptureAudioDataOutput alloc] init];
    output.audioSettings = @{
        AVFormatIDKey : @(kAudioFormatLinearPCM),
        AVNumberOfChannelsKey : @1,
        AVLinearPCMBitDepthKey : @32,
        AVLinearPCMIsFloatKey : @YES,
        AVLinearPCMIsBigEndianKey : @NO,
        AVLinearPCMIsNonInterleaved : @NO,
    };
    [output setSampleBufferDelegate:self queue:_samples];

    AVCaptureSession *session = [[AVCaptureSession alloc] init];
    if (![session canAddInput:input] || ![session canAddOutput:output]) return @"The microphone cannot be recorded.";
    [session addInput:input];
    [session addOutput:output];

    NSNotificationCenter *center = NSNotificationCenter.defaultCenter;
    [center addObserver:self selector:@selector(deviceLost:) name:AVCaptureDeviceWasDisconnectedNotification object:_device];
    [center addObserver:self selector:@selector(deviceLost:) name:AVCaptureSessionRuntimeErrorNotification object:session];
    self.session = session;
    [session startRunning];
    return nil;
}

/// Control queue.
- (void)close {
    [NSNotificationCenter.defaultCenter removeObserver:self];
    [self.session stopRunning];
    self.session = nil;
    _device = nil;
}

/// Any thread. The recording goes on, with silence until a microphone works again.
- (void)deviceLost:(NSNotification *)notification {
    NSLog(@"[CameraRecorder] The microphone was lost (%@). Looking for another one.", notification.name);
    dispatch_async(_control, ^{
        [self reopen];
    });
}

/// Control queue.
- (void)reopen {
    if (_stopped) return;
    [self close];
    if (![self open]) return;
    __weak SSCRMicrophone *weakSelf = self;
    dispatch_after(dispatch_time(DISPATCH_TIME_NOW, kRetryNs), _control, ^{
        [weakSelf reopen];
    });
}

- (void)captureOutput:(AVCaptureOutput *)output
    didOutputSampleBuffer:(CMSampleBufferRef)buffer
           fromConnection:(AVCaptureConnection *)connection {
    const AudioStreamBasicDescription *format =
        CMAudioFormatDescriptionGetStreamBasicDescription(CMSampleBufferGetFormatDescription(buffer));
    CMBlockBufferRef data = CMSampleBufferGetDataBuffer(buffer);
    int frames = (int)CMSampleBufferGetNumSamples(buffer);
    if (!format || !data || frames <= 0) return;

    int channels = (int)format->mChannelsPerFrame;
    _copy.resize((size_t)frames * channels);
    size_t bytes = _copy.size() * sizeof(float);
    if (CMBlockBufferGetDataLength(data) != bytes || CMBlockBufferCopyDataBytes(data, 0, bytes, _copy.data()) != noErr) return;

    // The session may run on the microphone's clock. The recording runs on the host's.
    CMClockRef clock = [self clockOf:self.session];
    if (!clock) return;
    CMTime time = CMSyncConvertTime(CMSampleBufferGetPresentationTimeStamp(buffer), clock, CMClockGetHostTimeClock());
    int64_t heardNs = CMTimeConvertScale(time, NSEC_PER_SEC, kCMTimeRoundingMethod_Default).value;
    _ring->Write(_copy.data(), frames, channels, (int)format->mSampleRate, heardNs);
}

- (CMClockRef)clockOf:(AVCaptureSession *)session {
    if (@available(macOS 12.3, *)) return session.synchronizationClock;
#pragma clang diagnostic push
#pragma clang diagnostic ignored "-Wdeprecated-declarations"
    return session.masterClock;
#pragma clang diagnostic pop
}

@end

#endif

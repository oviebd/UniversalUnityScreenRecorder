// GENERATED COPY of Native/Apple/SSCRMicrophone.mm. Do not edit.
// Edit only in Native/Apple, then run build_apple.sh.
#import "SSCRMicrophone.h"

#import <AVFoundation/AVFoundation.h>
#import <TargetConditionals.h>

#include <mutex>
#include <vector>

#if !__has_feature(objc_arc)
#error SSCRMicrophone.mm must be compiled with -fobjc-arc
#endif

namespace {

const int64_t kRetryNs = NSEC_PER_SEC;

#if TARGET_OS_IOS
// The app has one audio session, but may have several recorders. The first one that needs the
// microphone changes the session and the last one restores it.
std::mutex g_sessionMutex;
int g_sessionUsers = 0;
NSString *g_savedCategory;
NSString *g_savedMode;
AVAudioSessionCategoryOptions g_savedOptions;

/// Returns nil on success, otherwise a description of the problem.
NSString *BorrowAudioSession() {
    std::lock_guard<std::mutex> lock(g_sessionMutex);
    AVAudioSession *audio = AVAudioSession.sharedInstance;
    if (g_sessionUsers == 0) {
        g_savedCategory = audio.category;
        g_savedMode = audio.mode;
        g_savedOptions = audio.categoryOptions;
    }
    if (![audio.category isEqualToString:AVAudioSessionCategoryPlayAndRecord]) {
        // Without these options the game would play from the earpiece, and Bluetooth headphones would
        // fall silent. A2DP keeps their full quality, and the phone's own microphone is used.
        AVAudioSessionCategoryOptions options = AVAudioSessionCategoryOptionDefaultToSpeaker | AVAudioSessionCategoryOptionAllowBluetoothA2DP;
        // Ambient lets the user's music play on, so this must too.
        if ([audio.category isEqualToString:AVAudioSessionCategoryAmbient] || (audio.categoryOptions & AVAudioSessionCategoryOptionMixWithOthers))
            options |= AVAudioSessionCategoryOptionMixWithOthers;
        NSError *error = nil;
        if (![audio setCategory:AVAudioSessionCategoryPlayAndRecord mode:AVAudioSessionModeDefault options:options error:&error] ||
            ![audio setActive:YES error:&error]) {
            if (g_sessionUsers == 0) [audio setCategory:g_savedCategory mode:g_savedMode options:g_savedOptions error:nil];
            return error.localizedDescription ?: @"The audio session does not allow recording.";
        }
    }
    g_sessionUsers++;
    return nil;
}

void ReturnAudioSession() {
    std::lock_guard<std::mutex> lock(g_sessionMutex);
    if (--g_sessionUsers > 0) return;
    NSError *error = nil;
    if (![AVAudioSession.sharedInstance setCategory:g_savedCategory mode:g_savedMode options:g_savedOptions error:&error])
        NSLog(@"[CameraRecorder] The audio session could not be restored: %@", error.localizedDescription);
}
#endif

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
#if TARGET_OS_IOS
    BOOL _borrowed;
#endif

    // Used only on _samples.
    std::vector<float> _copy;
}

+ (SSCRPermission)permission {
    // Without this text the system ends the app as soon as it asks for the microphone.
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
        NSString *problem = nil;
#if TARGET_OS_IOS
        problem = BorrowAudioSession();
        self->_borrowed = problem == nil;
#endif
        if (!problem) problem = [self open];
        if (problem) self->_onProblem(problem);
        self->_onProblem = nil;
    });
}

- (void)stop {
    dispatch_async(_control, ^{
        self->_stopped = YES;
        self->_onProblem = nil;
        [self close];
#if TARGET_OS_IOS
        if (self->_borrowed) ReturnAudioSession();
        self->_borrowed = NO;
#endif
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
#if TARGET_OS_OSX  // iOS always delivers 16-bit numbers
    output.audioSettings = @{
        AVFormatIDKey : @(kAudioFormatLinearPCM),
        AVNumberOfChannelsKey : @1,
        AVLinearPCMBitDepthKey : @32,
        AVLinearPCMIsFloatKey : @YES,
        AVLinearPCMIsBigEndianKey : @NO,
        AVLinearPCMIsNonInterleaved : @NO,
    };
#endif
    [output setSampleBufferDelegate:self queue:_samples];

    AVCaptureSession *session = [[AVCaptureSession alloc] init];
#if TARGET_OS_IOS
    session.automaticallyConfiguresApplicationAudioSession = NO;  // BorrowAudioSession did it
#endif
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
    size_t count = (size_t)frames * channels;
    _copy.resize(count);
    // 16-bit numbers go into the second half of the buffer and are widened from the front.
    BOOL isFloat = (format->mFormatFlags & kAudioFormatFlagIsFloat) && format->mBitsPerChannel == 32;
    BOOL isInt16 = (format->mFormatFlags & kAudioFormatFlagIsSignedInteger) && format->mBitsPerChannel == 16;
    if (!isFloat && !isInt16) {
        static dispatch_once_t once;
        dispatch_once(&once, ^{
            NSLog(@"[CameraRecorder] The microphone has an unknown sample format and stays silent.");
        });
        return;
    }
    size_t bytes = count * (isFloat ? sizeof(float) : sizeof(int16_t));
    char *target = (char *)_copy.data() + count * sizeof(float) - bytes;
    if (CMBlockBufferGetDataLength(data) != bytes || CMBlockBufferCopyDataBytes(data, 0, bytes, target) != noErr) return;
    if (isInt16) {
        for (size_t i = 0; i < count; i++) {
            int16_t value;
            memcpy(&value, target + i * sizeof(value), sizeof(value));
            _copy[i] = value / 32768.0f;
        }
    }

    // The session may run on the microphone's clock. The recording runs on the host's.
    CMClockRef clock = [self clockOf:self.session];
    if (!clock) return;
    CMTime time = CMSyncConvertTime(CMSampleBufferGetPresentationTimeStamp(buffer), clock, CMClockGetHostTimeClock());
    int64_t heardNs = CMTimeConvertScale(time, NSEC_PER_SEC, kCMTimeRoundingMethod_Default).value;
    _ring->Write(_copy.data(), frames, channels, (int)format->mSampleRate, heardNs);
}

- (CMClockRef)clockOf:(AVCaptureSession *)session {
    if (@available(macOS 12.3, iOS 15.4, *)) return session.synchronizationClock;
#pragma clang diagnostic push
#pragma clang diagnostic ignored "-Wdeprecated-declarations"
    return session.masterClock;
#pragma clang diagnostic pop
}

@end

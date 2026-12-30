// GENERATED COPY of Native/Apple/SSCRMicrophone.h. Do not edit.
// Edit only in Native/Apple, then run build_apple.sh.
#pragma once

#import <Foundation/Foundation.h>

#include <memory>

#include "SSCRApi.h"
#include "SSCRAudioRing.h"

/// Records the system's default microphone into a ring, with the time at which each block was really
/// heard. Uses AVCaptureSession, so it does not depend on Unity's audio or its main thread.
@interface SSCRMicrophone : NSObject

+ (SSCRPermission)permission;

/// Shows the system's question if the user has not answered it before. Watch `permission`.
+ (void)requestPermission;

/// `onProblem` is called on a private queue when the microphone cannot be opened at the start.
- (instancetype)initWithRing:(std::shared_ptr<SSCRAudioRing>)ring onProblem:(void (^)(NSString *reason))onProblem;
- (instancetype)init NS_UNAVAILABLE;

/// Both return at once. A microphone that is unplugged is replaced by the new default one.
/// On iOS the app's audio session allows recording between the two calls.
- (void)start;
- (void)stop;

@end

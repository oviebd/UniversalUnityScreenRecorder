// GENERATED COPY of Native/Apple/SSCRGallery.h. Do not edit.
// Edit only in Native/Apple, then run build_apple.sh.
#pragma once

#import <Foundation/Foundation.h>

#include "SSCRApi.h"

/// Copies videos to where the user looks for them: the Movies folder on macOS, Photos on iOS.
@interface SSCRGallery : NSObject

/// Copies in the background and never replaces a file. `folder` may be empty or contain subfolders.
/// iOS ignores it, because albums need access to all photos, and asks for permission the first time.
/// `onDone` is called on another thread with the new path (iOS: the identifier in Photos), or with
/// the reason for the error.
+ (void)savePath:(NSString *)path folder:(NSString *)folder onDone:(void (^)(SSCRErrorCode error, NSString *text))onDone;

@end

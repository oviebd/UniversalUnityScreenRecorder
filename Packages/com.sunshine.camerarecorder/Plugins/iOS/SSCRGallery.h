// GENERATED COPY of Native/Apple/SSCRGallery.h. Do not edit.
// Edit only in Native/Apple, then run build_apple.sh.
#pragma once

#import <Foundation/Foundation.h>

#include "SSCRApi.h"

/// Copies videos to where the user looks for them: the Movies folder. Only for macOS so far.
@interface SSCRGallery : NSObject

/// Copies in the background and never replaces a file. `folder` may be empty or contain subfolders.
/// `onDone` is called on another thread with the new path, or with the reason for the error.
+ (void)savePath:(NSString *)path folder:(NSString *)folder onDone:(void (^)(SSCRErrorCode error, NSString *text))onDone;

@end

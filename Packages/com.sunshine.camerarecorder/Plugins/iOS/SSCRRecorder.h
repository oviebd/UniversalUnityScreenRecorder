// GENERATED COPY of Native/Apple/SSCRRecorder.h. Do not edit.
// Shared by iOS and macOS. Edit only in Native/Apple, then run build_apple.sh.
#pragma once

#import <CoreVideo/CoreVideo.h>
#import <Foundation/Foundation.h>
#import <Metal/Metal.h>

#include <memory>

#include "SSCRApi.h"

class SSCRAudioRing;

/// One recording. Frames are reserved on the main thread, copied on Unity's render thread and
/// appended on a private serial queue. No method blocks on the GPU or the encoder.
@interface SSCRRecorder : NSObject

- (instancetype)initWithConfig:(SSCRConfig)config
                          path:(NSString *)path
                       texture:(id<MTLTexture>)texture;
- (instancetype)init NS_UNAVAILABLE;

/// Opens the encoder on the private queue. Watch `status` for the result.
- (void)start;

/// Reserves one of a few in-flight frames. An accepted frame must be passed to encodeFrame or
/// abortFrame exactly once.
- (SSCRFrameRequest)beginFrame;
- (void)abortFrame;

/// Render thread. Adds the texture copy to Unity's command buffer, which must not be committed yet.
- (void)encodeFrameAt:(int64_t)timestampNs commandBuffer:(id<MTLCommandBuffer>)commandBuffer;

/// Where the audio thread puts the game's sound. Null when it is not recorded.
- (std::shared_ptr<SSCRAudioRing>)gameRing;

/// From now on, recorded time starts at this value and runs or stands still.
- (void)setClock:(int64_t)elapsedNs running:(BOOL)running;

/// Finishes the file once in-flight frames have arrived. A negative time means "after the last frame".
- (void)stopAt:(int64_t)endNs;

/// Stops without keeping the file. Does nothing when the file is already complete.
- (void)cancel;

- (SSCRStatus)status;
- (NSString *)errorMessage;

@end

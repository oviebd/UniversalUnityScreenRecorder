// GENERATED COPY of Native/Apple/SSCRGallery.mm. Do not edit.
// Edit only in Native/Apple, then run build_apple.sh.
#import "SSCRGallery.h"

#if TARGET_OS_OSX

#if !__has_feature(objc_arc)
#error SSCRGallery.mm must be compiled with -fobjc-arc
#endif

@implementation SSCRGallery

+ (void)savePath:(NSString *)path folder:(NSString *)folder onDone:(void (^)(SSCRErrorCode, NSString *))onDone {
    dispatch_async(dispatch_get_global_queue(QOS_CLASS_UTILITY, 0), ^{
        @autoreleasepool {
            NSError *error = nil;
            NSString *copy = [self copyPath:path folder:folder error:&error];
            if (copy) {
                onDone(SSCRErrorNone, copy);
                return;
            }
            BOOL refused = [error.domain isEqualToString:NSCocoaErrorDomain] &&
                           (error.code == NSFileWriteNoPermissionError || error.code == NSFileReadNoPermissionError);
            onDone(refused ? SSCRErrorGalleryPermissionDenied : SSCRErrorSaveToGalleryFailed,
                   error.localizedDescription ?: @"Unknown error.");
        }
    });
}

+ (NSString *)copyPath:(NSString *)path folder:(NSString *)folder error:(NSError **)error {
    NSFileManager *files = [[NSFileManager alloc] init];
    NSURL *movies = [files URLForDirectory:NSMoviesDirectory inDomain:NSUserDomainMask appropriateForURL:nil create:YES error:error];
    if (!movies) return nil;
    NSString *target = [movies.path stringByAppendingPathComponent:folder];
    if (![files createDirectoryAtPath:target withIntermediateDirectories:YES attributes:nil error:error]) return nil;

    // Hidden until it is complete, so nobody opens half a video.
    NSString *partial = [target stringByAppendingPathComponent:[NSString stringWithFormat:@".%@.partial", NSUUID.UUID.UUIDString]];
    NSString *name = path.lastPathComponent.stringByDeletingPathExtension;
    NSString *result = nil;
    if ([files copyItemAtPath:path toPath:partial error:error]) {
        for (int i = 0; !result; i++) {
            NSString *file = i == 0 ? name : [NSString stringWithFormat:@"%@ (%d)", name, i];
            NSString *candidate = [target stringByAppendingPathComponent:[file stringByAppendingPathExtension:path.pathExtension]];
            NSError *problem = nil;
            if ([files moveItemAtPath:partial toPath:candidate error:&problem]) {
                result = candidate;
            } else if (problem.code != NSFileWriteFileExistsError) {
                if (error) *error = problem;
                break;
            }
        }
    }
    if (!result) [files removeItemAtPath:partial error:nil];
    return result;
}

@end

#endif

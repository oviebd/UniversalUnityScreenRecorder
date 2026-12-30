// GENERATED COPY of Native/Apple/SSCRGallery.mm. Do not edit.
// Edit only in Native/Apple, then run build_apple.sh.
#import "SSCRGallery.h"

#import <TargetConditionals.h>
#if TARGET_OS_IOS
#import <Photos/Photos.h>
#endif

#if !__has_feature(objc_arc)
#error SSCRGallery.mm must be compiled with -fobjc-arc
#endif

@implementation SSCRGallery

#if TARGET_OS_OSX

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

#else

+ (void)savePath:(NSString *)path folder:(NSString *)folder onDone:(void (^)(SSCRErrorCode, NSString *))onDone {
    // Without this text iOS ends the app as soon as it asks for permission.
    if (![NSBundle.mainBundle objectForInfoDictionaryKey:@"NSPhotoLibraryAddUsageDescription"]) {
        onDone(SSCRErrorGalleryPermissionDenied, @"Info.plist has no NSPhotoLibraryAddUsageDescription.");
        return;
    }
    [PHPhotoLibrary requestAuthorizationForAccessLevel:PHAccessLevelAddOnly
                                               handler:^(PHAuthorizationStatus status) {
                                                   if (status == PHAuthorizationStatusAuthorized || status == PHAuthorizationStatusLimited)
                                                       [self addPath:path onDone:onDone];
                                                   else
                                                       onDone(SSCRErrorGalleryPermissionDenied,
                                                              @"The user did not allow adding to Photos. It can be changed in the Settings app.");
                                               }];
}

+ (void)addPath:(NSString *)path onDone:(void (^)(SSCRErrorCode, NSString *))onDone {
    __block NSString *identifier = nil;
    [PHPhotoLibrary.sharedPhotoLibrary
        performChanges:^{
            PHAssetResourceCreationOptions *options = [[PHAssetResourceCreationOptions alloc] init];
            options.originalFilename = path.lastPathComponent;
            PHAssetCreationRequest *request = [PHAssetCreationRequest creationRequestForAsset];
            [request addResourceWithType:PHAssetResourceTypeVideo fileURL:[NSURL fileURLWithPath:path] options:options];
            identifier = request.placeholderForCreatedAsset.localIdentifier;
        }
        completionHandler:^(BOOL success, NSError *error) {
            if (success) onDone(SSCRErrorNone, identifier ?: @"");
            else onDone(SSCRErrorSaveToGalleryFailed, error.localizedDescription ?: @"Unknown error.");
        }];
}

#endif

@end

#import <AVFoundation/AVFoundation.h>
#import <Foundation/Foundation.h>
#include <stdatomic.h>

// Values 0..3 are Apple's AVAuthorizationStatus. The remaining values are
// shared with MicrophoneAccess.cs. A query never requests access or starts I/O.
enum { Waiting = 4, MissingPurpose = 5, Unavailable = 6 };
enum { Idle, InFlight, Answered };
static atomic_int requestState = Idle;

static int microphoneAccess(Class captureDevice, NSString *purpose, int request) {
    AVAuthorizationStatus status = [captureDevice authorizationStatusForMediaType:AVMediaTypeAudio];
    if (status != AVAuthorizationStatusNotDetermined) return (int)status;
    if (!purpose.length) return MissingPurpose;
    int previous = atomic_load(&requestState);
    if (previous == Answered) {
        // The completion and a simultaneous query can see different snapshots.
        status = [captureDevice authorizationStatusForMediaType:AVMediaTypeAudio];
        return status == AVAuthorizationStatusNotDetermined ? Unavailable : (int)status;
    }
    if (previous == InFlight) return Waiting;
    if (!request) return (int)status;
    int idle = Idle;
    if (atomic_compare_exchange_strong(&requestState, &idle, InFlight)) {
        [captureDevice requestAccessForMediaType:AVMediaTypeAudio completionHandler:^(BOOL granted) {
            atomic_store(&requestState, Answered);
        }];
    }
    return Waiting;
}

__attribute__((visibility("default"))) int MAVoiceMicrophoneAccess(int request) {
    @autoreleasepool {
        NSString *purpose = [NSBundle.mainBundle objectForInfoDictionaryKey:@"NSMicrophoneUsageDescription"];
        return microphoneAccess(AVCaptureDevice.class, purpose, request);
    }
}

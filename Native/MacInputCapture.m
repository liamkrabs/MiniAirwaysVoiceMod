#import <AVFoundation/AVFoundation.h>
#import <CoreMedia/CoreMedia.h>
#include <os/lock.h>
#include <stdatomic.h>

enum { CaptureRate = 16000, CaptureCapacity = CaptureRate * 16 };

@interface MAVoiceInput : NSObject<AVCaptureAudioDataOutputSampleBufferDelegate> {
@public
    AVCaptureSession *session;
    AVCaptureDevice *device;
    os_unfair_lock lock;
    atomic_bool closing, started, failed;
    int64_t written;
    float ring[CaptureCapacity];
}
@end

@implementation MAVoiceInput
- (void)captureOutput:(AVCaptureOutput *)output didOutputSampleBuffer:(CMSampleBufferRef)buffer
       fromConnection:(AVCaptureConnection *)connection {
    if (atomic_load(&closing) || atomic_load(&failed)) return;
    const AudioStreamBasicDescription *format = CMAudioFormatDescriptionGetStreamBasicDescription(CMSampleBufferGetFormatDescription(buffer));
    CMItemCount frames = CMSampleBufferGetNumSamples(buffer);
    if (frames <= 0) return;
    if (!format || format->mFormatID != kAudioFormatLinearPCM || !(format->mFormatFlags & kAudioFormatFlagIsFloat) ||
        format->mChannelsPerFrame != 1 || format->mBytesPerFrame != sizeof(float) ||
        format->mSampleRate != CaptureRate || frames > CaptureCapacity) {
        atomic_store(&failed, true);
        return;
    }

    os_unfair_lock_lock(&lock);
    int offset = (int)(written % CaptureCapacity);
    int first = MIN((int)frames, CaptureCapacity - offset);
    AudioBufferList list = { 1, {{ 1, first * sizeof(float), ring + offset }} };
    OSStatus err = CMSampleBufferCopyPCMDataIntoAudioBufferList(buffer, 0, first, &list);
    if (!err && frames > first) {
        int remaining = (int)frames - first;
        list.mBuffers[0] = (AudioBuffer){ 1, remaining * sizeof(float), ring };
        err = CMSampleBufferCopyPCMDataIntoAudioBufferList(buffer, first, remaining, &list);
    }
    if (!err) written += frames;
    else atomic_store(&failed, true);
    os_unfair_lock_unlock(&lock);
}
@end

static dispatch_queue_t sessionQueue(void) {
    static dispatch_queue_t queue;
    static dispatch_once_t once;
    dispatch_once(&once, ^{ queue = dispatch_queue_create("com.miniairways.voice.session", DISPATCH_QUEUE_SERIAL); });
    return queue;
}

__attribute__((visibility("default"))) void *MAVoiceInputOpen(const char *name) {
    @autoreleasepool {
        if ([AVCaptureDevice authorizationStatusForMediaType:AVMediaTypeAudio] != AVAuthorizationStatusAuthorized) return NULL;
        AVCaptureDevice *device = nil;
        if (!name || !*name) device = [AVCaptureDevice defaultDeviceWithMediaType:AVMediaTypeAudio];
        else {
            NSString *expected = [NSString stringWithUTF8String:name];
            // Use the same enumeration for external and built-in microphones on older Macs.
#pragma clang diagnostic push
#pragma clang diagnostic ignored "-Wdeprecated-declarations"
            for (AVCaptureDevice *candidate in [AVCaptureDevice devicesWithMediaType:AVMediaTypeAudio]) {
#pragma clang diagnostic pop
                if (![candidate.localizedName isEqualToString:expected]) continue;
                if (device) return NULL;
                device = candidate;
            }
        }
        if (!device.connected) return NULL;
        AVCaptureDeviceInput *source = [AVCaptureDeviceInput deviceInputWithDevice:device error:NULL];
        if (!source) return NULL;

        MAVoiceInput *input = [MAVoiceInput new];
        input->device = device;
        input->session = [AVCaptureSession new];
        input->lock = OS_UNFAIR_LOCK_INIT;
        atomic_init(&input->closing, false);
        atomic_init(&input->started, false);
        atomic_init(&input->failed, false);
        AVCaptureAudioDataOutput *output = [AVCaptureAudioDataOutput new];
        output.audioSettings = @{
            AVFormatIDKey: @(kAudioFormatLinearPCM), AVSampleRateKey: @(CaptureRate),
            AVNumberOfChannelsKey: @1, AVLinearPCMBitDepthKey: @32,
            AVLinearPCMIsFloatKey: @YES, AVLinearPCMIsBigEndianKey: @NO,
            AVLinearPCMIsNonInterleaved: @NO
        };
        if (![input->session canAddInput:source] || ![input->session canAddOutput:output]) return NULL;
        [input->session addInput:source];
        [input->session addOutput:output];
        dispatch_queue_t callback = dispatch_queue_create("com.miniairways.voice.samples", DISPATCH_QUEUE_SERIAL);
        [output setSampleBufferDelegate:input queue:callback];
        dispatch_async(sessionQueue(), ^{
            if (!atomic_load(&input->closing)) [input->session startRunning];
            atomic_store(&input->started, true);
        });
        return (__bridge_retained void *)input;
    }
}

__attribute__((visibility("default"))) int MAVoiceInputIsOpen(void *handle) {
    MAVoiceInput *input = (__bridge MAVoiceInput *)handle;
    return !atomic_load(&input->closing) && !atomic_load(&input->failed) && input->device.connected &&
        (!atomic_load(&input->started) || input->session.running);
}

__attribute__((visibility("default"))) int64_t MAVoiceInputPosition(void *handle) {
    MAVoiceInput *input = (__bridge MAVoiceInput *)handle;
    os_unfair_lock_lock(&input->lock);
    int64_t position = input->written;
    os_unfair_lock_unlock(&input->lock);
    return position;
}

__attribute__((visibility("default"))) int MAVoiceInputRead(void *handle, int64_t start, float *out, int count) {
    MAVoiceInput *input = (__bridge MAVoiceInput *)handle;
    os_unfair_lock_lock(&input->lock);
    bool available = !atomic_load(&input->failed) && start >= 0 && count >= 0 && start <= input->written &&
        count <= input->written - start && input->written - start <= CaptureCapacity;
    if (available) {
        int offset = (int)(start % CaptureCapacity);
        int first = MIN(count, CaptureCapacity - offset);
        memcpy(out, input->ring + offset, first * sizeof(float));
        if (count > first) memcpy(out + first, input->ring, (count - first) * sizeof(float));
    }
    os_unfair_lock_unlock(&input->lock);
    return available;
}

__attribute__((visibility("default"))) void MAVoiceInputClose(void *handle) {
    MAVoiceInput *input = (__bridge_transfer MAVoiceInput *)handle;
    atomic_store(&input->closing, true);
    dispatch_async(sessionQueue(), ^{ [input->session stopRunning]; });
}

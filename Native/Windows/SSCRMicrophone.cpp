#include "SSCRMicrophone.h"

#include <windows.h>

#include <audioclient.h>
#include <endpointvolume.h>
#include <functiondiscoverykeys_devpkey.h>
#include <mmdeviceapi.h>
#include <mmreg.h>

#include <algorithm>
#include <cmath>
#include <vector>

#include "SSCRCom.h"
#include "SSCRRecorder.h"
#include "SSCRText.h"

namespace {

const REFERENCE_TIME kBufferTime = 2000000;  // 200 ms, in units of 100 ns
const DWORD kPollMs = 10;
const int kRetryMs = 1000;

struct Device {
    SSCRCom<IAudioClient> client;
    SSCRCom<IAudioCaptureClient> capture;
    int channels = 0;
    int rate = 0;
};

/// Writes to the log what explains a recording without a voice: another microphone, or a muted one.
void Describe(IMMDevice *device) {
    SSCRCom<IPropertyStore> properties;
    SSCRCom<IAudioEndpointVolume> volume;
    PROPVARIANT name;
    PropVariantInit(&name);
    BOOL muted = FALSE;
    float level = -1;
    if (SUCCEEDED(device->OpenPropertyStore(STGM_READ, properties.Put()))) properties->GetValue(PKEY_Device_FriendlyName, &name);
    if (SUCCEEDED(device->Activate(__uuidof(IAudioEndpointVolume), CLSCTX_ALL, nullptr, volume.PutVoid()))) {
        volume->GetMute(&muted);
        volume->GetMasterVolumeLevelScalar(&level);
    }
    SSCRLog(SSCRFormat("microphone \"%s\", %s, volume %.0f %%", name.vt == VT_LPWSTR ? SSCRUtf8(name.pwszVal).c_str() : "?",
                       muted ? "muted" : "not muted", level * 100));
    PropVariantClear(&name);
}

HRESULT Open(Device *microphone) {
    SSCRCom<IMMDeviceEnumerator> devices;
    SSCRCom<IMMDevice> device;
    WAVEFORMATEX *own = nullptr;
    HRESULT result = CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL, __uuidof(IMMDeviceEnumerator), devices.PutVoid());
    if (SUCCEEDED(result)) result = devices->GetDefaultAudioEndpoint(eCapture, eConsole, device.Put());
    if (SUCCEEDED(result)) Describe(device.Get());
    if (SUCCEEDED(result)) result = device->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, microphone->client.PutVoid());
    if (SUCCEEDED(result)) result = microphone->client->GetMixFormat(&own);
    if (SUCCEEDED(result)) {
        // The device's own rate is kept, because the timeline converts it. Windows mixes arrays of
        // many microphones down to stereo.
        WAVEFORMATEX format = {};
        format.wFormatTag = WAVE_FORMAT_IEEE_FLOAT;
        format.nChannels = std::min<WORD>(own->nChannels, 2);
        format.nSamplesPerSec = own->nSamplesPerSec;
        format.wBitsPerSample = 32;
        format.nBlockAlign = (WORD)(format.nChannels * sizeof(float));
        format.nAvgBytesPerSec = format.nSamplesPerSec * format.nBlockAlign;
        microphone->channels = format.nChannels;
        microphone->rate = (int)format.nSamplesPerSec;
        CoTaskMemFree(own);
        result = microphone->client->Initialize(AUDCLNT_SHAREMODE_SHARED,
                                                AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY,
                                                kBufferTime, 0, &format, nullptr);
    }
    if (SUCCEEDED(result)) result = microphone->client->GetService(__uuidof(IAudioCaptureClient), microphone->capture.PutVoid());
    if (SUCCEEDED(result)) result = microphone->client->Start();
    return result;
}

/// Moves everything that has arrived into the ring. Fails when the microphone is gone.
HRESULT Read(const Device &microphone, SSCRAudioRing *ring, std::vector<float> *silence, float *loudest) {
    while (true) {
        BYTE *data = nullptr;
        UINT32 frames = 0;
        DWORD flags = 0;
        UINT64 heardAt = 0;  // of the first frame, by the clock of SSCRHostNow, in units of 100 ns
        HRESULT result = microphone.capture->GetBuffer(&data, &frames, &flags, nullptr, &heardAt);
        if (result != S_OK) return result;  // AUDCLNT_S_BUFFER_EMPTY is a success
        int64_t hostNs = (int64_t)heardAt * 100;
        if ((flags & AUDCLNT_BUFFERFLAGS_TIMESTAMP_ERROR) || !heardAt)
            hostNs = SSCRHostNow() - (int64_t)frames * 1000000000 / microphone.rate;
        const float *samples = reinterpret_cast<const float *>(data);
        if (flags & AUDCLNT_BUFFERFLAGS_SILENT) {
            silence->assign((size_t)frames * (size_t)microphone.channels, 0.0f);
            samples = silence->data();
        }
        for (size_t i = 0; i < (size_t)frames * (size_t)microphone.channels; i++) *loudest = std::max(*loudest, std::fabs(samples[i]));
        ring->Write(samples, (int)frames, microphone.channels, microphone.rate, hostNs);
        result = microphone.capture->ReleaseBuffer(frames);
        if (FAILED(result)) return result;
    }
}

bool IsRefused(HKEY root, const wchar_t *key) {
    wchar_t value[16] = L"";
    DWORD size = sizeof(value);
    return RegGetValueW(root, key, L"Value", RRF_RT_REG_SZ, nullptr, value, &size) == ERROR_SUCCESS && lstrcmpiW(value, L"Deny") == 0;
}

}  // namespace

SSCRPermission SSCRMicrophone::Permission() {
    // The switches on Windows' settings page "Microphone": for the PC, the user and desktop apps.
    // Opening the microphone fails if one is off, so a wrong guess here only changes the message.
    const wchar_t *const all = L"Software\\Microsoft\\Windows\\CurrentVersion\\CapabilityAccessManager\\ConsentStore\\microphone";
    const std::wstring desktop = std::wstring(all) + L"\\NonPackaged";
    const bool refused = IsRefused(HKEY_LOCAL_MACHINE, all) || IsRefused(HKEY_CURRENT_USER, all) || IsRefused(HKEY_CURRENT_USER, desktop.c_str());
    return refused ? SSCRPermissionDenied : SSCRPermissionGranted;
}

SSCRMicrophone::SSCRMicrophone(std::shared_ptr<SSCRAudioRing> ring, std::function<void(SSCRErrorCode, const std::string &)> onProblem)
    : _ring(std::move(ring)), _onProblem(std::move(onProblem)), _thread([this] { Run(); }) {}

SSCRMicrophone::~SSCRMicrophone() {
    _stopped = true;
    _thread.join();
}

void SSCRMicrophone::Run() {
    CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    std::vector<float> silence;
    bool opened = false;
    while (!_stopped) {
        Device microphone;
        HRESULT result = Open(&microphone);
        if (SUCCEEDED(result)) {
            SSCRLog(SSCRFormat("microphone open, %d Hz, %d channels", microphone.rate, microphone.channels));
            opened = true;
            float loudest = 0;
            while (!_stopped && SUCCEEDED(result)) {
                Sleep(kPollMs);
                result = Read(microphone, _ring.get(), &silence, &loudest);
            }
            microphone.client->Stop();
            SSCRLog(SSCRFormat("microphone closed, loudest sample %.5f of 1", loudest));
            if (FAILED(result)) SSCRLog(SSCRFormat("microphone lost (0x%08lx)", (unsigned long)result));
            continue;
        }
        if (!opened) {
            const bool refused = result == E_ACCESSDENIED;
            _onProblem(refused ? SSCRErrorMicrophonePermissionDenied : SSCRErrorNotSupported,
                       refused ? "Windows' privacy settings do not let desktop apps use the microphone."
                       : result == HRESULT_FROM_WIN32(ERROR_NOT_FOUND)
                           ? "This PC has no microphone."
                           : SSCRFormat("The microphone could not be opened (0x%08lx).", (unsigned long)result));
            break;
        }
        for (int waited = 0; waited < kRetryMs && !_stopped; waited += 50) Sleep(50);
    }
    CoUninitialize();
}

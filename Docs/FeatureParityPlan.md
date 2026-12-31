# Camera Recorder: ফাইনাল প্ল্যান

তারিখ: ২০২৬-১২-৩০। আগের সব প্ল্যানের জায়গায় এটা। ধাপ ০ আর ধাপ ১-এর ১ নম্বর (quality, limit, ফোল্ডার, নাম, event, উদাহরণ scene-এর প্রথম রূপ) ২ নম্বর (prefab, Inspector, মেনু, Record button) আর ৩ নম্বর (microphone, mixer) শেষ।

**লক্ষ্য:** Unity camera রেকর্ড করার প্লাগিন, যেটা Asset Store-এ দেওয়া যায় আর যেকোনো প্রজেক্টে সহজে বসে।
**ক্রম:** ভিত্তি → macOS → iOS → Android → Windows → প্রকাশ। একটা platform শেষ হলে আপনার OK, তারপর পরেরটা।

## ১. ডিজাইন

### একটাই interface

```
উদাহরণ scene, Record button, Gallery
        |  (শুধু public API ব্যবহার করে)
CameraRecorderBehaviour   (prefab, Inspector)
        |
CameraRecorder            (public API, সব নিয়ম এখানে)
        |
IRecorderBackend          (একটাই C# interface)
        |
NativeApi.cs  <-->  SSCRApi.h   (একই C function, চার platform-এ)
        |
Apple / Android / Windows encoder
```

`IRecorderBackend` আর একই নামের C function এখনই আছে। দুই জায়গায় গোছানো দরকার:

| সমস্যা | সমাধান |
| --- | --- |
| Config, status আর error code তিনটা native header-এ আলাদা করে লেখা | একটাই `Native/Shared/SSCRApi.h`, সবাই সেটা include করবে |
| `NativeRecorderBackend.cs`-এ চার platform-এর `#if` মেশানো | মূল ফাইলে সাধারণ কোড, আর platform-এর অংশ `.Apple.cs`, `.Android.cs`, `.Windows.cs`-এ |

নতুন ফিচারও এই একই দরজা দিয়ে যাবে: codec, microphone, gallery-তে সেভ। Android-এর Java অংশ C++-এর পেছনে
থাকবে, তাই C# সব platform-এ একই থাকবে। দুটো নতুন জিনিস:

- `SSCR_GetCapabilities()`: এই ডিভাইসে HEVC, mic, gallery চলে কি না। UI সেই মতো অপশন বন্ধ রাখবে।
- `SSCR_GetApiVersion()`: রেকর্ডের আগে version মেলানো হয়। C# আর native আলাদা version-এর হলে crash না, পরিষ্কার error।

### Public API

আগের কোনো call বদলাবে না। নতুন যোগ হবে:

| কোথায় | কী |
| --- | --- |
| `RecorderSettings` | `FromQuality(...)`, `Codec`, `MaxDurationSeconds`, `FolderName`, `FileName`, `SaveToGallery`, `RecordMicrophone`, `GameVolume`, `MicrophoneVolume` |
| `CameraRecorder` | `StateChanged`, `Completed`, `Failed`, `ElapsedSeconds`, `ActualCodec`, `Capabilities`, `RequestMicrophonePermissionAsync()` |
| `RecorderErrorCode` | mic permission নেই, gallery permission নেই, gallery-তে সেভ হয়নি |
| `CameraRecorderBehaviour` | `StartRecording`, `PauseRecording`, `ResumeRecording`, `StopRecording`, Inspector-এর event |

ব্যবহার দুইভাবে: কোড ছাড়া prefab বসিয়ে, অথবা `new CameraRecorder(settings)` দিয়ে।

### ফোল্ডার

```
Runtime/            CameraRecorder, settings, event
Runtime/Backends/   IRecorderBackend, NativeApi, platform ফাইল
Runtime/Components/ CameraRecorderBehaviour
UI/                 Record button, Gallery (আলাদা asmdef)
Editor/             মেনু, Inspector, permission বসানোর build step
Samples~/Demo/      উদাহরণ scene
Documentation~/     ম্যানুয়াল
```

### কোডের নিয়ম

- এক ফাইলে এক কাজ। Public সব কিছুর XML comment থাকবে।
- `UI` আর উদাহরণ শুধু public API ব্যবহার করবে, যাতে ক্রেতা ওগুলো দেখে শিখতে পারে।
- পুরনো প্লাগিনের কোড কপি হবে না। চেহারা আর ধারণা নেব, কোড নতুন, `SunShine.CameraRecorder` namespace-এ।
- নতুন আর পুরনো Input System, Built-in আর URP, portrait আর landscape সবখানে চলবে।

## ২. ফিচারের নিয়ম

**Quality:** ১০০% মানে আপনার দেওয়া size।

| | Bitrate | FPS | Size | Audio |
| --- | --- | --- | --- | --- |
| Low | 2.6 Mbit/s | 24 | 50% | 96k |
| Medium | 5.2 | 24 | 75% | 128k |
| High | 10.5 | 30 | 100% | 192k |
| VeryHigh | 16.8 | 60 | 100% | 256k (Windows-এ 192k) |

**Duration limit:** রেকর্ড হওয়া সময় ধরে, pause গোনা হয় না। সীমায় পৌঁছালে স্বাভাবিকভাবে থেমে ফাইল দেয়।

**ফাইল:** আগে `persistentDataPath/<Folder>`-এ লেখা হয়। একই নাম থাকলে `Clip_001 (1).mp4`।
`SaveToGallery` চালু থাকলে শেষে কপি যায়। কপি ব্যর্থ হলেও মূল ফাইল থাকে।

| macOS | iOS | Android | Windows |
| --- | --- | --- | --- |
| `~/Movies/<Folder>` | Photos | `Movies/<Folder>` | `Videos/<Folder>` |

**শব্দ:** গেম, mic, দুটোই, বা কোনোটাই না। দুটো হলে `Native/Shared`-এ মিশে এক track হয়।
গেমের শব্দকে ভিডিওর ঘড়ির সাথে মেলানোর কোড আছে; mic-ও আলাদা করে সেটার ভেতর দিয়ে যাবে।

**HEVC:** default H.264। HEVC না চললে H.264 হয়, warning আসে, আর `ActualCodec` আসলটা বলে।

## ৩. ধাপ

### ধাপ ০: ভিত্তি

1. `SSCRApi.h` আর `NativeApi.cs`, নতুন সব field সহ।
2. চার platform-এর binary নতুন interface-এ আবার build। যে ফিচার যেখানে হয়নি, সেখানে "নেই" বলবে।
   এটা একবারে করা জরুরি, না হলে Mac-এর কাজ চলার সময় Android আর Windows ভেঙে যাবে।
3. **শেষ যখন:** আগের সব টেস্ট পাস, Mac-এ আগের মতোই ভিডিও হয়, বাকিগুলো build হয়।

### ধাপ ১: macOS (সবচেয়ে বড়, কারণ সবার C# কোড এখানেই হয়)

1. Quality, limit, ফোল্ডার, নাম, event। সাথে উদাহরণ scene-এর প্রথম রূপ।
2. Prefab, Inspector, মেনু, Record button।
3. Microphone আর mixer। আগে পরীক্ষা: Unity-র `Microphone` নাকি native capture, ১০ মিনিটের রেকর্ডিংয়ে মেপে।
   ফল: native capture (`AVCaptureSession`)। ১০ মিনিটে তার সময়ের হেরফের ০.০৯ ms-এর মধ্যে, Unity-র ১৩ ms পর্যন্ত।
   Unity-রটা প্রতিবার আলাদা দেরি করে (১৮ আর ৩০ ms), আর audio reset হলে চুপচাপ থেমে যায়।
4. **হয়েছে:** HEVC (`Codec`, `ActualCodec`), hardware encoder থাকলে। না থাকলে H.264 আর warning।
   `VideoBitrate` H.264-এর হিসাবে; HEVC তার ৭৫% নেয়। মেপে দেখা: স্বাভাবিক দৃশ্যে ৭৫%-এ মান সমান, ৬০%-এ এক জায়গায় কম।
   সরল দৃশ্যে ফাইল প্রায় একই থাকে, কারণ সেখানে bitrate-এর সীমা লাগেই না।
5. **হয়েছে:** Movies ফোল্ডারে সেভ (`SaveToGallery`, `GalleryPath`, `GalleryError`), তারপর অ্যাপের gallery:
   তালিকা, thumbnail, play/pause, delete (`RecordingGallery` prefab, `CameraRecorder.FindRecordings`)।
   Thumbnail আর player Unity-র `VideoPlayer` দিয়ে, তাই আলাদা native কোড লাগে না। Native interface এখন version 3।
6. **হয়েছে:** ম্যানুয়ালের প্রথম পূর্ণ রূপ (`Documentation~/Manual.md`, PDF: `Tools/build_manual.py`)।
   `ManualTests` ধরিয়ে দেয় public কিছু ম্যানুয়াল থেকে বাদ পড়লে।
7. **হয়েছে (২০২৬-১২-৩০):** নিচের টেস্ট তালিকা Mac-এ পাস (MacBook Pro, Unity 6000.7.1f1)।
   ১০ মিনিটের দুটো রেকর্ডিং একসাথে (H.264; HEVC + mic): dropped frame ০, শব্দের সরে যাওয়া ২ ms-এর কম, memory স্থির।
   জানা সীমা: শুরুতে encoder খোলা পর্যন্ত প্রথম ছবি স্থির থাকে (প্রথমবার ০.১৫-০.৪২ s, পরে ০.১ s-এর কম)।

### ধাপ ২: iOS

- Encoder কোড Mac-এর সাথে একই। নতুন: Photos-এ সেভ, mic permission, audio session, `Info.plist`-এর লেখা।
- **হয়েছে (২০২৬-১২-৩০):** iPhone 12, iOS 27.2.1-এ HEVC, mic, Photos, background, উদাহরণ scene-এর ৬১টা পরীক্ষা,
  Gamma/Built-in রং, ভুল ব্যবহার, আর mic-সহ ১০ মিনিট (dropped ০, memory ২২২ MB-তে স্থির) পাস।
- জানা সীমা: mic খোলার সময় গেমের শব্দ ০.৪ s থামে। Photos-এ আলাদা album হয় না।
- বাকি: Bluetooth হেডফোন, ফোন কল, permission না দিলে কী হয়, আর পুরনো iOS।

### ধাপ ৩: Android

- HEVC encoder বাছাই আর fallback, `MediaStore`-এ সেভ (API 26-28-এ storage permission), mic permission।
- GLES আর Vulkan দুটোতেই পুরো তালিকা।
- **অবস্থা (৩০ ডিসেম্বর ২০২৬):** code শেষ। S21-এ HEVC, mic, `Movies`-এ কপি, GLES আর Vulkan, mic-সহ ১০ মিনিট (dropped ০) পাস।
- পথে ধরা পড়া দুটো ভুল ঠিক করা: ফোনে ৬০ fps-এর জায়গায় ৪৮ হতো, আর ফাইল চাওয়া bitrate-এর চেয়ে বড় হতো।
- বাকি: API 26-28-এ storage permission (ফোন নেই), Bluetooth, permission না দিলে কী হয়, HEVC মাঝপথে ব্যর্থ হলে H.264।
- Permission রেকর্ড শুরুর আগে; dialog এলে Android অ্যাপ pause করে আর রেকর্ডিং শেষ হয়ে যায়।

### ধাপ ৪: Windows

- আগে পরীক্ষা: Sink Writer চালানো যায় এমন HEVC MP4 লেখে কি না। Microsoft-এর MP4 sink পাতায় HEVC-এর কথা নেই।
- Videos ফোল্ডারে সেভ, mic। Direct3D 11-ই থাকবে; Direct3D 12 এই প্ল্যানে নেই, আর সেটা ম্যানুয়ালে লেখা থাকবে।

### ধাপ ৫: প্রকাশ

- ফাঁকা Unity 2022.3 আর Unity 6 প্রজেক্টে বসিয়ে টেস্ট, Built-in আর URP-তে।
- পুরনো প্লাগিনের সাথে একই প্রজেক্টে বসিয়ে দেখা।
- Store-এর package-এ `Samples~` আর `Documentation~` ঠিকমতো যায় কি না দেখা। `~` দেওয়া ফোল্ডার Unity import করে না,
  তাই `.unitypackage` হলে নাম বদলে দিতে হবে।
- ম্যানুয়াল চূড়ান্ত, version 1.0.0।

## ৪. উদাহরণ scene

একটাই scene, তিনটা অংশ, প্রতিটা অংশের আলাদা ছোট script।

| অংশ | কী থাকবে |
| --- | --- |
| Settings | Quality, size, FPS, bitrate, codec, গেমের শব্দ + volume, mic + volume, limit, folder, file name, Save to Gallery |
| Control | Start, Pause, Resume, Stop, Open Gallery |
| তথ্য | State, সময়, frame, dropped frame, আসল codec, শেষ ফাইলের path, size আর error |

পেছনে ঘোরানো বস্তু আর গান। একটা Camera-canvas আর একটা Overlay-canvas, যাতে দেখা যায় কোনটা ভিডিওতে আসে।
যে অপশন ডিভাইসে চলে না সেটা বন্ধ থাকবে, পাশে কারণ লেখা।

## ৫. প্রতি platform-এ টেস্ট তালিকা

- চারটা quality আর custom মান; ffprobe-এ size, FPS, bitrate, codec মেলানো।
- দুইবার pause/resume; ভিডিওর দৈর্ঘ্য আর শব্দের মিল।
- শব্দের চার রকম; mic permission না দিলে কী হয়।
- Limit-এ নিজে থামা, মাঝে pause সহ।
- Folder, নাম, একই নাম দুইবার, gallery-তে কপি।
- HEVC, আর HEVC না থাকলে H.264।
- Gallery: thumbnail, play, pause, delete।
- অ্যাপ background-এ, দুইবার Start, শুরুতেই Stop, রেকর্ডের মাঝে Dispose।
- Linear আর Gamma-তে রং, ছবি সোজা কি না। একটা frame চোখে দেখা।
- ১০ মিনিটের রেকর্ডিং: memory আর শব্দের মিল।

## ৬. ডকুমেন্ট

`Documentation~/Manual.md`, সহজ ইংরেজিতে, store-এর জন্য PDF কপি সহ:

1. ৫ মিনিটে শুরু (prefab আর কোড, দুইভাবে)
2. সব setting-এর তালিকা
3. API আর error code
4. Platform-এর নিয়ম আর permission
5. উদাহরণ scene-এর ব্যাখ্যা
6. সমস্যা ও সমাধান

প্রতিটা platform শেষ হলে সাথে সাথে আপডেট হবে। README আর CHANGELOG-ও।

## ৭. সীমা

- Screen Space - Overlay canvas ভিডিওতে আসে না।
- iOS আর Android-এ background-এ গেলে রেকর্ডিং শেষ হয়, একই ফাইলে resume হয় না।
- HEVC সব ডিভাইসে নেই। HEVC ভিডিও কিছু ডিভাইসে অ্যাপের gallery-তে না-ও চলতে পারে।
- FMOD, Wwise-এর শব্দ আসে না।
- স্পিকারে বাজলে mic গেমের শব্দও ধরে।
- Android এক ফোনে আর Windows এক PC-তে টেস্ট হবে। তাই store-এ "Experimental" লেখা রাখাই ভালো।

**এই প্ল্যানে নেই:** পুরো স্ক্রিন, share, screenshot, HDRP, Direct3D 12, Free/Pro gate।

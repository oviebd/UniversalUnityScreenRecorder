#include "SSCRGallery.h"

#include <windows.h>

#include <knownfolders.h>
#include <objbase.h>
#include <shlobj.h>

#include <algorithm>
#include <thread>

#include "SSCRSaves.h"
#include "SSCRText.h"

namespace {

std::string Problem(const char *what, DWORD error) { return SSCRFormat("%s failed (error %lu).", what, error); }

bool IsFolder(const std::wstring &path) {
    DWORD attributes = GetFileAttributesW(path.c_str());
    return attributes != INVALID_FILE_ATTRIBUTES && (attributes & FILE_ATTRIBUTE_DIRECTORY);
}

/// Creates every missing folder of `folder` inside `base`, and adds it to `base`.
DWORD CreateFolders(std::wstring *base, std::wstring folder) {
    std::replace(folder.begin(), folder.end(), L'/', L'\\');
    for (size_t at = 0; at < folder.size();) {
        size_t end = std::min(folder.find(L'\\', at), folder.size());
        if (end > at) {
            *base += L'\\' + folder.substr(at, end - at);
            if (!CreateDirectoryW(base->c_str(), nullptr) && !IsFolder(*base)) return GetLastError();
        }
        at = end + 1;
    }
    return ERROR_SUCCESS;
}

/// Returns ERROR_SUCCESS with the new place in `text`, or the error with the reason in it.
DWORD Copy(const std::wstring &path, const std::wstring &folder, std::string *text) {
    // Windows' own answer, because the user may have moved the folder.
    PWSTR videos = nullptr;
    HRESULT found = SHGetKnownFolderPath(FOLDERID_Videos, KF_FLAG_CREATE, nullptr, &videos);
    std::wstring target = SUCCEEDED(found) ? videos : L"";
    CoTaskMemFree(videos);
    if (target.empty()) {
        *text = SSCRFormat("The Videos folder was not found (0x%08lx).", (unsigned long)found);
        return ERROR_PATH_NOT_FOUND;
    }
    DWORD error = CreateFolders(&target, folder);
    if (error != ERROR_SUCCESS) {
        *text = Problem("Creating the folder", error);
        return error;
    }

    // Another name until it is complete, so nobody opens half a video.
    GUID id = {};
    wchar_t unique[40] = L"";
    CoCreateGuid(&id);
    StringFromGUID2(id, unique, 40);
    const std::wstring partial = target + L"\\" + unique + L".partial";
    if (!CopyFileW(path.c_str(), partial.c_str(), TRUE)) {
        error = GetLastError();
        *text = Problem("Copying the video", error);
        return error;
    }

    const size_t slash = path.find_last_of(L"\\/");
    const std::wstring name = slash == std::wstring::npos ? path : path.substr(slash + 1);
    const size_t dot = std::min(name.rfind(L'.'), name.size());
    for (int i = 0;; i++) {
        const std::wstring number = i == 0 ? L"" : L" (" + std::to_wstring(i) + L")";
        const std::wstring candidate = target + L"\\" + name.substr(0, dot) + number + name.substr(dot);
        // Does not replace a file.
        if (MoveFileExW(partial.c_str(), candidate.c_str(), 0)) {
            *text = SSCRUtf8(candidate);
            return ERROR_SUCCESS;
        }
        error = GetLastError();
        if (error == ERROR_ALREADY_EXISTS || error == ERROR_FILE_EXISTS) continue;
        *text = Problem("Naming the copy", error);
        DeleteFileW(partial.c_str());
        return error;
    }
}

}  // namespace

SSCRSaves &SSCRGallerySaves() {
    static SSCRSaves saves;
    return saves;
}

int SSCRSaveToVideos(const std::string &path, const std::string &folder) {
    const int save = SSCRGallerySaves().Begin();
    std::thread([save, from = SSCRWide(path), to = SSCRWide(folder)] {
        std::string text;
        const DWORD error = Copy(from, to, &text);
        // For example Windows' protection against ransomware, "Controlled folder access".
        SSCRErrorCode code = error == ERROR_SUCCESS         ? SSCRErrorNone
                             : error == ERROR_ACCESS_DENIED ? SSCRErrorGalleryPermissionDenied
                                                            : SSCRErrorSaveToGalleryFailed;
        SSCRGallerySaves().Finish(save, code, text);
    }).detach();
    return save;
}

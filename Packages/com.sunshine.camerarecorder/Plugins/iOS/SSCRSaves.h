// GENERATED COPY of Native/Shared/SSCRSaves.h. Do not edit.
// Results of copies to the gallery that run in the background. Used by every platform.
#pragma once

#include <mutex>
#include <string.h>
#include <string>
#include <unordered_map>

#include "SSCRApi.h"

class SSCRSaves {
public:
    /// Returns the id of a new copy that runs now.
    int Begin() {
        std::lock_guard<std::mutex> lock(_mutex);
        _saves[_next] = {};
        return _next++;
    }

    /// Any thread. `text` is the place of the copy, or the reason why there is none.
    void Finish(int id, SSCRErrorCode error, const std::string &text) {
        std::lock_guard<std::mutex> lock(_mutex);
        _saves[id] = {true, error, text};
    }

    /// What SSCR_GetSaveResult returns.
    int Take(int id, int *errorCode, char *text, int capacity) {
        std::lock_guard<std::mutex> lock(_mutex);
        auto it = _saves.find(id);
        if (it == _saves.end()) {
            *errorCode = SSCRErrorUnknown;
            return 0;
        }
        const Save &save = it->second;
        if (!save.done) return -1;
        *errorCode = save.error;
        int length = (int)save.text.size() < capacity ? (int)save.text.size() : capacity;
        memcpy(text, save.text.data(), (size_t)length);
        _saves.erase(it);
        return length;
    }

private:
    struct Save {
        bool done = false;
        SSCRErrorCode error = SSCRErrorNone;
        std::string text;
    };

    std::mutex _mutex;
    std::unordered_map<int, Save> _saves;
    int _next = 1;
};

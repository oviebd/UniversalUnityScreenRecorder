// Text helpers for the Windows code. Texts are UTF-8 everywhere except in calls to Windows.
#pragma once

#include <windows.h>

#include <stdarg.h>
#include <stdio.h>

#include <string>

inline std::string SSCRFormat(const char *format, ...) __attribute__((format(printf, 1, 2)));
inline std::string SSCRFormat(const char *format, ...) {
    char text[512];
    va_list arguments;
    va_start(arguments, format);
    vsnprintf(text, sizeof(text), format, arguments);
    va_end(arguments);
    return text;
}

inline std::wstring SSCRWide(const std::string &text) {
    int length = MultiByteToWideChar(CP_UTF8, 0, text.data(), (int)text.size(), nullptr, 0);
    std::wstring wide((size_t)length, L'\0');
    MultiByteToWideChar(CP_UTF8, 0, text.data(), (int)text.size(), &wide[0], length);
    return wide;
}

inline std::string SSCRUtf8(const std::wstring &text) {
    int length = WideCharToMultiByte(CP_UTF8, 0, text.data(), (int)text.size(), nullptr, 0, nullptr, nullptr);
    std::string utf8((size_t)length, '\0');
    WideCharToMultiByte(CP_UTF8, 0, text.data(), (int)text.size(), &utf8[0], length, nullptr, nullptr);
    return utf8;
}

#pragma once

#include <utility>

/// Owns one reference to a COM object.
template <class T>
class SSCRCom {
public:
    SSCRCom() = default;
    SSCRCom(const SSCRCom &other) : _object(other._object) {
        if (_object) _object->AddRef();
    }
    SSCRCom &operator=(SSCRCom other) {
        std::swap(_object, other._object);
        return *this;
    }
    ~SSCRCom() { Reset(); }
    void Reset() {
        T *object = _object;
        _object = nullptr;
        if (object) object->Release();
    }
    T *Get() const { return _object; }
    T *operator->() const { return _object; }
    explicit operator bool() const { return _object != nullptr; }
    /// For functions that return an object. Releases the old one.
    T **Put() {
        Reset();
        return &_object;
    }
    void **PutVoid() { return reinterpret_cast<void **>(Put()); }

private:
    T *_object = nullptr;
};

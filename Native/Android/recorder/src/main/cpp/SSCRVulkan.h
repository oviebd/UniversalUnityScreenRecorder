// Gets pictures out of Unity's Vulkan device with core Vulkan 1.0 only.
#pragma once

#include <cstdint>
#include <functional>
#include <string>
#include <vector>

struct IUnityInterfaces;

/// Unity's graphics device appeared or is about to go away. The second call frees everything.
void SSCRVulkanOpenDevice(IUnityInterfaces *interfaces);
void SSCRVulkanCloseDevice();
bool SSCRVulkanIsOpen();

/// Host memory that one recording copies its frames to. The GPU sets an event after each copy, so
/// nothing is submitted to Unity's queue and nobody waits on the render thread.
class SSCRVulkanFrames {
public:
    enum Progress { Pending, Copied, Lost };

    /// `texture` is what GetNativeTexturePtr returned for an RGBA8 texture of this size.
    SSCRVulkanFrames(void *texture, int width, int height, int count);
    ~SSCRVulkanFrames();
    SSCRVulkanFrames(const SSCRVulkanFrames &) = delete;
    SSCRVulkanFrames &operator=(const SSCRVulkanFrames &) = delete;

    /// Allocates the memory. Returns an empty text on success. Any thread.
    std::string Open();

    /// Render thread. Adds the copy to Unity's command buffer. Returns an empty text on success.
    std::string Record(int index);

    /// Any thread, for a frame that Record accepted.
    Progress Check(int index);
    /// Calls `use` with the copied pixels, top row first and without padding. False when Unity's
    /// device is gone.
    bool Read(int index, const std::function<void(const void *)> &use);

    /// Render thread. Frees the memory if the GPU no longer needs it, and returns whether it did.
    bool Close();

private:
    friend void SSCRVulkanCloseDevice();
    struct Frame;
    void Free();

    void *const _texture;
    const int _width;
    const int _height;
    std::vector<Frame> _frames;
    unsigned long long _lastUnityFrame = 0;  // render thread
};

#include "SSCRVulkan.h"

#define VK_NO_PROTOTYPES
#include "IUnityGraphics.h"
#include "IUnityGraphicsVulkan.h"

#include <stdio.h>

#include <algorithm>
#include <mutex>
#include <shared_mutex>

#define SSCR_DEVICE_FUNCTIONS(X)                                                                        \
    X(vkCreateBuffer) X(vkDestroyBuffer) X(vkGetBufferMemoryRequirements) X(vkAllocateMemory)           \
    X(vkFreeMemory) X(vkBindBufferMemory) X(vkMapMemory) X(vkInvalidateMappedMemoryRanges)              \
    X(vkCreateEvent) X(vkDestroyEvent) X(vkGetEventStatus) X(vkResetEvent) X(vkCmdCopyImageToBuffer)    \
    X(vkCmdPipelineBarrier) X(vkCmdSetEvent) X(vkDeviceWaitIdle)

namespace {

struct Device {
    IUnityGraphicsVulkan *unity = nullptr;
    VkDevice device = VK_NULL_HANDLE;
    VkPhysicalDeviceMemoryProperties memory = {};
#define SSCR_DECLARE(name) PFN_##name name = nullptr;
    SSCR_DEVICE_FUNCTIONS(SSCR_DECLARE)
#undef SSCR_DECLARE
};

// Shared by everyone who uses the device, exclusive while it appears or goes away.
std::shared_mutex g_lock;
Device g_vk;

std::mutex g_openMutex;
std::vector<SSCRVulkanFrames *> g_open;

std::string Failed(const char *what, int result) {
    char text[128];
    snprintf(text, sizeof(text), "%s failed on Unity's Vulkan device (%d).", what, result);
    return text;
}

/// Reading uncached memory is many times slower, so cached memory comes first.
int FindMemoryType(uint32_t allowed) {
    const VkMemoryPropertyFlags wishes[] = {
        VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT | VK_MEMORY_PROPERTY_HOST_CACHED_BIT | VK_MEMORY_PROPERTY_HOST_COHERENT_BIT,
        VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT | VK_MEMORY_PROPERTY_HOST_CACHED_BIT,
        VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT};
    for (VkMemoryPropertyFlags wish : wishes)
        for (uint32_t i = 0; i < g_vk.memory.memoryTypeCount; i++)
            if ((allowed & (1u << i)) && (g_vk.memory.memoryTypes[i].propertyFlags & wish) == wish) return (int)i;
    return -1;
}

}  // namespace

struct SSCRVulkanFrames::Frame {
    VkBuffer buffer = VK_NULL_HANDLE;
    VkDeviceMemory memory = VK_NULL_HANDLE;
    VkEvent copied = VK_NULL_HANDLE;
    void *pixels = nullptr;
    bool coherent = true;
};

void SSCRVulkanOpenDevice(IUnityInterfaces *interfaces) {
    std::unique_lock<std::shared_mutex> lock(g_lock);
    Device vk;
    vk.unity = interfaces->Get<IUnityGraphicsVulkan>();
    if (!vk.unity) return;
    UnityVulkanInstance instance = vk.unity->Instance();
    if (!instance.device || !instance.getInstanceProcAddr) return;
    auto getDeviceProc = (PFN_vkGetDeviceProcAddr)instance.getInstanceProcAddr(instance.instance, "vkGetDeviceProcAddr");
    auto getMemory = (PFN_vkGetPhysicalDeviceMemoryProperties)instance.getInstanceProcAddr(
        instance.instance, "vkGetPhysicalDeviceMemoryProperties");
    if (!getDeviceProc || !getMemory) return;
    getMemory(instance.physicalDevice, &vk.memory);
#define SSCR_LOAD(name)                                                    \
    vk.name = (PFN_##name)getDeviceProc(instance.device, #name); \
    if (!vk.name) return;
    SSCR_DEVICE_FUNCTIONS(SSCR_LOAD)
#undef SSCR_LOAD
    vk.device = instance.device;
    g_vk = vk;
}

void SSCRVulkanCloseDevice() {
    std::unique_lock<std::shared_mutex> lock(g_lock);
    if (!g_vk.device) return;
    g_vk.vkDeviceWaitIdle(g_vk.device);
    {
        std::lock_guard<std::mutex> open(g_openMutex);
        for (SSCRVulkanFrames *frames : g_open) frames->Free();
        g_open.clear();
    }
    g_vk = {};
}

bool SSCRVulkanIsOpen() {
    std::shared_lock<std::shared_mutex> lock(g_lock);
    return g_vk.device != VK_NULL_HANDLE;
}

SSCRVulkanFrames::SSCRVulkanFrames(void *texture, int width, int height, int count)
    : _texture(texture), _width(width), _height(height), _frames((size_t)count) {}

SSCRVulkanFrames::~SSCRVulkanFrames() {
    // Close has normally freed the memory. If not, the GPU may still write to it, so it stays.
    std::lock_guard<std::mutex> open(g_openMutex);
    g_open.erase(std::remove(g_open.begin(), g_open.end(), this), g_open.end());
}

std::string SSCRVulkanFrames::Open() {
    std::shared_lock<std::shared_mutex> lock(g_lock);
    if (!g_vk.device) return "Unity's Vulkan device is gone.";
    {
        std::lock_guard<std::mutex> open(g_openMutex);
        g_open.push_back(this);
    }
    // What was made before a failure is freed by Close.
    for (Frame &frame : _frames) {
        VkBufferCreateInfo buffer = {};
        buffer.sType = VK_STRUCTURE_TYPE_BUFFER_CREATE_INFO;
        buffer.size = (VkDeviceSize)_width * (VkDeviceSize)_height * 4;
        buffer.usage = VK_BUFFER_USAGE_TRANSFER_DST_BIT;
        buffer.sharingMode = VK_SHARING_MODE_EXCLUSIVE;
        VkResult result = g_vk.vkCreateBuffer(g_vk.device, &buffer, nullptr, &frame.buffer);
        if (result != VK_SUCCESS) return Failed("vkCreateBuffer", result);

        VkMemoryRequirements needs;
        g_vk.vkGetBufferMemoryRequirements(g_vk.device, frame.buffer, &needs);
        int type = FindMemoryType(needs.memoryTypeBits);
        if (type < 0) return "This GPU has no memory that the CPU can read.";
        frame.coherent = g_vk.memory.memoryTypes[type].propertyFlags & VK_MEMORY_PROPERTY_HOST_COHERENT_BIT;
        VkMemoryAllocateInfo memory = {};
        memory.sType = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO;
        memory.allocationSize = needs.size;
        memory.memoryTypeIndex = (uint32_t)type;
        result = g_vk.vkAllocateMemory(g_vk.device, &memory, nullptr, &frame.memory);
        if (result != VK_SUCCESS) return Failed("vkAllocateMemory", result);
        result = g_vk.vkBindBufferMemory(g_vk.device, frame.buffer, frame.memory, 0);
        if (result != VK_SUCCESS) return Failed("vkBindBufferMemory", result);
        result = g_vk.vkMapMemory(g_vk.device, frame.memory, 0, VK_WHOLE_SIZE, 0, &frame.pixels);
        if (result != VK_SUCCESS) return Failed("vkMapMemory", result);

        VkEventCreateInfo event = {};
        event.sType = VK_STRUCTURE_TYPE_EVENT_CREATE_INFO;
        result = g_vk.vkCreateEvent(g_vk.device, &event, nullptr, &frame.copied);
        if (result != VK_SUCCESS) return Failed("vkCreateEvent", result);
    }
    return "";
}

std::string SSCRVulkanFrames::Record(int index) {
    std::shared_lock<std::shared_mutex> lock(g_lock);
    Frame &frame = _frames[(size_t)index];
    if (!g_vk.device || !frame.copied) return "Unity's Vulkan device is gone.";

    g_vk.unity->EnsureOutsideRenderPass();
    UnityVulkanImage image;
    if (!g_vk.unity->AccessTexture(_texture, UnityVulkanWholeImage, VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL,
                                   VK_PIPELINE_STAGE_TRANSFER_BIT, VK_ACCESS_TRANSFER_READ_BIT,
                                   kUnityVulkanResourceAccess_PipelineBarrier, &image))
        return "Unity did not give access to the source texture.";
    bool fits = (image.format == VK_FORMAT_R8G8B8A8_UNORM || image.format == VK_FORMAT_R8G8B8A8_SRGB) &&
                image.extent.width == (uint32_t)_width && image.extent.height == (uint32_t)_height &&
                image.samples == VK_SAMPLE_COUNT_1_BIT && (image.usage & VK_IMAGE_USAGE_TRANSFER_SRC_BIT);
    if (!fits) {
        char text[160];
        snprintf(text, sizeof(text), "The source texture cannot be copied (format %d, %ux%u, %d samples, usage 0x%x).",
                 image.format, image.extent.width, image.extent.height, image.samples, image.usage);
        return text;
    }
    // Asked for last, because access to a texture can start another command buffer.
    UnityVulkanRecordingState state;
    if (!g_vk.unity->CommandRecordingState(&state, kUnityVulkanGraphicsQueueAccess_DontCare) || !state.commandBuffer)
        return "Unity has no Vulkan command buffer.";
    _lastUnityFrame = state.currentFrameNumber;

    // The frame was reserved, so its last copy is complete and was read.
    g_vk.vkResetEvent(g_vk.device, frame.copied);
    VkBufferImageCopy region = {};
    region.imageSubresource = {VK_IMAGE_ASPECT_COLOR_BIT, 0, 0, 1};
    region.imageExtent = {(uint32_t)_width, (uint32_t)_height, 1};
    g_vk.vkCmdCopyImageToBuffer(state.commandBuffer, image.image, VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL, frame.buffer, 1, &region);

    VkBufferMemoryBarrier toHost = {};
    toHost.sType = VK_STRUCTURE_TYPE_BUFFER_MEMORY_BARRIER;
    toHost.srcAccessMask = VK_ACCESS_TRANSFER_WRITE_BIT;
    toHost.dstAccessMask = VK_ACCESS_HOST_READ_BIT;
    toHost.srcQueueFamilyIndex = toHost.dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
    toHost.buffer = frame.buffer;
    toHost.size = VK_WHOLE_SIZE;
    g_vk.vkCmdPipelineBarrier(state.commandBuffer, VK_PIPELINE_STAGE_TRANSFER_BIT, VK_PIPELINE_STAGE_HOST_BIT, 0,
                              0, nullptr, 1, &toHost, 0, nullptr);
    g_vk.vkCmdSetEvent(state.commandBuffer, frame.copied, VK_PIPELINE_STAGE_ALL_COMMANDS_BIT);
    return "";
}

SSCRVulkanFrames::Progress SSCRVulkanFrames::Check(int index) {
    std::shared_lock<std::shared_mutex> lock(g_lock);
    const Frame &frame = _frames[(size_t)index];
    if (!g_vk.device || !frame.copied) return Lost;
    VkResult result = g_vk.vkGetEventStatus(g_vk.device, frame.copied);
    return result == VK_EVENT_SET ? Copied : result == VK_EVENT_RESET ? Pending : Lost;
}

bool SSCRVulkanFrames::Read(int index, const std::function<void(const void *)> &use) {
    // Also keeps the device from going away while the pixels are read.
    std::shared_lock<std::shared_mutex> lock(g_lock);
    const Frame &frame = _frames[(size_t)index];
    if (!g_vk.device || !frame.pixels) return false;
    if (!frame.coherent) {
        VkMappedMemoryRange range = {};
        range.sType = VK_STRUCTURE_TYPE_MAPPED_MEMORY_RANGE;
        range.memory = frame.memory;
        range.size = VK_WHOLE_SIZE;
        g_vk.vkInvalidateMappedMemoryRanges(g_vk.device, 1, &range);
    }
    use(frame.pixels);
    return true;
}

bool SSCRVulkanFrames::Close() {
    std::shared_lock<std::shared_mutex> lock(g_lock);
    if (!g_vk.device) return true;
    if (_lastUnityFrame) {
        UnityVulkanRecordingState state;
        if (!g_vk.unity->CommandRecordingState(&state, kUnityVulkanGraphicsQueueAccess_DontCare)) return false;
        if (state.safeFrameNumber < _lastUnityFrame) return false;
    }
    Free();
    std::lock_guard<std::mutex> open(g_openMutex);
    g_open.erase(std::remove(g_open.begin(), g_open.end(), this), g_open.end());
    return true;
}

void SSCRVulkanFrames::Free() {
    for (Frame &frame : _frames) {
        if (frame.copied) g_vk.vkDestroyEvent(g_vk.device, frame.copied, nullptr);
        if (frame.buffer) g_vk.vkDestroyBuffer(g_vk.device, frame.buffer, nullptr);
        if (frame.memory) g_vk.vkFreeMemory(g_vk.device, frame.memory, nullptr);  // also unmaps
        frame = {};
    }
}

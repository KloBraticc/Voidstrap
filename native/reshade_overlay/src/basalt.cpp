#include <algorithm>
#include <cstdlib>
#include <cstring>
#include <deque>
#include <memory>
#include <mutex>
#include <shared_mutex>
#include <string>
#include <unordered_map>
#include <vector>

#include "depth_tracker.hpp"
#include "effect_session.hpp"
#include "effects/effect_library.hpp"
#include "format.hpp"
#include "logger.hpp"
#include "logical_device.hpp"
#include "swapchain_renderer.hpp"
#include "util.hpp"
#include "vulkan_include.hpp"

#define VKBASALT_NAME "VK_LAYER_VOIDSTRAP_reshade"
#define VK_BASALT_EXPORT __attribute__((visibility("default")))

extern "C"
{
    VK_BASALT_EXPORT PFN_vkVoidFunction VKAPI_CALL vkBasalt_GetDeviceProcAddr(VkDevice device, const char* pName);
    VK_BASALT_EXPORT PFN_vkVoidFunction VKAPI_CALL vkBasalt_GetInstanceProcAddr(VkInstance instance, const char* pName);
}

namespace vkBasalt
{
    namespace
    {
        constexpr auto exitWait = std::chrono::milliseconds(2000);

        struct LayerInstance
        {
            VkInstance       instance = VK_NULL_HANDLE;
            InstanceDispatch vki;
            uint32_t         apiVersion = VK_API_VERSION_1_0;
        };

        struct LayerState
        {
            std::shared_mutex                                          mapMutex;
            std::recursive_mutex                                       controlMutex;
            std::unordered_map<void*, std::shared_ptr<LayerInstance>>  instances;
            std::unordered_map<void*, std::shared_ptr<LogicalDevice>>  devices;
        };

        LayerState& state()
        {
            static auto* const layerState = new LayerState();
            return *layerState;
        }

        using ControlLock = std::lock_guard<std::recursive_mutex>;

        template<typename DispatchableType>
        void* keyOf(DispatchableType object)
        {
            return *reinterpret_cast<void**>(object);
        }

        template<typename DispatchableType>
        std::shared_ptr<LayerInstance> findInstance(DispatchableType object)
        {
            if (object == VK_NULL_HANDLE)
                return nullptr;
            std::shared_lock<std::shared_mutex> lock(state().mapMutex);
            const auto                          found = state().instances.find(keyOf(object));
            return found != state().instances.end() ? found->second : nullptr;
        }

        template<typename DispatchableType>
        LogicalDevice* findDevice(DispatchableType object)
        {
            if (object == VK_NULL_HANDLE)
                return nullptr;
            std::shared_lock<std::shared_mutex> lock(state().mapMutex);
            const auto                          found = state().devices.find(keyOf(object));
            return found != state().devices.end() ? found->second.get() : nullptr;
        }

        template<typename Action>
        void guarded(const char* name, Action action) noexcept
        {
            try
            {
                action();
            }
            catch (const std::exception& e)
            {
                Logger::err(std::string(name) + ": " + e.what());
            }
        }

        template<typename LayerInfo>
        LayerInfo* findLinkInfo(const void* pNext, VkStructureType type)
        {
            auto* info = static_cast<LayerInfo*>(const_cast<void*>(pNext));
            while (info != nullptr && !(info->sType == type && info->function == VK_LAYER_LINK_INFO))
                info = static_cast<LayerInfo*>(const_cast<void*>(info->pNext));
            return info;
        }

        void stopBuildersAtExit()
        {
            std::vector<std::shared_ptr<LogicalDevice>> devices;
            {
                std::shared_lock<std::shared_mutex> lock(state().mapMutex, std::try_to_lock);
                if (!lock.owns_lock())
                    return;
                for (const auto& [key, device] : state().devices)
                    devices.push_back(device);
            }
            for (const auto& device : devices)
                if (device->effectLibrary)
                    device->effectLibrary->stopWithin(exitWait);
            static auto* const leaked = new std::vector<std::shared_ptr<LogicalDevice>>();
            leaked->swap(devices);
        }

        size_t knownStructureSize(VkStructureType type)
        {
            switch (type)
            {
                case VK_STRUCTURE_TYPE_LOADER_DEVICE_CREATE_INFO: return sizeof(VkLayerDeviceCreateInfo);
                case VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_FEATURES_2: return sizeof(VkPhysicalDeviceFeatures2);
                case VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_1_FEATURES: return sizeof(VkPhysicalDeviceVulkan11Features);
                case VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_2_FEATURES: return sizeof(VkPhysicalDeviceVulkan12Features);
                case VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_3_FEATURES: return sizeof(VkPhysicalDeviceVulkan13Features);
                default: return 0;
            }
        }

        const VkBaseInStructure* findStructure(const void* pNext, VkStructureType type)
        {
            auto* node = static_cast<const VkBaseInStructure*>(pNext);
            while (node != nullptr && node->sType != type)
                node = node->pNext;
            return node;
        }

        class CopiedChain
        {
        public:
            VkPhysicalDeviceFeatures2* copyUntilFeatures(const void* pNext)
            {
                VkBaseOutStructure* previous = nullptr;
                for (auto* node = static_cast<const VkBaseInStructure*>(pNext); node != nullptr; node = node->pNext)
                {
                    const size_t size = knownStructureSize(node->sType);
                    if (size == 0)
                        return nullptr;
                    auto& bytes = copies.emplace_back((size + sizeof(uint64_t) - 1) / sizeof(uint64_t));
                    std::memcpy(bytes.data(), node, size);
                    auto* copy = reinterpret_cast<VkBaseOutStructure*>(bytes.data());
                    if (previous != nullptr)
                        previous->pNext = copy;
                    previous = copy;
                    if (node->sType == VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_FEATURES_2)
                        return reinterpret_cast<VkPhysicalDeviceFeatures2*>(copy);
                }
                return nullptr;
            }

            const void* first() const { return copies.front().data(); }

        private:
            std::deque<std::vector<uint64_t>> copies;
        };

        void addUsefulFeatures(VkPhysicalDeviceFeatures& features, const VkPhysicalDeviceFeatures& supported)
        {
            for (auto feature : {&VkPhysicalDeviceFeatures::shaderImageGatherExtended,
                                 &VkPhysicalDeviceFeatures::independentBlend,
                                 &VkPhysicalDeviceFeatures::shaderStorageImageExtendedFormats,
                                 &VkPhysicalDeviceFeatures::shaderStorageImageReadWithoutFormat,
                                 &VkPhysicalDeviceFeatures::shaderStorageImageWriteWithoutFormat})
                features.*feature = features.*feature || supported.*feature ? VK_TRUE : VK_FALSE;
        }

        std::vector<std::string> deviceExtensions(const InstanceDispatch& vki, VkPhysicalDevice physicalDevice)
        {
            uint32_t count = 0;
            vki.EnumerateDeviceExtensionProperties(physicalDevice, nullptr, &count, nullptr);
            std::vector<VkExtensionProperties> properties(count);
            if (vki.EnumerateDeviceExtensionProperties(physicalDevice, nullptr, &count, properties.data()) < VK_SUCCESS)
                return {};
            std::vector<std::string> names;
            for (uint32_t i = 0; i < count; i++)
                names.push_back(properties[i].extensionName);
            return names;
        }

        void findQueues(LogicalDevice& device, const VkDeviceCreateInfo& info)
        {
            uint32_t count = 0;
            device.vki.GetPhysicalDeviceQueueFamilyProperties(device.physicalDevice, &count, nullptr);
            std::vector<VkQueueFamilyProperties> families(count);
            device.vki.GetPhysicalDeviceQueueFamilyProperties(device.physicalDevice, &count, families.data());

            for (uint32_t i = 0; i < info.queueCreateInfoCount; i++)
            {
                const VkDeviceQueueCreateInfo& request = info.pQueueCreateInfos[i];
                if ((request.flags & VK_DEVICE_QUEUE_CREATE_PROTECTED_BIT) != 0 || request.queueFamilyIndex >= families.size())
                    continue;
                for (uint32_t index = 0; index < request.queueCount; index++)
                {
                    VkQueue queue = VK_NULL_HANDLE;
                    if (request.flags == 0)
                    {
                        device.vkd.GetDeviceQueue(device.device, request.queueFamilyIndex, index, &queue);
                    }
                    else if (device.vkd.GetDeviceQueue2 != nullptr)
                    {
                        VkDeviceQueueInfo2 wanted = {};
                        wanted.sType              = VK_STRUCTURE_TYPE_DEVICE_QUEUE_INFO_2;
                        wanted.flags              = request.flags;
                        wanted.queueFamilyIndex   = request.queueFamilyIndex;
                        wanted.queueIndex         = index;
                        device.vkd.GetDeviceQueue2(device.device, &wanted, &queue);
                    }
                    if (queue == VK_NULL_HANDLE || device.findQueue(queue) != nullptr)
                        continue;
                    initializeDispatchTable(queue, device.device);
                    auto found           = std::make_unique<DeviceQueue>();
                    found->queue         = queue;
                    found->familyIndex   = request.queueFamilyIndex;
                    found->flags         = families[request.queueFamilyIndex].queueFlags;
                    found->timestampBits = families[request.queueFamilyIndex].timestampValidBits;
                    device.queues.push_back(std::move(found));
                }
            }
            const auto graphics =
                std::count_if(device.queues.begin(), device.queues.end(), [](const auto& queue) { return (queue->flags & VK_QUEUE_GRAPHICS_BIT) != 0; });
            device.guardsQueues = graphics > 0 && static_cast<size_t>(graphics) < device.queues.size();
        }

        uint32_t shaderColorSpace(VkColorSpaceKHR colorSpace)
        {
            switch (colorSpace)
            {
                case VK_COLOR_SPACE_EXTENDED_SRGB_LINEAR_EXT: return 2;
                case VK_COLOR_SPACE_HDR10_ST2084_EXT: return 3;
                case VK_COLOR_SPACE_HDR10_HLG_EXT: return 4;
                default: return 1;
            }
        }

        std::vector<VkImage> swapchainImages(const LogicalDevice& device, VkSwapchainKHR swapchain)
        {
            uint32_t count = 0;
            checkVulkan(device.vkd.GetSwapchainImagesKHR(device.device, swapchain, &count, nullptr), "Reading the swapchain images");
            std::vector<VkImage> images(count);
            checkVulkan(device.vkd.GetSwapchainImagesKHR(device.device, swapchain, &count, images.data()), "Reading the swapchain images");
            images.resize(count);
            return images;
        }
    } // namespace

    VKAPI_ATTR VkResult VKAPI_CALL vkBasalt_CreateInstance(const VkInstanceCreateInfo*  pCreateInfo,
                                                           const VkAllocationCallbacks* pAllocator,
                                                           VkInstance*                  pInstance)
    {
        auto* link = findLinkInfo<VkLayerInstanceCreateInfo>(pCreateInfo->pNext, VK_STRUCTURE_TYPE_LOADER_INSTANCE_CREATE_INFO);
        if (link == nullptr || link->u.pLayerInfo == nullptr)
            return VK_ERROR_INITIALIZATION_FAILED;
        VkLayerInstanceLink* const      ownLink = link->u.pLayerInfo;
        const PFN_vkGetInstanceProcAddr gipa    = ownLink->pfnNextGetInstanceProcAddr;
        const auto create = reinterpret_cast<PFN_vkCreateInstance>(gipa(VK_NULL_HANDLE, "vkCreateInstance"));
        if (create == nullptr)
            return VK_ERROR_INITIALIZATION_FAILED;

        VkApplicationInfo application = {};
        application.sType             = VK_STRUCTURE_TYPE_APPLICATION_INFO;
        if (pCreateInfo->pApplicationInfo != nullptr)
            application = *pCreateInfo->pApplicationInfo;
        const uint32_t requested   = std::max<uint32_t>(application.apiVersion, VK_API_VERSION_1_0);
        uint32_t       apiVersion  = std::max<uint32_t>(requested, VK_API_VERSION_1_1);
        application.apiVersion     = apiVersion;
        VkInstanceCreateInfo info  = *pCreateInfo;
        info.pApplicationInfo      = &application;

        link->u.pLayerInfo = ownLink->pNext;
        VkResult result    = create(&info, pAllocator, pInstance);
        if (result < VK_SUCCESS && requested < VK_API_VERSION_1_1)
        {
            apiVersion         = requested;
            link->u.pLayerInfo = ownLink->pNext;
            result             = create(pCreateInfo, pAllocator, pInstance);
        }
        if (result < VK_SUCCESS)
            return result;

        guarded("vkCreateInstance", [&] {
            auto instance        = std::make_shared<LayerInstance>();
            instance->instance   = *pInstance;
            instance->apiVersion = apiVersion;
            fillDispatchTableInstance(*pInstance, gipa, &instance->vki);
            std::unique_lock<std::shared_mutex> lock(state().mapMutex);
            state().instances[keyOf(*pInstance)] = std::move(instance);
        });
        return result;
    }

    VKAPI_ATTR void VKAPI_CALL vkBasalt_DestroyInstance(VkInstance instance, const VkAllocationCallbacks* pAllocator)
    {
        const auto known = findInstance(instance);
        if (!known)
            return;
        {
            std::unique_lock<std::shared_mutex> lock(state().mapMutex);
            state().instances.erase(keyOf(instance));
        }
        known->vki.DestroyInstance(instance, pAllocator);
    }

    VKAPI_ATTR VkResult VKAPI_CALL vkBasalt_CreateDevice(VkPhysicalDevice             physicalDevice,
                                                         const VkDeviceCreateInfo*    pCreateInfo,
                                                         const VkAllocationCallbacks* pAllocator,
                                                         VkDevice*                    pDevice)
    {
        const auto instance = findInstance(physicalDevice);
        auto*      link     = findLinkInfo<VkLayerDeviceCreateInfo>(pCreateInfo->pNext, VK_STRUCTURE_TYPE_LOADER_DEVICE_CREATE_INFO);
        if (!instance || link == nullptr || link->u.pLayerInfo == nullptr)
            return VK_ERROR_INITIALIZATION_FAILED;
        VkLayerDeviceLink* const        ownLink = link->u.pLayerInfo;
        const PFN_vkGetInstanceProcAddr gipa    = ownLink->pfnNextGetInstanceProcAddr;
        const PFN_vkGetDeviceProcAddr   gdpa    = ownLink->pfnNextGetDeviceProcAddr;
        auto create = reinterpret_cast<PFN_vkCreateDevice>(gipa(instance->instance, "vkCreateDevice"));
        if (create == nullptr)
            create = reinterpret_cast<PFN_vkCreateDevice>(gipa(VK_NULL_HANDLE, "vkCreateDevice"));
        if (create == nullptr)
            return VK_ERROR_INITIALIZATION_FAILED;

        auto device            = std::make_shared<LogicalDevice>();
        device->vki            = instance->vki;
        device->instance       = instance->instance;
        device->physicalDevice = physicalDevice;
        device->vki.GetPhysicalDeviceProperties(physicalDevice, &device->properties);
        device->vki.GetPhysicalDeviceMemoryProperties(physicalDevice, &device->memoryProperties);
        device->apiVersion = std::min(instance->apiVersion, device->properties.apiVersion);

        std::vector<const char*> extensions(pCreateInfo->ppEnabledExtensionNames,
                                            pCreateInfo->ppEnabledExtensionNames + pCreateInfo->enabledExtensionCount);
        const auto isEnabled = [&extensions](const char* name) {
            return std::any_of(extensions.begin(), extensions.end(), [name](const char* known) { return std::strcmp(known, name) == 0; });
        };
        const bool               presents = isEnabled(VK_KHR_SWAPCHAIN_EXTENSION_NAME);
        VkDeviceCreateInfo       info     = *pCreateInfo;
        VkPhysicalDeviceFeatures features = {};
        CopiedChain              chain;

        const auto* applicationFeatures =
            reinterpret_cast<const VkPhysicalDeviceFeatures2*>(findStructure(pCreateInfo->pNext, VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_FEATURES_2));
        if (applicationFeatures != nullptr)
            features = applicationFeatures->features;
        else if (pCreateInfo->pEnabledFeatures != nullptr)
            features = *pCreateInfo->pEnabledFeatures;
        const VkPhysicalDeviceFeatures originalFeatures = features;

        link->u.pLayerInfo = ownLink->pNext;
        if (presents)
        {
            const auto available = deviceExtensions(device->vki, physicalDevice);
            const auto want      = [&](const char* name) {
                if (isEnabled(name))
                    return true;
                if (std::find(available.begin(), available.end(), name) == available.end())
                    return false;
                extensions.push_back(name);
                return true;
            };
            device->supportsImageFormatList = device->apiVersion >= VK_API_VERSION_1_2 || want(VK_KHR_IMAGE_FORMAT_LIST_EXTENSION_NAME);
            device->supportsImageViewUsage  = device->apiVersion >= VK_API_VERSION_1_1 || want(VK_KHR_MAINTENANCE2_EXTENSION_NAME);
            device->supportsMutableFormat =
                device->supportsImageFormatList && device->supportsImageViewUsage && want(VK_KHR_SWAPCHAIN_MUTABLE_FORMAT_EXTENSION_NAME);

            VkPhysicalDeviceFeatures supported = {};
            device->vki.GetPhysicalDeviceFeatures(physicalDevice, &supported);
            if (applicationFeatures == nullptr)
            {
                addUsefulFeatures(features, supported);
                info.pEnabledFeatures = &features;
            }
            else if (VkPhysicalDeviceFeatures2* copy = chain.copyUntilFeatures(pCreateInfo->pNext))
            {
                addUsefulFeatures(features, supported);
                copy->features = features;
                info.pNext     = chain.first();
            }
        }
        info.enabledExtensionCount   = static_cast<uint32_t>(extensions.size());
        info.ppEnabledExtensionNames = extensions.data();

        VkResult result = create(physicalDevice, &info, pAllocator, pDevice);
        if (result < VK_SUCCESS && presents)
        {
            Logger::warn("the device refused the extra features, creating it as the game asked");
            link->u.pLayerInfo              = ownLink->pNext;
            features                        = originalFeatures;
            device->supportsMutableFormat   = false;
            device->supportsImageFormatList = device->apiVersion >= VK_API_VERSION_1_2;
            device->supportsImageViewUsage  = device->apiVersion >= VK_API_VERSION_1_1;
            result                          = create(physicalDevice, pCreateInfo, pAllocator, pDevice);
        }
        if (result < VK_SUCCESS)
            return result;

        device->device   = *pDevice;
        device->features = features;
        fillDispatchTableDevice(*pDevice, gdpa, &device->vkd);
        guarded("vkCreateDevice", [&] {
            findQueues(*device, *pCreateInfo);
            if (!presents)
                return;
            ControlLock control(state().controlMutex);
            if (EffectSession::instance().capturesDepth())
                device->depthTracker = std::make_unique<DepthTracker>(device.get());
            device->createPipelineCache();
            device->effectLibrary = std::make_unique<EffectLibrary>(device.get());
            static const bool stopsAtExit = std::atexit(stopBuildersAtExit) == 0;
            (void) stopsAtExit;
        });
        std::unique_lock<std::shared_mutex> lock(state().mapMutex);
        state().devices[keyOf(*pDevice)] = std::move(device);
        return result;
    }

    VKAPI_ATTR void VKAPI_CALL vkBasalt_DestroyDevice(VkDevice device, const VkAllocationCallbacks* pAllocator)
    {
        if (device == VK_NULL_HANDLE)
            return;
        std::shared_ptr<LogicalDevice> known;
        {
            std::unique_lock<std::shared_mutex> lock(state().mapMutex);
            const auto                          found = state().devices.find(keyOf(device));
            if (found == state().devices.end())
                return;
            known = std::move(found->second);
            state().devices.erase(found);
        }
        const PFN_vkDestroyDevice destroy = known->vkd.DestroyDevice;
        guarded("vkDestroyDevice", [&] {
            ControlLock control(state().controlMutex);
            known.reset();
        });
        destroy(device, pAllocator);
    }

    namespace
    {
        VkResult createSurface(VkInstance instance, const char* name, const void* info, const VkAllocationCallbacks* allocator, VkSurfaceKHR* surface, uint64_t window)
        {
            using CreateSurface = VkResult(VKAPI_PTR*)(VkInstance, const void*, const VkAllocationCallbacks*, VkSurfaceKHR*);
            const auto known    = findInstance(instance);
            const auto create   = known ? reinterpret_cast<CreateSurface>(known->vki.GetInstanceProcAddr(instance, name)) : nullptr;
            if (create == nullptr)
                return VK_ERROR_EXTENSION_NOT_PRESENT;
            const VkResult result = create(instance, info, allocator, surface);
            if (result == VK_SUCCESS)
            {
                ControlLock control(state().controlMutex);
                EffectSession::instance().gameInput().setWindow(window);
            }
            return result;
        }

        struct XlibSurfaceInfo
        {
            VkStructureType sType;
            const void*     pNext;
            VkFlags         flags;
            void*           display;
            unsigned long   window;
        };

        struct XcbSurfaceInfo
        {
            VkStructureType sType;
            const void*     pNext;
            VkFlags         flags;
            void*           connection;
            uint32_t        window;
        };
    } // namespace

    VKAPI_ATTR VkResult VKAPI_CALL vkBasalt_CreateXlibSurfaceKHR(VkInstance                   instance,
                                                                 const XlibSurfaceInfo*       pCreateInfo,
                                                                 const VkAllocationCallbacks* pAllocator,
                                                                 VkSurfaceKHR*                pSurface)
    {
        return createSurface(instance, "vkCreateXlibSurfaceKHR", pCreateInfo, pAllocator, pSurface, pCreateInfo->window);
    }

    VKAPI_ATTR VkResult VKAPI_CALL vkBasalt_CreateXcbSurfaceKHR(VkInstance                   instance,
                                                                const XcbSurfaceInfo*        pCreateInfo,
                                                                const VkAllocationCallbacks* pAllocator,
                                                                VkSurfaceKHR*                pSurface)
    {
        return createSurface(instance, "vkCreateXcbSurfaceKHR", pCreateInfo, pAllocator, pSurface, pCreateInfo->window);
    }

    VKAPI_ATTR VkResult VKAPI_CALL vkBasalt_CreateSwapchainKHR(VkDevice                        device,
                                                               const VkSwapchainCreateInfoKHR* pCreateInfo,
                                                               const VkAllocationCallbacks*    pAllocator,
                                                               VkSwapchainKHR*                 pSwapchain)
    {
        LogicalDevice* known = findDevice(device);
        if (known == nullptr || known->vkd.CreateSwapchainKHR == nullptr)
            return VK_ERROR_INITIALIZATION_FAILED;
        const bool isProtected = (pCreateInfo->flags & VK_SWAPCHAIN_CREATE_PROTECTED_BIT_KHR) != 0;
        if (!known->effectLibrary || known->lost || isProtected || pCreateInfo->imageArrayLayers != 1)
            return known->vkd.CreateSwapchainKHR(device, pCreateInfo, pAllocator, pSwapchain);

        WindowPictures window;
        window.format             = pCreateInfo->imageFormat;
        window.picture.width      = pCreateInfo->imageExtent.width;
        window.picture.height     = pCreateInfo->imageExtent.height;
        window.picture.format     = convertToUNORM(pCreateInfo->imageFormat);
        window.picture.srgbFormat = convertToSRGB(pCreateInfo->imageFormat);
        window.picture.colorSpace = shaderColorSpace(pCreateInfo->imageColorSpace);

        VkSwapchainCreateInfoKHR info         = *pCreateInfo;
        VkSurfaceCapabilitiesKHR capabilities = {};
        if (known->vki.GetPhysicalDeviceSurfaceCapabilitiesKHR != nullptr
            && known->vki.GetPhysicalDeviceSurfaceCapabilitiesKHR(known->physicalDevice, info.surface, &capabilities) == VK_SUCCESS)
            info.imageUsage |= capabilities.supportedUsageFlags
                               & (VK_IMAGE_USAGE_SAMPLED_BIT | VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT | VK_IMAGE_USAGE_TRANSFER_SRC_BIT
                                  | VK_IMAGE_USAGE_TRANSFER_DST_BIT);

        const VkFormat              formats[]  = {window.picture.format, window.picture.srgbFormat};
        VkImageFormatListCreateInfo formatList = {};
        formatList.sType                       = VK_STRUCTURE_TYPE_IMAGE_FORMAT_LIST_CREATE_INFO;
        formatList.viewFormatCount             = 2;
        formatList.pViewFormats                = formats;
        const bool ownsFormats                 = (info.flags & VK_SWAPCHAIN_CREATE_MUTABLE_FORMAT_BIT_KHR) != 0
                                 || findStructure(info.pNext, VK_STRUCTURE_TYPE_IMAGE_FORMAT_LIST_CREATE_INFO) != nullptr;
        if (known->supportsMutableFormat && !ownsFormats && formats[0] != formats[1])
        {
            formatList.pNext = info.pNext;
            info.pNext       = &formatList;
            info.flags |= VK_SWAPCHAIN_CREATE_MUTABLE_FORMAT_BIT_KHR;
            window.mutableFormat = true;
        }

        VkResult result = known->vkd.CreateSwapchainKHR(device, &info, pAllocator, pSwapchain);
        window.usage    = info.imageUsage;
        if (result < VK_SUCCESS && result != VK_ERROR_DEVICE_LOST && result != VK_ERROR_SURFACE_LOST_KHR)
        {
            window.usage         = pCreateInfo->imageUsage;
            window.mutableFormat = false;
            result               = known->vkd.CreateSwapchainKHR(device, pCreateInfo, pAllocator, pSwapchain);
        }
        if (result < VK_SUCCESS)
            return result;

        guarded("vkCreateSwapchainKHR", [&] {
            window.images = swapchainImages(*known, *pSwapchain);
            ControlLock              control(state().controlMutex);
            const auto               old      = known->renderers.find(pCreateInfo->oldSwapchain);
            const SwapchainRenderer* previous = old != known->renderers.end() ? old->second.get() : nullptr;
            known->renderers[*pSwapchain]     = std::make_unique<SwapchainRenderer>(known, window, previous);
            Logger::info("effects are ready for a " + std::to_string(window.picture.width) + "x" + std::to_string(window.picture.height)
                         + " window with " + std::to_string(window.images.size()) + " images");
        });
        return result;
    }

    VKAPI_ATTR void VKAPI_CALL vkBasalt_DestroySwapchainKHR(VkDevice device, VkSwapchainKHR swapchain, const VkAllocationCallbacks* pAllocator)
    {
        LogicalDevice* known = findDevice(device);
        if (known == nullptr)
            return;
        guarded("vkDestroySwapchainKHR", [&] {
            ControlLock control(state().controlMutex);
            known->renderers.erase(swapchain);
        });
        known->vkd.DestroySwapchainKHR(device, swapchain, pAllocator);
    }

    VKAPI_ATTR VkResult VKAPI_CALL vkBasalt_QueuePresentKHR(VkQueue queue, const VkPresentInfoKHR* pPresentInfo)
    {
        LogicalDevice* known = findDevice(queue);
        if (known == nullptr)
            return VK_ERROR_DEVICE_LOST;

        VkPresentInfoKHR         info = *pPresentInfo;
        std::vector<VkSemaphore> finished;
        if (!known->lost)
        {
            guarded("vkQueuePresentKHR", [&] {
                ControlLock  control(state().controlMutex);
                DeviceQueue* renderQueue = known->renderQueueFor(queue);
                if (renderQueue == nullptr)
                    return;
                std::vector<VkSemaphore> waits(pPresentInfo->pWaitSemaphores, pPresentInfo->pWaitSemaphores + pPresentInfo->waitSemaphoreCount);
                finished.reserve(pPresentInfo->swapchainCount);
                for (uint32_t i = 0; i < pPresentInfo->swapchainCount; i++)
                {
                    const auto renderer = known->renderers.find(pPresentInfo->pSwapchains[i]);
                    if (renderer == known->renderers.end() || !renderer->second)
                        continue;
                    const VkSemaphore semaphore = renderer->second->render(*renderQueue, pPresentInfo->pImageIndices[i], waits);
                    if (semaphore == VK_NULL_HANDLE)
                        continue;
                    finished.push_back(semaphore);
                    waits.clear();
                }
            });
        }
        if (!finished.empty())
        {
            info.waitSemaphoreCount = static_cast<uint32_t>(finished.size());
            info.pWaitSemaphores    = finished.data();
        }

        std::unique_lock<std::recursive_mutex> queueLock;
        DeviceQueue*                           presentQueue = known->guardsQueues ? known->findQueue(queue) : nullptr;
        if (presentQueue != nullptr)
            queueLock = std::unique_lock<std::recursive_mutex>(presentQueue->submissionMutex);
        const VkResult result = known->vkd.QueuePresentKHR(queue, &info);
        if (result == VK_ERROR_DEVICE_LOST)
            known->lost = true;
        return result;
    }

    namespace
    {
        template<typename Call>
        VkResult onGuardedQueue(VkQueue queue, Call call)
        {
            LogicalDevice* known = findDevice(queue);
            if (known == nullptr)
                return VK_ERROR_DEVICE_LOST;
            DeviceQueue* guard = known->guardsQueues ? known->findQueue(queue) : nullptr;
            if (guard == nullptr)
                return call(known->vkd);
            std::lock_guard<std::recursive_mutex> lock(guard->submissionMutex);
            return call(known->vkd);
        }
    } // namespace

    VKAPI_ATTR VkResult VKAPI_CALL vkBasalt_QueueSubmit(VkQueue queue, uint32_t submitCount, const VkSubmitInfo* pSubmits, VkFence fence)
    {
        return onGuardedQueue(queue, [&](const DeviceDispatch& vkd) { return vkd.QueueSubmit(queue, submitCount, pSubmits, fence); });
    }

    VKAPI_ATTR VkResult VKAPI_CALL vkBasalt_QueueSubmit2(VkQueue queue, uint32_t submitCount, const VkSubmitInfo2* pSubmits, VkFence fence)
    {
        return onGuardedQueue(queue, [&](const DeviceDispatch& vkd) { return vkd.QueueSubmit2(queue, submitCount, pSubmits, fence); });
    }

    VKAPI_ATTR VkResult VKAPI_CALL vkBasalt_QueueSubmit2KHR(VkQueue queue, uint32_t submitCount, const VkSubmitInfo2* pSubmits, VkFence fence)
    {
        return onGuardedQueue(queue, [&](const DeviceDispatch& vkd) { return vkd.QueueSubmit2KHR(queue, submitCount, pSubmits, fence); });
    }

    VKAPI_ATTR VkResult VKAPI_CALL vkBasalt_QueueWaitIdle(VkQueue queue)
    {
        return onGuardedQueue(queue, [&](const DeviceDispatch& vkd) { return vkd.QueueWaitIdle(queue); });
    }

    VKAPI_ATTR VkResult VKAPI_CALL vkBasalt_QueueBindSparse(VkQueue queue, uint32_t bindInfoCount, const VkBindSparseInfo* pBindInfo, VkFence fence)
    {
        return onGuardedQueue(queue, [&](const DeviceDispatch& vkd) { return vkd.QueueBindSparse(queue, bindInfoCount, pBindInfo, fence); });
    }

    VKAPI_ATTR VkResult VKAPI_CALL vkBasalt_CreateImage(VkDevice                     device,
                                                        const VkImageCreateInfo*     pCreateInfo,
                                                        const VkAllocationCallbacks* pAllocator,
                                                        VkImage*                     pImage)
    {
        LogicalDevice*    known = findDevice(device);
        VkImageCreateInfo info  = *pCreateInfo;
        if (!known->depthTracker || !known->depthTracker->prepareImage(info))
            return known->vkd.CreateImage(device, pCreateInfo, pAllocator, pImage);
        const VkResult result = known->vkd.CreateImage(device, &info, pAllocator, pImage);
        if (result < VK_SUCCESS)
            return known->vkd.CreateImage(device, pCreateInfo, pAllocator, pImage);
        guarded("vkCreateImage", [&] { known->depthTracker->imageCreated(*pImage, info); });
        return result;
    }

    VKAPI_ATTR void VKAPI_CALL vkBasalt_DestroyImage(VkDevice device, VkImage image, const VkAllocationCallbacks* pAllocator)
    {
        LogicalDevice* known = findDevice(device);
        if (known->depthTracker && image != VK_NULL_HANDLE)
            guarded("vkDestroyImage", [&] { known->depthTracker->releaseImage(image); });
        known->vkd.DestroyImage(device, image, pAllocator);
    }

    VKAPI_ATTR VkResult VKAPI_CALL vkBasalt_BindImageMemory(VkDevice device, VkImage image, VkDeviceMemory memory, VkDeviceSize memoryOffset)
    {
        LogicalDevice* known  = findDevice(device);
        const VkResult result = known->vkd.BindImageMemory(device, image, memory, memoryOffset);
        if (result == VK_SUCCESS && known->depthTracker)
            guarded("vkBindImageMemory", [&] { known->depthTracker->imageBound(image, memory); });
        return result;
    }

    namespace
    {
        VkResult bindImages(VkDevice device, uint32_t count, const VkBindImageMemoryInfo* infos, PFN_vkBindImageMemory2 DeviceDispatch::*function)
        {
            LogicalDevice* known  = findDevice(device);
            const VkResult result = (known->vkd.*function)(device, count, infos);
            if (result == VK_SUCCESS && known->depthTracker)
                guarded("vkBindImageMemory2", [&] {
                    for (uint32_t i = 0; i < count; i++)
                        if (infos[i].memory != VK_NULL_HANDLE)
                            known->depthTracker->imageBound(infos[i].image, infos[i].memory);
                });
            return result;
        }

        template<typename Attachment, typename Subpass>
        uint32_t keepDepth(std::vector<Attachment>& attachments, const Subpass* subpasses, uint32_t subpassCount)
        {
            uint32_t depth = VK_ATTACHMENT_UNUSED;
            for (uint32_t i = 0; i < subpassCount; i++)
            {
                const auto* reference = subpasses[i].pDepthStencilAttachment;
                if (reference == nullptr || reference->attachment >= attachments.size() || !isDepthFormat(attachments[reference->attachment].format))
                    continue;
                depth = reference->attachment;
                if (attachments[depth].storeOp == VK_ATTACHMENT_STORE_OP_DONT_CARE)
                    attachments[depth].storeOp = VK_ATTACHMENT_STORE_OP_STORE;
            }
            return depth;
        }

        template<typename Info, typename Create>
        VkResult createRenderPass(LogicalDevice& device, const Info& original, VkRenderPass* renderPass, Create create)
        {
            if (!device.depthTracker)
                return create(original);
            Info info        = original;
            auto attachments = std::vector(original.pAttachments, original.pAttachments + original.attachmentCount);
            const uint32_t depth  = keepDepth(attachments, original.pSubpasses, original.subpassCount);
            info.pAttachments     = attachments.data();
            const VkResult result = create(info);
            if (result == VK_SUCCESS && depth != VK_ATTACHMENT_UNUSED)
                guarded("vkCreateRenderPass", [&] {
                    const auto& attachment = attachments[depth];
                    device.depthTracker->renderPassCreated(*renderPass, depth, attachment.format, attachment.samples, attachment.finalLayout);
                });
            return result;
        }

        void beginRendering(VkCommandBuffer commandBuffer, const VkRenderingInfo& original, PFN_vkCmdBeginRendering DeviceDispatch::*function)
        {
            LogicalDevice*            known = findDevice(commandBuffer);
            VkRenderingInfo           info  = original;
            VkRenderingAttachmentInfo depth = {};
            if (known->depthTracker && original.pDepthAttachment != nullptr && original.pDepthAttachment->imageView != VK_NULL_HANDLE)
            {
                depth = *original.pDepthAttachment;
                if (depth.storeOp == VK_ATTACHMENT_STORE_OP_DONT_CARE)
                    depth.storeOp = VK_ATTACHMENT_STORE_OP_STORE;
                info.pDepthAttachment = &depth;
                guarded("vkCmdBeginRendering", [&] { known->depthTracker->renderingBegun(info); });
            }
            (known->vkd.*function)(commandBuffer, &info);
        }

        void beginRenderPass2(VkCommandBuffer                          commandBuffer,
                              const VkRenderPassBeginInfo*             begin,
                              const VkSubpassBeginInfo*                subpass,
                              PFN_vkCmdBeginRenderPass2 DeviceDispatch::*function)
        {
            LogicalDevice* known = findDevice(commandBuffer);
            if (known->depthTracker)
                guarded("vkCmdBeginRenderPass2", [&] { known->depthTracker->renderPassBegun(*begin); });
            (known->vkd.*function)(commandBuffer, begin, subpass);
        }
    } // namespace

    VKAPI_ATTR VkResult VKAPI_CALL vkBasalt_BindImageMemory2(VkDevice device, uint32_t count, const VkBindImageMemoryInfo* pInfos)
    {
        return bindImages(device, count, pInfos, &DeviceDispatch::BindImageMemory2);
    }

    VKAPI_ATTR VkResult VKAPI_CALL vkBasalt_BindImageMemory2KHR(VkDevice device, uint32_t count, const VkBindImageMemoryInfo* pInfos)
    {
        return bindImages(device, count, pInfos, &DeviceDispatch::BindImageMemory2KHR);
    }

    VKAPI_ATTR void VKAPI_CALL vkBasalt_FreeMemory(VkDevice device, VkDeviceMemory memory, const VkAllocationCallbacks* pAllocator)
    {
        LogicalDevice* known = findDevice(device);
        if (known->depthTracker && memory != VK_NULL_HANDLE)
            guarded("vkFreeMemory", [&] { known->depthTracker->releaseMemory(memory); });
        known->vkd.FreeMemory(device, memory, pAllocator);
    }

    VKAPI_ATTR VkResult VKAPI_CALL vkBasalt_CreateImageView(VkDevice                     device,
                                                            const VkImageViewCreateInfo* pCreateInfo,
                                                            const VkAllocationCallbacks* pAllocator,
                                                            VkImageView*                 pView)
    {
        LogicalDevice* known  = findDevice(device);
        const VkResult result = known->vkd.CreateImageView(device, pCreateInfo, pAllocator, pView);
        if (result == VK_SUCCESS && known->depthTracker && isDepthFormat(pCreateInfo->format))
            guarded("vkCreateImageView", [&] { known->depthTracker->viewCreated(*pView, pCreateInfo->image); });
        return result;
    }

    VKAPI_ATTR void VKAPI_CALL vkBasalt_DestroyImageView(VkDevice device, VkImageView imageView, const VkAllocationCallbacks* pAllocator)
    {
        LogicalDevice* known = findDevice(device);
        if (known->depthTracker && imageView != VK_NULL_HANDLE)
            guarded("vkDestroyImageView", [&] { known->depthTracker->viewDestroyed(imageView); });
        known->vkd.DestroyImageView(device, imageView, pAllocator);
    }

    VKAPI_ATTR VkResult VKAPI_CALL vkBasalt_CreateRenderPass(VkDevice                      device,
                                                             const VkRenderPassCreateInfo* pCreateInfo,
                                                             const VkAllocationCallbacks*  pAllocator,
                                                             VkRenderPass*                 pRenderPass)
    {
        LogicalDevice* known = findDevice(device);
        return createRenderPass(*known, *pCreateInfo, pRenderPass, [&](const VkRenderPassCreateInfo& info) {
            return known->vkd.CreateRenderPass(device, &info, pAllocator, pRenderPass);
        });
    }

    VKAPI_ATTR VkResult VKAPI_CALL vkBasalt_CreateRenderPass2(VkDevice                       device,
                                                              const VkRenderPassCreateInfo2* pCreateInfo,
                                                              const VkAllocationCallbacks*   pAllocator,
                                                              VkRenderPass*                  pRenderPass)
    {
        LogicalDevice* known = findDevice(device);
        return createRenderPass(*known, *pCreateInfo, pRenderPass, [&](const VkRenderPassCreateInfo2& info) {
            return known->vkd.CreateRenderPass2(device, &info, pAllocator, pRenderPass);
        });
    }

    VKAPI_ATTR VkResult VKAPI_CALL vkBasalt_CreateRenderPass2KHR(VkDevice                       device,
                                                                 const VkRenderPassCreateInfo2* pCreateInfo,
                                                                 const VkAllocationCallbacks*   pAllocator,
                                                                 VkRenderPass*                  pRenderPass)
    {
        LogicalDevice* known = findDevice(device);
        return createRenderPass(*known, *pCreateInfo, pRenderPass, [&](const VkRenderPassCreateInfo2& info) {
            return known->vkd.CreateRenderPass2KHR(device, &info, pAllocator, pRenderPass);
        });
    }

    VKAPI_ATTR void VKAPI_CALL vkBasalt_DestroyRenderPass(VkDevice device, VkRenderPass renderPass, const VkAllocationCallbacks* pAllocator)
    {
        LogicalDevice* known = findDevice(device);
        if (known->depthTracker && renderPass != VK_NULL_HANDLE)
            guarded("vkDestroyRenderPass", [&] { known->depthTracker->renderPassDestroyed(renderPass); });
        known->vkd.DestroyRenderPass(device, renderPass, pAllocator);
    }

    VKAPI_ATTR VkResult VKAPI_CALL vkBasalt_CreateFramebuffer(VkDevice                       device,
                                                              const VkFramebufferCreateInfo* pCreateInfo,
                                                              const VkAllocationCallbacks*   pAllocator,
                                                              VkFramebuffer*                 pFramebuffer)
    {
        LogicalDevice* known  = findDevice(device);
        const VkResult result = known->vkd.CreateFramebuffer(device, pCreateInfo, pAllocator, pFramebuffer);
        if (result == VK_SUCCESS && known->depthTracker)
            guarded("vkCreateFramebuffer", [&] { known->depthTracker->framebufferCreated(*pFramebuffer, *pCreateInfo); });
        return result;
    }

    VKAPI_ATTR void VKAPI_CALL vkBasalt_DestroyFramebuffer(VkDevice device, VkFramebuffer framebuffer, const VkAllocationCallbacks* pAllocator)
    {
        LogicalDevice* known = findDevice(device);
        if (known->depthTracker && framebuffer != VK_NULL_HANDLE)
            guarded("vkDestroyFramebuffer", [&] { known->depthTracker->framebufferDestroyed(framebuffer); });
        known->vkd.DestroyFramebuffer(device, framebuffer, pAllocator);
    }

    VKAPI_ATTR void VKAPI_CALL vkBasalt_CmdBeginRenderPass(VkCommandBuffer              commandBuffer,
                                                           const VkRenderPassBeginInfo* pBegin,
                                                           VkSubpassContents            contents)
    {
        LogicalDevice* known = findDevice(commandBuffer);
        if (known->depthTracker)
            guarded("vkCmdBeginRenderPass", [&] { known->depthTracker->renderPassBegun(*pBegin); });
        known->vkd.CmdBeginRenderPass(commandBuffer, pBegin, contents);
    }

    VKAPI_ATTR void VKAPI_CALL vkBasalt_CmdBeginRenderPass2(VkCommandBuffer              commandBuffer,
                                                            const VkRenderPassBeginInfo* pBegin,
                                                            const VkSubpassBeginInfo*    pSubpass)
    {
        beginRenderPass2(commandBuffer, pBegin, pSubpass, &DeviceDispatch::CmdBeginRenderPass2);
    }

    VKAPI_ATTR void VKAPI_CALL vkBasalt_CmdBeginRenderPass2KHR(VkCommandBuffer              commandBuffer,
                                                               const VkRenderPassBeginInfo* pBegin,
                                                               const VkSubpassBeginInfo*    pSubpass)
    {
        beginRenderPass2(commandBuffer, pBegin, pSubpass, &DeviceDispatch::CmdBeginRenderPass2KHR);
    }

    VKAPI_ATTR void VKAPI_CALL vkBasalt_CmdBeginRendering(VkCommandBuffer commandBuffer, const VkRenderingInfo* pRenderingInfo)
    {
        beginRendering(commandBuffer, *pRenderingInfo, &DeviceDispatch::CmdBeginRendering);
    }

    VKAPI_ATTR void VKAPI_CALL vkBasalt_CmdBeginRenderingKHR(VkCommandBuffer commandBuffer, const VkRenderingInfo* pRenderingInfo)
    {
        beginRendering(commandBuffer, *pRenderingInfo, &DeviceDispatch::CmdBeginRenderingKHR);
    }

    VKAPI_ATTR VkResult VKAPI_CALL vkBasalt_EnumerateInstanceLayerProperties(uint32_t* pPropertyCount, VkLayerProperties* pProperties)
    {
        if (pProperties == nullptr)
        {
            *pPropertyCount = 1;
            return VK_SUCCESS;
        }
        if (*pPropertyCount == 0)
            return VK_INCOMPLETE;
        *pPropertyCount = 1;
        *pProperties    = {};
        std::strcpy(pProperties->layerName, VKBASALT_NAME);
        std::strcpy(pProperties->description, "a post processing layer");
        pProperties->implementationVersion = 1;
        pProperties->specVersion           = VK_MAKE_VERSION(1, 2, 0);
        return VK_SUCCESS;
    }

    VKAPI_ATTR VkResult VKAPI_CALL vkBasalt_EnumerateDeviceLayerProperties(VkPhysicalDevice, uint32_t* pPropertyCount, VkLayerProperties* pProperties)
    {
        return vkBasalt_EnumerateInstanceLayerProperties(pPropertyCount, pProperties);
    }

    VKAPI_ATTR VkResult VKAPI_CALL vkBasalt_EnumerateInstanceExtensionProperties(const char* pLayerName, uint32_t* pPropertyCount, VkExtensionProperties*)
    {
        if (pLayerName == nullptr || std::strcmp(pLayerName, VKBASALT_NAME) != 0)
            return VK_ERROR_LAYER_NOT_PRESENT;
        *pPropertyCount = 0;
        return VK_SUCCESS;
    }

    VKAPI_ATTR VkResult VKAPI_CALL vkBasalt_EnumerateDeviceExtensionProperties(VkPhysicalDevice       physicalDevice,
                                                                               const char*            pLayerName,
                                                                               uint32_t*              pPropertyCount,
                                                                               VkExtensionProperties* pProperties)
    {
        const auto instance = findInstance(physicalDevice);
        if (instance && (pLayerName == nullptr || std::strcmp(pLayerName, VKBASALT_NAME) != 0))
            return instance->vki.EnumerateDeviceExtensionProperties(physicalDevice, pLayerName, pPropertyCount, pProperties);
        *pPropertyCount = 0;
        return VK_SUCCESS;
    }

    namespace
    {
        enum class Scope
        {
            Instance,
            Device,
            Depth,
            QueueGuard,
        };

        struct Hook
        {
            const char*        name;
            PFN_vkVoidFunction function;
            Scope              scope;
        };

#define HOOK(function, scope) \
    { \
        "vk" #function, reinterpret_cast<PFN_vkVoidFunction>(&vkBasalt_##function), scope \
    }

        const Hook hooks[] = {
            {"vkGetInstanceProcAddr", reinterpret_cast<PFN_vkVoidFunction>(&::vkBasalt_GetInstanceProcAddr), Scope::Instance},
            {"vkGetDeviceProcAddr", reinterpret_cast<PFN_vkVoidFunction>(&::vkBasalt_GetDeviceProcAddr), Scope::Instance},
            HOOK(EnumerateInstanceLayerProperties, Scope::Instance),
            HOOK(EnumerateInstanceExtensionProperties, Scope::Instance),
            HOOK(EnumerateDeviceLayerProperties, Scope::Instance),
            HOOK(EnumerateDeviceExtensionProperties, Scope::Instance),
            HOOK(CreateInstance, Scope::Instance),
            HOOK(DestroyInstance, Scope::Instance),
            HOOK(CreateDevice, Scope::Instance),
            HOOK(CreateXlibSurfaceKHR, Scope::Device),
            HOOK(CreateXcbSurfaceKHR, Scope::Device),
            HOOK(DestroyDevice, Scope::Device),
            HOOK(CreateSwapchainKHR, Scope::Device),
            HOOK(DestroySwapchainKHR, Scope::Device),
            HOOK(QueuePresentKHR, Scope::Device),
            HOOK(QueueSubmit, Scope::QueueGuard),
            HOOK(QueueSubmit2, Scope::QueueGuard),
            HOOK(QueueSubmit2KHR, Scope::QueueGuard),
            HOOK(QueueWaitIdle, Scope::QueueGuard),
            HOOK(QueueBindSparse, Scope::QueueGuard),
            HOOK(CreateImage, Scope::Depth),
            HOOK(DestroyImage, Scope::Depth),
            HOOK(BindImageMemory, Scope::Depth),
            HOOK(BindImageMemory2, Scope::Depth),
            HOOK(BindImageMemory2KHR, Scope::Depth),
            HOOK(FreeMemory, Scope::Depth),
            HOOK(CreateImageView, Scope::Depth),
            HOOK(DestroyImageView, Scope::Depth),
            HOOK(CreateRenderPass, Scope::Depth),
            HOOK(CreateRenderPass2, Scope::Depth),
            HOOK(CreateRenderPass2KHR, Scope::Depth),
            HOOK(DestroyRenderPass, Scope::Depth),
            HOOK(CreateFramebuffer, Scope::Depth),
            HOOK(DestroyFramebuffer, Scope::Depth),
            HOOK(CmdBeginRenderPass, Scope::Depth),
            HOOK(CmdBeginRenderPass2, Scope::Depth),
            HOOK(CmdBeginRenderPass2KHR, Scope::Depth),
            HOOK(CmdBeginRendering, Scope::Depth),
            HOOK(CmdBeginRenderingKHR, Scope::Depth),
        };
#undef HOOK

        const Hook* findHook(const char* name)
        {
            const auto found = std::find_if(std::begin(hooks), std::end(hooks), [name](const Hook& hook) { return std::strcmp(hook.name, name) == 0; });
            return found != std::end(hooks) ? found : nullptr;
        }
    } // namespace

    PFN_vkVoidFunction deviceFunction(VkDevice device, const char* name)
    {
        const Hook* hook = findHook(name);
        if (hook != nullptr && hook->scope == Scope::Instance)
            return hook->function;
        const LogicalDevice* known = findDevice(device);
        if (known == nullptr)
            return nullptr;
        const PFN_vkVoidFunction next = known->vkd.GetDeviceProcAddr(device, name);
        if (hook == nullptr || next == nullptr || (hook->scope == Scope::Depth && !known->depthTracker)
            || (hook->scope == Scope::QueueGuard && !known->guardsQueues))
            return next;
        return hook->function;
    }

    PFN_vkVoidFunction instanceFunction(VkInstance instance, const char* name)
    {
        const Hook* hook = findHook(name);
        if (hook != nullptr && hook->scope == Scope::Instance)
            return hook->function;
        const auto known = findInstance(instance);
        if (!known)
            return nullptr;
        const PFN_vkVoidFunction next = known->vki.GetInstanceProcAddr(instance, name);
        if (hook == nullptr || next == nullptr || (hook->scope == Scope::Depth && !EffectSession::instance().capturesDepth()))
            return next;
        return hook->function;
    }
} // namespace vkBasalt

extern "C"
{
    VK_BASALT_EXPORT PFN_vkVoidFunction VKAPI_CALL vkBasalt_GetDeviceProcAddr(VkDevice device, const char* pName)
    {
        vkBasalt::EffectSession::instance().initialize();
        return vkBasalt::deviceFunction(device, pName);
    }

    VK_BASALT_EXPORT PFN_vkVoidFunction VKAPI_CALL vkBasalt_GetInstanceProcAddr(VkInstance instance, const char* pName)
    {
        vkBasalt::EffectSession::instance().initialize();
        return vkBasalt::instanceFunction(instance, pName);
    }
}

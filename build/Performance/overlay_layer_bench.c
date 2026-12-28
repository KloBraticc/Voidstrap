#include <fcntl.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/mman.h>
#include <time.h>
#include <unistd.h>
#include <vulkan/vulkan.h>

#define MAX_EDGE 4096u
#define SLOT_BYTES ((size_t)MAX_EDGE * MAX_EDGE * 4u)
#define MAX_IMAGES 8
#define CHECK(call) \
	do { \
		VkResult outcome = (call); \
		if (outcome != VK_SUCCESS && outcome != VK_SUBOPTIMAL_KHR) { \
			fprintf(stderr, "%s failed: %d\n", #call, outcome); \
			exit(1); \
		} \
	} while (0)

typedef struct {
	uint32_t x, y, width, height;
} rect;

static uint32_t protocol = 1;
static uint32_t width = 1920, height = 1080;
static uint32_t *header;
static size_t header_bytes;
static uint32_t slot;
static uint32_t sequence;

static uint64_t now_ns(void)
{
	struct timespec ts;
	clock_gettime(CLOCK_MONOTONIC, &ts);
	return (uint64_t)ts.tv_sec * 1000000000ull + (uint64_t)ts.tv_nsec;
}

static int by_value(const void *a, const void *b)
{
	uint64_t x = *(const uint64_t *)a, y = *(const uint64_t *)b;
	return (x > y) - (x < y);
}

static double percentile(const uint64_t *sorted, size_t count, double fraction)
{
	if (!count)
		return 0;
	size_t index = (size_t)(fraction * (double)(count - 1) + 0.5);
	return (double)sorted[index] / 1000.0;
}

static void report(const char *name, uint64_t *values, size_t count)
{
	qsort(values, count, sizeof(uint64_t), by_value);
	double total = 0;
	for (size_t i = 0; i < count; i++)
		total += (double)values[i] / 1000.0;
	printf("\"%s\":{\"samples\":%zu,\"mean_us\":%.2f,\"p50_us\":%.2f,\"p95_us\":%.2f,\"p99_us\":%.2f,\"max_us\":%.2f}",
		name, count, count ? total / (double)count : 0, percentile(values, count, 0.5), percentile(values, count, 0.95),
		percentile(values, count, 0.99), percentile(values, count, 1.0));
}

static uint32_t pattern(uint32_t x, uint32_t y, uint32_t step)
{
	uint32_t alpha = 128u + ((x + step) & 63u);
	uint32_t shade = ((x ^ y) + step) % (alpha + 1u);
	return alpha << 24 | shade << 16 | shade << 8 | shade;
}

static void publish(rect area, uint32_t step)
{
	slot ^= 1u;
	uint32_t *pixels = (uint32_t *)((uint8_t *)header + header_bytes + slot * SLOT_BYTES);
	for (uint32_t y = 0; y < area.height; y++)
		for (uint32_t x = 0; x < area.width; x++)
			pixels[(size_t)(area.y + y) * width + area.x + x] = pattern(x, y, step);
	if (protocol == 2) {
		uint32_t *entry = header + 16 + slot * 12;
		memcpy(entry, &area, sizeof(area));
		memcpy(entry + 4, &area, sizeof(area));
		entry[8] = width;
		entry[9] = height;
	} else {
		header[4] = width;
		header[5] = height;
	}
	__atomic_thread_fence(__ATOMIC_SEQ_CST);
	header[3] = slot;
	__atomic_thread_fence(__ATOMIC_SEQ_CST);
	header[2] = ++sequence;
	header[6] = 1;
}

static char *create_shared(void)
{
	static char path[] = "/tmp/voidstrap-layer-bench-XXXXXX";
	int fd = mkstemp(path);
	header_bytes = protocol == 2 ? 160 : 64;
	size_t size = header_bytes + 3 * SLOT_BYTES;
	if (fd < 0 || ftruncate(fd, (off_t)size)) {
		perror("shared file");
		exit(1);
	}
	header = mmap(NULL, size, PROT_READ | PROT_WRITE, MAP_SHARED, fd, 0);
	close(fd);
	if (header == MAP_FAILED) {
		perror("mmap");
		exit(1);
	}
	header[0] = 0x564f5356u;
	header[1] = protocol;
	return path;
}

static uint32_t memory_type(VkPhysicalDevice physical, uint32_t bits, VkMemoryPropertyFlags flags)
{
	VkPhysicalDeviceMemoryProperties memory;
	vkGetPhysicalDeviceMemoryProperties(physical, &memory);
	for (uint32_t i = 0; i < memory.memoryTypeCount; i++)
		if ((bits & (1u << i)) && (memory.memoryTypes[i].propertyFlags & flags) == flags)
			return i;
	fprintf(stderr, "no memory type\n");
	exit(1);
}

int main(int argc, char **argv)
{
	const char *scenario = "hidden";
	const char *dump = NULL;
	uint32_t frames = 6000, every = 6;
	rect area = { 660, 960, 600, 96 };
	for (int i = 1; i + 1 < argc; i += 2) {
		if (!strcmp(argv[i], "--protocol")) protocol = (uint32_t)atoi(argv[i + 1]);
		else if (!strcmp(argv[i], "--scenario")) scenario = argv[i + 1];
		else if (!strcmp(argv[i], "--frames")) frames = (uint32_t)atoi(argv[i + 1]);
		else if (!strcmp(argv[i], "--every")) every = (uint32_t)atoi(argv[i + 1]);
		else if (!strcmp(argv[i], "--dump")) dump = argv[i + 1];
		else if (!strcmp(argv[i], "--area")) sscanf(argv[i + 1], "%u,%u,%u,%u", &area.x, &area.y, &area.width, &area.height);
		else { fprintf(stderr, "unknown option %s\n", argv[i]); return 2; }
	}
	int use_layer = strcmp(scenario, "off") != 0;
	int visible = !strcmp(scenario, "static") || !strcmp(scenario, "animated");
	int animated = !strcmp(scenario, "animated");
	int capture = !strcmp(scenario, "capture");
	char *path = create_shared();
	setenv("VOIDSTRAP_OVERLAY_SHM", path, 1);
	if (visible)
		publish(area, 0);
	header[7] = capture ? 1 : 0;

	const char *layers[] = { "VK_LAYER_VOIDSTRAP_overlay" };
	const char *instance_extensions[] = { "VK_KHR_surface", "VK_EXT_headless_surface" };
	VkApplicationInfo application = { .sType = VK_STRUCTURE_TYPE_APPLICATION_INFO, .apiVersion = VK_API_VERSION_1_3 };
	VkInstanceCreateInfo instance_info = { .sType = VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO, .pApplicationInfo = &application, .enabledLayerCount = use_layer ? 1u : 0u, .ppEnabledLayerNames = layers, .enabledExtensionCount = 2, .ppEnabledExtensionNames = instance_extensions };
	VkInstance instance;
	CHECK(vkCreateInstance(&instance_info, NULL, &instance));
	uint32_t count = 1;
	VkPhysicalDevice physical;
	VkResult found = vkEnumeratePhysicalDevices(instance, &count, &physical);
	if ((found != VK_SUCCESS && found != VK_INCOMPLETE) || !count) return 1;
	VkPhysicalDeviceProperties properties;
	vkGetPhysicalDeviceProperties(physical, &properties);

	PFN_vkCreateHeadlessSurfaceEXT create_surface = (PFN_vkCreateHeadlessSurfaceEXT)vkGetInstanceProcAddr(instance, "vkCreateHeadlessSurfaceEXT");
	VkHeadlessSurfaceCreateInfoEXT surface_info = { .sType = VK_STRUCTURE_TYPE_HEADLESS_SURFACE_CREATE_INFO_EXT };
	VkSurfaceKHR surface;
	CHECK(create_surface(instance, &surface_info, NULL, &surface));

	float priority = 1;
	VkDeviceQueueCreateInfo queue_info = { .sType = VK_STRUCTURE_TYPE_DEVICE_QUEUE_CREATE_INFO, .queueCount = 1, .pQueuePriorities = &priority };
	const char *device_extensions[] = { "VK_KHR_swapchain" };
	VkDeviceCreateInfo device_info = { .sType = VK_STRUCTURE_TYPE_DEVICE_CREATE_INFO, .queueCreateInfoCount = 1, .pQueueCreateInfos = &queue_info, .enabledExtensionCount = 1, .ppEnabledExtensionNames = device_extensions };
	VkDevice device;
	CHECK(vkCreateDevice(physical, &device_info, NULL, &device));
	VkQueue queue;
	vkGetDeviceQueue(device, 0, 0, &queue);
	VkSwapchainCreateInfoKHR swap_info = {
		.sType = VK_STRUCTURE_TYPE_SWAPCHAIN_CREATE_INFO_KHR, .surface = surface, .minImageCount = 4,
		.imageFormat = VK_FORMAT_B8G8R8A8_UNORM, .imageColorSpace = VK_COLOR_SPACE_SRGB_NONLINEAR_KHR,
		.imageExtent = { width, height }, .imageArrayLayers = 1,
		.imageUsage = VK_IMAGE_USAGE_TRANSFER_DST_BIT | VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT | VK_IMAGE_USAGE_TRANSFER_SRC_BIT,
		.preTransform = VK_SURFACE_TRANSFORM_IDENTITY_BIT_KHR, .compositeAlpha = VK_COMPOSITE_ALPHA_OPAQUE_BIT_KHR,
		.presentMode = VK_PRESENT_MODE_FIFO_KHR
	};
	VkSwapchainKHR swapchain;
	CHECK(vkCreateSwapchainKHR(device, &swap_info, NULL, &swapchain));
	uint32_t images = MAX_IMAGES;
	VkImage image[MAX_IMAGES];
	CHECK(vkGetSwapchainImagesKHR(device, swapchain, &images, image));
	VkCommandPoolCreateInfo pool_info = { .sType = VK_STRUCTURE_TYPE_COMMAND_POOL_CREATE_INFO, .flags = VK_COMMAND_POOL_CREATE_RESET_COMMAND_BUFFER_BIT };
	VkCommandPool pool;
	CHECK(vkCreateCommandPool(device, &pool_info, NULL, &pool));
	VkCommandBuffer commands[MAX_IMAGES + 1];
	VkCommandBufferAllocateInfo commands_info = { .sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO, .commandPool = pool, .commandBufferCount = MAX_IMAGES + 1 };
	CHECK(vkAllocateCommandBuffers(device, &commands_info, commands));
	VkSemaphore acquired[MAX_IMAGES], drawn[MAX_IMAGES];
	VkFence fence[MAX_IMAGES];
	VkSemaphoreCreateInfo semaphore_info = { .sType = VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO };
	VkFenceCreateInfo fence_info = { .sType = VK_STRUCTURE_TYPE_FENCE_CREATE_INFO, .flags = VK_FENCE_CREATE_SIGNALED_BIT };
	for (uint32_t i = 0; i < MAX_IMAGES; i++) {
		CHECK(vkCreateSemaphore(device, &semaphore_info, NULL, &acquired[i]));
		CHECK(vkCreateSemaphore(device, &semaphore_info, NULL, &drawn[i]));
		CHECK(vkCreateFence(device, &fence_info, NULL, &fence[i]));
	}

	uint64_t *plain = malloc(sizeof(uint64_t) * frames), *changed = malloc(sizeof(uint64_t) * frames), *whole = malloc(sizeof(uint64_t) * frames);
	size_t plain_count = 0, changed_count = 0, whole_count = 0;
	uint32_t warmup = frames / 10;
	uint32_t last = 0;
	uint64_t previous = now_ns();
	for (uint32_t frame = 0; frame < frames + warmup; frame++) {
		uint32_t turn = frame % images;
		CHECK(vkWaitForFences(device, 1, &fence[turn], VK_TRUE, UINT64_MAX));
		CHECK(vkResetFences(device, 1, &fence[turn]));
		uint32_t index;
		CHECK(vkAcquireNextImageKHR(device, swapchain, UINT64_MAX, acquired[turn], VK_NULL_HANDLE, &index));
		VkCommandBuffer record = commands[turn];
		VkCommandBufferBeginInfo begin = { .sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO, .flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT };
		CHECK(vkBeginCommandBuffer(record, &begin));
		VkImageSubresourceRange range = { VK_IMAGE_ASPECT_COLOR_BIT, 0, 1, 0, 1 };
		VkImageMemoryBarrier barrier = { .sType = VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER, .dstAccessMask = VK_ACCESS_TRANSFER_WRITE_BIT, .newLayout = VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, .image = image[index], .subresourceRange = range };
		vkCmdPipelineBarrier(record, VK_PIPELINE_STAGE_TRANSFER_BIT, VK_PIPELINE_STAGE_TRANSFER_BIT, 0, 0, NULL, 0, NULL, 1, &barrier);
		VkClearColorValue color = { .float32 = { 0.25f, 0.5f, 0.75f, 1 } };
		vkCmdClearColorImage(record, image[index], VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, &color, 1, &range);
		barrier.srcAccessMask = VK_ACCESS_TRANSFER_WRITE_BIT;
		barrier.dstAccessMask = 0;
		barrier.oldLayout = VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL;
		barrier.newLayout = VK_IMAGE_LAYOUT_PRESENT_SRC_KHR;
		vkCmdPipelineBarrier(record, VK_PIPELINE_STAGE_TRANSFER_BIT, VK_PIPELINE_STAGE_BOTTOM_OF_PIPE_BIT, 0, 0, NULL, 0, NULL, 1, &barrier);
		CHECK(vkEndCommandBuffer(record));
		VkPipelineStageFlags stage = VK_PIPELINE_STAGE_TRANSFER_BIT;
		VkSubmitInfo submit = { .sType = VK_STRUCTURE_TYPE_SUBMIT_INFO, .waitSemaphoreCount = 1, .pWaitSemaphores = &acquired[turn], .pWaitDstStageMask = &stage, .commandBufferCount = 1, .pCommandBuffers = &record, .signalSemaphoreCount = 1, .pSignalSemaphores = &drawn[index] };
		CHECK(vkQueueSubmit(queue, 1, &submit, fence[turn]));
		int upload = animated && frame % every == 0;
		uint64_t publish_started = now_ns();
		if (upload)
			publish(area, frame);
		uint64_t publishing = now_ns() - publish_started;
		VkPresentInfoKHR present = { .sType = VK_STRUCTURE_TYPE_PRESENT_INFO_KHR, .waitSemaphoreCount = 1, .pWaitSemaphores = &drawn[index], .swapchainCount = 1, .pSwapchains = &swapchain, .pImageIndices = &index };
		uint64_t started = now_ns();
		CHECK(vkQueuePresentKHR(queue, &present));
		uint64_t finished = now_ns();
		last = index;
		if (frame >= warmup) {
			if (upload)
				changed[changed_count++] = finished - started;
			else
				plain[plain_count++] = finished - started;
			whole[whole_count++] = finished - previous - publishing;
		}
		previous = finished;
	}
	CHECK(vkDeviceWaitIdle(device));

	if (dump) {
		VkBufferCreateInfo buffer_info = { .sType = VK_STRUCTURE_TYPE_BUFFER_CREATE_INFO, .size = (VkDeviceSize)width * height * 4, .usage = VK_BUFFER_USAGE_TRANSFER_DST_BIT };
		VkBuffer buffer;
		CHECK(vkCreateBuffer(device, &buffer_info, NULL, &buffer));
		VkMemoryRequirements needs;
		vkGetBufferMemoryRequirements(device, buffer, &needs);
		VkMemoryAllocateInfo allocate = { .sType = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO, .allocationSize = needs.size, .memoryTypeIndex = memory_type(physical, needs.memoryTypeBits, VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT | VK_MEMORY_PROPERTY_HOST_COHERENT_BIT | VK_MEMORY_PROPERTY_HOST_CACHED_BIT) };
		VkDeviceMemory memory;
		CHECK(vkAllocateMemory(device, &allocate, NULL, &memory));
		CHECK(vkBindBufferMemory(device, buffer, memory, 0));
		void *mapped;
		CHECK(vkMapMemory(device, memory, 0, VK_WHOLE_SIZE, 0, &mapped));
		VkCommandBuffer record = commands[MAX_IMAGES];
		VkCommandBufferBeginInfo begin = { .sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO };
		CHECK(vkBeginCommandBuffer(record, &begin));
		VkImageMemoryBarrier barrier = { .sType = VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER, .srcAccessMask = VK_ACCESS_MEMORY_WRITE_BIT, .dstAccessMask = VK_ACCESS_TRANSFER_READ_BIT, .oldLayout = VK_IMAGE_LAYOUT_PRESENT_SRC_KHR, .newLayout = VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL, .image = image[last], .subresourceRange = { VK_IMAGE_ASPECT_COLOR_BIT, 0, 1, 0, 1 } };
		vkCmdPipelineBarrier(record, VK_PIPELINE_STAGE_ALL_COMMANDS_BIT, VK_PIPELINE_STAGE_TRANSFER_BIT, 0, 0, NULL, 0, NULL, 1, &barrier);
		VkBufferImageCopy region = { .imageSubresource = { VK_IMAGE_ASPECT_COLOR_BIT, 0, 0, 1 }, .imageExtent = { width, height, 1 } };
		vkCmdCopyImageToBuffer(record, image[last], VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL, buffer, 1, &region);
		CHECK(vkEndCommandBuffer(record));
		VkSubmitInfo submit = { .sType = VK_STRUCTURE_TYPE_SUBMIT_INFO, .commandBufferCount = 1, .pCommandBuffers = &record };
		CHECK(vkQueueSubmit(queue, 1, &submit, VK_NULL_HANDLE));
		CHECK(vkQueueWaitIdle(queue));
		FILE *file = fopen(dump, "wb");
		if (!file || fwrite(mapped, 4, (size_t)width * height, file) != (size_t)width * height) return 1;
		fclose(file);
	}

	printf("{\"device\":\"%s\",\"protocol\":%u,\"scenario\":\"%s\",\"area\":[%u,%u,%u,%u],\"captures\":%u,", properties.deviceName, protocol, scenario, area.x, area.y, area.width, area.height, header[14]);
	report("present_unchanged", plain, plain_count);
	printf(",");
	report("present_changed", changed, changed_count);
	printf(",");
	report("frame", whole, whole_count);
	printf("}\n");
	unlink(path);
	return 0;
}

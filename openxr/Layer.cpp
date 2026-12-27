#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#define XR_USE_GRAPHICS_API_D3D11
#include <windows.h>
#include <d3d11.h>
#include <wrl/client.h>
#include <openxr/openxr.h>
#include <openxr/openxr_platform.h>
#include <openxr/openxr_loader_negotiation.h>

#include <algorithm>
#include <array>
#include <atomic>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <cwchar>
#include <memory>
#include <mutex>
#include <new>
#include <unordered_map>
#include <utility>
#include <vector>

namespace {

constexpr char LayerName[] = "XR_APILAYER_LAPDANCE_telemetry";
constexpr wchar_t HudName[] = L"Local\\LapDance.OpenXR.Surface.3";
constexpr wchar_t WindowName[] = L"Local\\LapDance.OpenXR.Window.3";
constexpr wchar_t LayoutName[] = L"Local\\LapDance.OpenXR.Layout.3";
constexpr wchar_t MouseName[] = L"Local\\LapDance.OpenXR.Mouse.3";
constexpr wchar_t EditsName[] = L"Local\\LapDance.OpenXR.Edits.3";
constexpr uint32_t HeartbeatTimeout = 1800;
constexpr size_t MaxLayers = 128;

// Pixels are little-endian BGRA with straight alpha. The publisher brackets each
// change with an odd/even sequence and refreshes the clock independently.
struct SurfaceHeader {
    volatile uint32_t sequence;
    volatile uint32_t heartbeat;
    volatile uint32_t width;
    volatile uint32_t height;
};
static_assert(sizeof(SurfaceHeader) == 16);
struct Placement {
    float x, y, distance, width;
    bool Valid() const {
        return std::abs(x) <= 3 && std::abs(y) <= 2 && distance >= .45f &&
               distance <= 4 && width >= .15f && width <= 2.5f;
    }
};
struct Layout {
    uint32_t anchor;
    Placement hud, window;
};
struct LayoutHeader {
    volatile uint32_t sequence;
    Layout layout;
};
static_assert(sizeof(LayoutHeader) == 40);

struct Frame {
    uint32_t seq = 0, width = 0, height = 0;
    std::vector<uint32_t> pixels;
};

class SharedView {
public:
    ~SharedView() {
        if (view_) UnmapViewOfFile(view_);
        if (mapping_) CloseHandle(mapping_);
    }

    void* Open(const wchar_t* name, size_t bytes, DWORD access = FILE_MAP_READ) {
        const DWORD now = GetTickCount();
        if (!view_) {
            if (retry_ && now - lastAttempt_ < 500) return nullptr;
            retry_ = true;
            lastAttempt_ = now;
            mapping_ = OpenFileMappingW(access, FALSE, name);
            if (!mapping_) return nullptr;
            view_ = MapViewOfFile(mapping_, access, 0, 0, bytes);
            if (!view_) {
                CloseHandle(mapping_);
                mapping_ = nullptr;
            }
        }
        return view_;
    }

private:
    HANDLE mapping_ = nullptr;
    void* view_ = nullptr;
    DWORD lastAttempt_ = 0;
    bool retry_ = false;
};

#include "PanelInteraction.h"

class SharedSurface {
public:
    bool Read(const wchar_t* name, uint32_t maxWidth, uint32_t maxHeight, Frame& frame, bool& changed) {
        changed = false;
        const auto view = static_cast<const SurfaceHeader*>(
            mapping_.Open(name, sizeof(SurfaceHeader) + size_t(maxWidth) * maxHeight * sizeof(uint32_t)));
        if (!view) return false;
        const uint32_t heartbeat = view->heartbeat;
        if (!heartbeat || GetTickCount() - heartbeat > HeartbeatTimeout) return false;
        const auto sequence = view->sequence;
        if (sequence & 1) return frame.width != 0;
        MemoryBarrier();
        const auto width = view->width;
        const auto height = view->height;
        if (!width || !height || width > maxWidth || height > maxHeight) return false;
        if (sequence == frame.seq && frame.width == width && frame.height == height) return true;
        // Read into a separate buffer so a concurrent write never replaces the
        // last complete frame uploaded to the runtime.
        scratch_.resize(size_t(width) * height);
        std::memcpy(scratch_.data(), view + 1, scratch_.size() * sizeof(uint32_t));
        MemoryBarrier();
        if (view->sequence != sequence) return frame.width != 0;
        frame.pixels.swap(scratch_);
        frame.seq = sequence;
        frame.width = width;
        frame.height = height;
        changed = true;
        return true;
    }

private:
    SharedView mapping_;
    std::vector<uint32_t> scratch_;
};

template<typename T>
T Resolve(PFN_xrGetInstanceProcAddr getProc, XrInstance instance, const char* name) {
    PFN_xrVoidFunction value = nullptr;
    return XR_SUCCEEDED(getProc(instance, name, &value)) ? reinterpret_cast<T>(value) : nullptr;
}

struct Instance {
    explicit Instance(XrInstance value, PFN_xrGetInstanceProcAddr next, bool inRacingSim)
        : handle(value), getProc(next), racingSim(inRacingSim) {}

    template<typename T>
    T Function(const char* name) const { return Resolve<T>(getProc, handle, name); }

    XrInstance handle;
    PFN_xrGetInstanceProcAddr getProc;
    bool racingSim;
};

struct TextureCalls {
    explicit TextureCalls(const Instance& instance)
        : create(instance.Function<PFN_xrCreateSwapchain>("xrCreateSwapchain")),
          formats(instance.Function<PFN_xrEnumerateSwapchainFormats>("xrEnumerateSwapchainFormats")),
          images(instance.Function<PFN_xrEnumerateSwapchainImages>("xrEnumerateSwapchainImages")),
          acquire(instance.Function<PFN_xrAcquireSwapchainImage>("xrAcquireSwapchainImage")),
          wait(instance.Function<PFN_xrWaitSwapchainImage>("xrWaitSwapchainImage")),
          release(instance.Function<PFN_xrReleaseSwapchainImage>("xrReleaseSwapchainImage")) {}
    bool Available() const { return create && formats && images && acquire && wait && release; }
    PFN_xrCreateSwapchain create;
    PFN_xrEnumerateSwapchainFormats formats;
    PFN_xrEnumerateSwapchainImages images;
    PFN_xrAcquireSwapchainImage acquire;
    PFN_xrWaitSwapchainImage wait;
    PFN_xrReleaseSwapchainImage release;
};

class SurfaceQuad {
public:
    SurfaceQuad(XrSession handle, const TextureCalls& api, const wchar_t* name, uint32_t maxWidth, uint32_t maxHeight)
        : handle(handle), api(api), name(name), maxWidth(maxWidth), maxHeight(maxHeight) {}

    bool ReadFrame() {
        if (failed) return false;
        return surface.Read(name, maxWidth, maxHeight, frame, changed);
    }

    float AspectHeight() const {
        if (uploaded) return static_cast<float>(uploadedHeight) / uploadedWidth;
        return frame.width ? static_cast<float>(frame.height) / frame.width : 0;
    }

    bool PreparePointer() {
        if (failed) return false;
        if (frame.width) return true;
        frame = {1, maxWidth, maxHeight, std::vector<uint32_t>(size_t(maxWidth) * maxHeight)};
        const XrVector2f directions[] = {{1, 0}, {0, 1}, {.7071f, -.7071f}, {.7071f, .7071f}};
        for (uint32_t y = 0; y < maxHeight; ++y) {
            const uint32_t tile = y / maxWidth;
            for (uint32_t x = 0; x < maxWidth; ++x) {
                const float px = x + .5f - maxWidth / 2.0f;
                const float py = y % maxWidth + .5f - maxWidth / 2.0f;
                if (tile == 0) {
                    const float radius = std::hypot(px, py);
                    if (radius < 13) frame.pixels[y * maxWidth + x] = radius < 9 ? 0xffffffffu : 0xff15181cu;
                    continue;
                }
                const auto dir = directions[tile - 1];
                // Dot product places every arrow in the same local coordinates.
                const float along = std::abs(dir.x * px + dir.y * py);
                const float across = std::abs(dir.x * py - dir.y * px);
                const float shaft = std::hypot(std::max(0.0f, along - 11), across);
                const float t = std::clamp((along - across - 4) / 14, 0.0f, 1.0f);
                const float head = std::hypot(along - (4 + 7 * t), across - (7 - 7 * t));
                const float distance = std::min(shaft, head);
                if (distance < 3.3f) frame.pixels[y * maxWidth + x] = distance < 1.8f ? 0xffffffffu : 0xff15181cu;
            }
        }
        return true;
    }

    bool Compose(XrCompositionLayerQuad& quad, XrSpace space, const XrPosef& anchor,
                 const Placement& placement, ID3D11DeviceContext* context, uint32_t tile = 0) {
        if (!swapchain && !CreateResources()) {
            failed = true;
            return false;
        }
        if (changed || !uploaded || uploadedSequence != frame.seq) Upload(context);
        if (!uploaded) return false;
        quad.type = XR_TYPE_COMPOSITION_LAYER_QUAD;
        quad.layerFlags = XR_COMPOSITION_LAYER_BLEND_TEXTURE_SOURCE_ALPHA_BIT |
                          XR_COMPOSITION_LAYER_UNPREMULTIPLIED_ALPHA_BIT;
        quad.space = space;
        quad.eyeVisibility = XR_EYE_VISIBILITY_BOTH;
        quad.subImage.swapchain = swapchain;
        const uint32_t height = name ? uploadedHeight : uploadedWidth;
        quad.subImage.imageRect.offset.y = static_cast<int32_t>(tile * height);
        quad.subImage.imageRect.extent = { static_cast<int32_t>(uploadedWidth), static_cast<int32_t>(height) };
        const float sinYaw = 2 * anchor.orientation.y * anchor.orientation.w;
        const float cosYaw = 1 - 2 * anchor.orientation.y * anchor.orientation.y;
        quad.pose.orientation = anchor.orientation;
        quad.pose.position = {
            anchor.position.x + cosYaw * placement.x - sinYaw * placement.distance,
            anchor.position.y + placement.y,
            anchor.position.z - sinYaw * placement.x - cosYaw * placement.distance
        };
        quad.size.width = placement.width;
        quad.size.height = placement.width * static_cast<float>(height) / static_cast<float>(uploadedWidth);
        return true;
    }

private:
    bool CreateResources() {
        uint32_t count = 0;
        if (XR_FAILED(api.formats(handle, 0, &count, nullptr)) || !count || count > 128) return false;
        std::vector<int64_t> formats(count);
        if (XR_FAILED(api.formats(handle, count, &count, formats.data()))) return false;
        for (const auto candidate : { DXGI_FORMAT_B8G8R8A8_UNORM_SRGB, DXGI_FORMAT_R8G8B8A8_UNORM_SRGB,
                                     DXGI_FORMAT_B8G8R8A8_UNORM, DXGI_FORMAT_R8G8B8A8_UNORM }) {
            for (const auto reported : formats) {
                if (reported == candidate) { format = candidate; break; }
            }
            if (format != DXGI_FORMAT_UNKNOWN) break;
        }
        if (format == DXGI_FORMAT_UNKNOWN) return false;
        XrSwapchainCreateInfo texture{};
        texture.type = XR_TYPE_SWAPCHAIN_CREATE_INFO;
        texture.usageFlags = XR_SWAPCHAIN_USAGE_COLOR_ATTACHMENT_BIT | XR_SWAPCHAIN_USAGE_TRANSFER_DST_BIT;
        texture.format = format;
        texture.sampleCount = texture.faceCount = texture.arraySize = texture.mipCount = 1;
        texture.width = maxWidth;
        texture.height = maxHeight;
        if (XR_FAILED(api.create(handle, &texture, &swapchain))) return false;
        if (XR_FAILED(api.images(swapchain, 0, &count, nullptr)) || !count || count > 32) return false;
        images.resize(count);
        for (auto& image : images) image.type = XR_TYPE_SWAPCHAIN_IMAGE_D3D11_KHR;
        return XR_SUCCEEDED(api.images(swapchain, count, &count, reinterpret_cast<XrSwapchainImageBaseHeader*>(images.data())));
    }

    void ConvertPixels() {
        const bool rgba = format == DXGI_FORMAT_R8G8B8A8_UNORM_SRGB || format == DXGI_FORMAT_R8G8B8A8_UNORM;
        const bool linear = format == DXGI_FORMAT_R8G8B8A8_UNORM || format == DXGI_FORMAT_B8G8R8A8_UNORM;
        if (!rgba && !linear) return;
        static const auto toLinear = [] {
            std::array<uint32_t, 256> result{};
            for (size_t i = 0; i < result.size(); i++) {
                const double value = static_cast<double>(i) / 255.0;
                result[i] = static_cast<uint32_t>(std::lround(255 * (value <= .04045 ? value / 12.92 :
                    std::pow((value + .055) / 1.055, 2.4))));
            }
            return result;
        }();
        for (auto& pixel : frame.pixels) {
            auto b = pixel & 255, g = (pixel >> 8) & 255, r = (pixel >> 16) & 255;
            if (linear) { b = toLinear[b]; g = toLinear[g]; r = toLinear[r]; }
            pixel = (pixel & 0xff000000u) | (g << 8) | (rgba ? (b << 16) | r : (r << 16) | b);
        }
    }

    bool Upload(ID3D11DeviceContext* context) {
        if (!acquired) {
            XrSwapchainImageAcquireInfo acquire{};
            acquire.type = XR_TYPE_SWAPCHAIN_IMAGE_ACQUIRE_INFO;
            if (XR_FAILED(api.acquire(swapchain, &acquire, &imageIndex))) return false;
            acquired = true;
        }
        XrSwapchainImageWaitInfo wait{};
        wait.type = XR_TYPE_SWAPCHAIN_IMAGE_WAIT_INFO;
        wait.timeout = 0; // A busy compositor must not block the simulator's frame.
        const XrResult waited = api.wait(swapchain, &wait);
        if (waited == XR_TIMEOUT_EXPIRED) return false;
        if (XR_FAILED(waited) || imageIndex >= images.size() || !images[imageIndex].texture) {
            failed = true;
            uploaded = false;
            return false;
        }
        ConvertPixels();
        const D3D11_BOX area = { 0, 0, 0, frame.width, frame.height, 1 };
        context->UpdateSubresource(images[imageIndex].texture, 0, &area, frame.pixels.data(), frame.width * 4, 0);
        XrSwapchainImageReleaseInfo release{};
        release.type = XR_TYPE_SWAPCHAIN_IMAGE_RELEASE_INFO;
        if (XR_FAILED(api.release(swapchain, &release))) {
            failed = true;
            uploaded = false;
            return false;
        }
        acquired = false;
        uploaded = true;
        uploadedSequence = frame.seq;
        uploadedWidth = frame.width;
        uploadedHeight = frame.height;
        return true;
    }

    SharedSurface surface;
    Frame frame;
    const XrSession handle;
    const TextureCalls& api;
    const wchar_t* name;
    uint32_t maxWidth, maxHeight;
    XrSwapchain swapchain = XR_NULL_HANDLE;
    DXGI_FORMAT format = DXGI_FORMAT_UNKNOWN;
    std::vector<XrSwapchainImageD3D11KHR> images;
    uint32_t imageIndex = 0, uploadedSequence = 0, uploadedWidth = 0, uploadedHeight = 0;
    bool uploaded = false, acquired = false, changed = false, failed = false;
};

struct Session {
    Session(std::shared_ptr<Instance> parent, XrSession value, const XrSessionCreateInfo& create)
        : instance(std::move(parent)), handle(value), textures(*instance),
          hud(value, textures, HudName, 1152, 704), window(value, textures, WindowName, 1440, 1000),
          pointer(value, textures, nullptr, 32, 32 * static_cast<uint32_t>(PointerIcon::Count)) {
        endFrame = instance->Function<PFN_xrEndFrame>("xrEndFrame");
        destroySession = instance->Function<PFN_xrDestroySession>("xrDestroySession");
        for (auto binding = static_cast<const XrBaseInStructure*>(create.next); binding; binding = binding->next) {
            if (binding->type != XR_TYPE_GRAPHICS_BINDING_D3D11_KHR) continue;
            const auto d3d = reinterpret_cast<const XrGraphicsBindingD3D11KHR*>(binding);
            if (d3d->device) d3d->device->GetImmediateContext(context.GetAddressOf());
            break;
        }
        if (!context) return;
        const auto getProperties = instance->Function<PFN_xrGetSystemProperties>("xrGetSystemProperties");
        XrSystemProperties system{};
        system.type = XR_TYPE_SYSTEM_PROPERTIES;
        if (getProperties && XR_SUCCEEDED(getProperties(instance->handle, create.systemId, &system)))
            maxLayers = system.graphicsProperties.maxLayerCount;
        createSpace = instance->Function<PFN_xrCreateReferenceSpace>("xrCreateReferenceSpace");
        locateSpace = instance->Function<PFN_xrLocateSpace>("xrLocateSpace");
        available = maxLayers >= 2 && createSpace && locateSpace && textures.Available();
    }

    uint32_t Quads(XrTime time, uint32_t remaining, XrCompositionLayerQuad* output) {
        const bool showHud = hud.ReadFrame();
        const bool showWindow = remaining > (showHud ? 1u : 0u) && window.ReadFrame();
        if ((!showHud && !showWindow) || !ReadLayout() || !AnchorToLocal(time)) return 0;
        const float hudAspect = showHud ? hud.AspectHeight() : 0;
        const float windowAspect = showWindow ? window.AspectHeight() : 0;
        bool showPointer = false;
        MouseSample input{};
        if (mouse.Read(input)) {
            const bool center = mouse.NeedsCenter(input);
            if (!input.active && !center) {
                mouse.EndGesture(input);
            } else {
                XrPosef head{};
                if (LocateHead(time, head)) {
                    if (center && SetAnchor(head)) {
                        mouse.Center(input, layout, hudAspect, windowAspect);
                        mouse.Publish(layout, revision);
                    } else if (!center && input.active) {
                        if (mouse.Move(input, layout, anchor, head, hudAspect, windowAspect))
                            mouse.Publish(layout, revision);
                        showPointer = true;
                    }
                }
            }
        } else mouse.CancelDrag();
        uint32_t count = 0;
        if (showHud && hud.Compose(output[count], local, anchor, layout.hud, context.Get())) count++;
        if (showWindow && window.Compose(output[count], local, anchor, layout.window, context.Get())) count++;
        if (showPointer && count && count < remaining && pointer.PreparePointer()) {
            XrPosef origin{};
            origin.orientation.w = 1;
            if (pointer.Compose(output[count], view, origin, mouse.Pointer(), context.Get(), mouse.PointerTile())) count++;
        }
        return count;
    }

    std::shared_ptr<Instance> instance;
    XrSession handle;
    std::mutex mutex;
    PFN_xrEndFrame endFrame = nullptr;
    PFN_xrDestroySession destroySession = nullptr;
    uint32_t maxLayers = 0;
    bool available = false;

private:
    bool ReadLayout() {
        const auto config = static_cast<const LayoutHeader*>(placements.Open(LayoutName, sizeof(LayoutHeader)));
        if (!config) return false;
        const uint32_t sequence = config->sequence;
        if ((sequence & 1) || (haveLayout && sequence == revision)) return haveLayout;
        MemoryBarrier();
        const Layout next = config->layout;
        MemoryBarrier();
        if (config->sequence == sequence && next.hud.Valid() && next.window.Valid()) {
            layout = next;
            haveLayout = true;
            revision = sequence;
            mouse.CancelDrag();
        }
        return haveLayout;
    }

    bool AnchorToLocal(XrTime time) {
        if (anchored && anchorId == layout.anchor) return true;
        if (!local) {
            XrReferenceSpaceCreateInfo reference{};
            reference.type = XR_TYPE_REFERENCE_SPACE_CREATE_INFO;
            reference.poseInReferenceSpace.orientation.w = 1;
            reference.referenceSpaceType = XR_REFERENCE_SPACE_TYPE_LOCAL;
            if (XR_FAILED(createSpace(handle, &reference, &local))) { available = false; return false; }
            reference.referenceSpaceType = XR_REFERENCE_SPACE_TYPE_VIEW;
            if (XR_FAILED(createSpace(handle, &reference, &view))) { available = false; return false; }
        }
        XrPosef head{};
        if (!LocateHead(time, head) || !SetAnchor(head)) return false;
        anchorId = layout.anchor;
        anchored = true;
        return true;
    }

    bool LocateHead(XrTime time, XrPosef& pose) const {
        XrSpaceLocation head{};
        head.type = XR_TYPE_SPACE_LOCATION;
        constexpr auto valid = XR_SPACE_LOCATION_POSITION_VALID_BIT | XR_SPACE_LOCATION_ORIENTATION_VALID_BIT;
        if (XR_FAILED(locateSpace(view, local, time, &head)) || (head.locationFlags & valid) != valid) return false;
        pose = head.pose;
        return true;
    }

    bool SetAnchor(const XrPosef& head) {
        const auto q = head.orientation;
        const float forwardX = -(2 * (q.x * q.z + q.w * q.y));
        const float forwardZ = -(1 - 2 * (q.x * q.x + q.y * q.y));
        if (std::hypot(forwardX, forwardZ) < .1f) return false;
        const float yaw = std::atan2(-forwardX, -forwardZ) / 2;
        anchor.orientation = { 0, std::sin(yaw), 0, std::cos(yaw) };
        anchor.position = head.position;
        return true;
    }

    const TextureCalls textures;
    SurfaceQuad hud, window, pointer;
    SharedView placements;
    PanelInteraction mouse;
    Layout layout{};
    XrPosef anchor{};
    uint32_t anchorId = 0, revision = 0;
    bool anchored = false, haveLayout = false;
    XrSpace local = XR_NULL_HANDLE, view = XR_NULL_HANDLE;
    Microsoft::WRL::ComPtr<ID3D11DeviceContext> context;
    PFN_xrCreateReferenceSpace createSpace = nullptr;
    PFN_xrLocateSpace locateSpace = nullptr;
};

std::mutex dispatchMutex;
std::unordered_map<XrInstance, std::shared_ptr<Instance>> instances;
std::unordered_map<XrSession, std::shared_ptr<Session>> sessions;
std::atomic<PFN_xrGetInstanceProcAddr> nullInstanceProc{nullptr};

template<typename Map, typename Handle>
typename Map::mapped_type Lookup(const Map& map, Handle handle) {
    const std::lock_guard<std::mutex> lock(dispatchMutex);
    const auto entry = map.find(handle);
    return entry == map.end() ? nullptr : entry->second;
}

XrResult XRAPI_CALL LayerEndFrame(XrSession session, const XrFrameEndInfo* info) {
    const auto state = Lookup(sessions, session);
    if (!state || !state->endFrame) return XR_ERROR_HANDLE_INVALID;
    const std::lock_guard<std::mutex> lock(state->mutex);
    if (!state->available || !info || !info->layers || !info->layerCount ||
        info->layerCount >= state->maxLayers || info->layerCount >= MaxLayers)
        return state->endFrame(session, info);

    XrCompositionLayerQuad quads[3]{};
    uint32_t extra = 0;
    const auto remaining = std::min(state->maxLayers, static_cast<uint32_t>(MaxLayers)) - info->layerCount;
    try { extra = state->Quads(info->displayTime, remaining, quads); }
    catch (const std::bad_alloc&) { state->available = false; }
    if (!extra) return state->endFrame(session, info);

    std::array<const XrCompositionLayerBaseHeader*, MaxLayers> layers;
    std::memcpy(layers.data(), info->layers, info->layerCount * sizeof(layers[0]));
    for (uint32_t i = 0; i < extra; i++) layers[info->layerCount + i] = reinterpret_cast<const XrCompositionLayerBaseHeader*>(&quads[i]);
    auto composed = *info;
    composed.layers = layers.data();
    composed.layerCount += extra;
    return state->endFrame(session, &composed);
}

XrResult XRAPI_CALL LayerDestroySession(XrSession session) {
    const auto state = Lookup(sessions, session);
    if (!state || !state->destroySession) return XR_ERROR_HANDLE_INVALID;
    const std::lock_guard<std::mutex> lock(state->mutex);
    const XrResult result = state->destroySession(session);
    if (XR_SUCCEEDED(result)) {
        const std::lock_guard<std::mutex> dispatchLock(dispatchMutex);
        sessions.erase(session);
    }
    return result;
}

XrResult XRAPI_CALL LayerCreateSession(XrInstance instance, const XrSessionCreateInfo* create, XrSession* session) {
    const auto state = Lookup(instances, instance);
    if (!state) return XR_ERROR_HANDLE_INVALID;
    const auto next = state->Function<PFN_xrCreateSession>("xrCreateSession");
    const auto destroy = state->Function<PFN_xrDestroySession>("xrDestroySession");
    if (!next || !destroy) return XR_ERROR_FUNCTION_UNSUPPORTED;
    const XrResult result = next(instance, create, session);
    if (XR_SUCCEEDED(result)) {
        try {
            auto entry = std::make_shared<Session>(state, *session, *create);
            const std::lock_guard<std::mutex> lock(dispatchMutex);
            sessions.emplace(*session, std::move(entry));
        } catch (const std::bad_alloc&) {
            destroy(*session);
            *session = XR_NULL_HANDLE;
            return XR_ERROR_OUT_OF_MEMORY;
        }
    }
    return result;
}

XrResult XRAPI_CALL LayerDestroyInstance(XrInstance instance) {
    const auto state = Lookup(instances, instance);
    if (!state) return XR_ERROR_HANDLE_INVALID;
    const auto destroy = state->Function<PFN_xrDestroyInstance>("xrDestroyInstance");
    if (!destroy) return XR_ERROR_FUNCTION_UNSUPPORTED;
    const XrResult result = destroy(instance);
    if (XR_SUCCEEDED(result)) {
        const std::lock_guard<std::mutex> lock(dispatchMutex);
        for (auto it = sessions.begin(); it != sessions.end(); ) {
            if (it->second->instance == state) it = sessions.erase(it);
            else ++it;
        }
        instances.erase(instance);
    }
    return result;
}

XrResult XRAPI_CALL LayerGetProc(XrInstance instance, const char* name, PFN_xrVoidFunction* function) {
    if (!name || !function) return XR_ERROR_VALIDATION_FAILURE;
    const auto state = Lookup(instances, instance);
    if (!state) {
        const auto next = nullInstanceProc.load();
        if (instance == XR_NULL_HANDLE && next) return next(instance, name, function);
        *function = nullptr;
        return instance ? XR_ERROR_HANDLE_INVALID : XR_ERROR_FUNCTION_UNSUPPORTED;
    }
    const XrResult result = state->getProc(instance, name, function);
    if (XR_FAILED(result)) return result;
    if (!std::strcmp(name, "xrDestroyInstance")) *function = reinterpret_cast<PFN_xrVoidFunction>(LayerDestroyInstance);
    else if (!std::strcmp(name, "xrGetInstanceProcAddr")) *function = reinterpret_cast<PFN_xrVoidFunction>(LayerGetProc);
    else if (state->racingSim) {
        if (!std::strcmp(name, "xrCreateSession")) *function = reinterpret_cast<PFN_xrVoidFunction>(LayerCreateSession);
        else if (!std::strcmp(name, "xrDestroySession")) *function = reinterpret_cast<PFN_xrVoidFunction>(LayerDestroySession);
        else if (!std::strcmp(name, "xrEndFrame")) *function = reinterpret_cast<PFN_xrVoidFunction>(LayerEndFrame);
    }
    return result;
}

bool IsIRacing() {
    wchar_t filename[MAX_PATH];
    const DWORD count = GetModuleFileNameW(nullptr, filename, MAX_PATH);
    if (!count || count >= MAX_PATH) return false;
    const wchar_t* last = std::wcsrchr(filename, L'\\');
    const wchar_t* name = last ? last + 1 : filename;
    return !_wcsicmp(name, L"iRacingSim64DX11.exe") || !_wcsicmp(name, L"iRacingSim64DX11VR.exe");
}

XrResult XRAPI_CALL LayerCreateInstance(const XrInstanceCreateInfo* create, const XrApiLayerCreateInfo* layer, XrInstance* instance) {
    if (!layer || !layer->nextInfo || !instance) return XR_ERROR_INITIALIZATION_FAILED;
    const auto next = layer->nextInfo;
    if (std::strcmp(next->layerName, LayerName) || !next->nextCreateApiLayerInstance || !next->nextGetInstanceProcAddr)
        return XR_ERROR_INITIALIZATION_FAILED;
    auto passthrough = *layer;
    passthrough.nextInfo = next->next;
    const XrResult result = next->nextCreateApiLayerInstance(create, &passthrough, instance);
    if (XR_SUCCEEDED(result)) {
        try {
            auto state = std::make_shared<Instance>(*instance, next->nextGetInstanceProcAddr, IsIRacing());
            const std::lock_guard<std::mutex> lock(dispatchMutex);
            instances.emplace(*instance, std::move(state));
            nullInstanceProc.store(next->nextGetInstanceProcAddr);
        } catch (const std::bad_alloc&) {
            const auto destroy = Resolve<PFN_xrDestroyInstance>(next->nextGetInstanceProcAddr, *instance, "xrDestroyInstance");
            if (destroy) destroy(*instance);
            *instance = XR_NULL_HANDLE;
            return XR_ERROR_OUT_OF_MEMORY;
        }
    }
    return result;
}

} // namespace

extern "C" __declspec(dllexport) XRAPI_ATTR XrResult XRAPI_CALL xrNegotiateLoaderApiLayerInterface(
    const XrNegotiateLoaderInfo* loader, const char* name, XrNegotiateApiLayerRequest* layer) {
    if (!loader || !layer || !name || std::strcmp(name, LayerName) ||
        loader->structType != XR_LOADER_INTERFACE_STRUCT_LOADER_INFO ||
        layer->structType != XR_LOADER_INTERFACE_STRUCT_API_LAYER_REQUEST ||
        loader->structVersion != XR_LOADER_INFO_STRUCT_VERSION ||
        layer->structVersion != XR_API_LAYER_INFO_STRUCT_VERSION ||
        loader->structSize < sizeof(*loader) || layer->structSize < sizeof(*layer) ||
        loader->minInterfaceVersion > XR_CURRENT_LOADER_API_LAYER_VERSION ||
        loader->maxInterfaceVersion < XR_CURRENT_LOADER_API_LAYER_VERSION ||
        XR_VERSION_MAJOR(loader->maxApiVersion) != 1 || loader->minApiVersion > XR_CURRENT_API_VERSION)
        return XR_ERROR_INITIALIZATION_FAILED;
    layer->layerInterfaceVersion = XR_CURRENT_LOADER_API_LAYER_VERSION;
    layer->layerApiVersion = loader->maxApiVersion < XR_CURRENT_API_VERSION ? loader->maxApiVersion : XR_CURRENT_API_VERSION;
    layer->getInstanceProcAddr = LayerGetProc;
    layer->createApiLayerInstance = LayerCreateInstance;
    return XR_SUCCESS;
}

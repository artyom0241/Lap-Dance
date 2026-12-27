#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <d3d11.h>
#include <dwmapi.h>
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <winrt/Windows.Foundation.Metadata.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>

#include <algorithm>
#include <array>
#include <atomic>
#include <cstdint>
#include <thread>
#include <utility>

namespace {

using winrt::Windows::Foundation::Metadata::ApiInformation;
using winrt::Windows::Graphics::Capture::Direct3D11CaptureFramePool;
using winrt::Windows::Graphics::Capture::GraphicsCaptureItem;
using winrt::Windows::Graphics::Capture::GraphicsCaptureSession;
using winrt::Windows::Graphics::DirectX::DirectXPixelFormat;
using winrt::Windows::Graphics::DirectX::Direct3D11::IDirect3DDevice;

constexpr wchar_t WindowSurface[] = L"Local\\LapDance.OpenXR.Window.3";
constexpr unsigned LimitWidth = 1440, LimitHeight = 1000;
constexpr DWORD CaptureInterval = 66; // Keep window capture off the simulator's render cadence.
constexpr size_t HeaderBytes = 16;
constexpr DWORD SurfaceBytes = HeaderBytes + LimitWidth * LimitHeight * 4;
enum class CaptureState { Starting = 1, Live, Waiting, Closed, Failed };

class Writer {
public:
    Writer() {
        mapping_.attach(CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, SurfaceBytes, WindowSurface));
        if (!mapping_) winrt::throw_last_error();
        view_ = static_cast<uint32_t*>(MapViewOfFile(mapping_.get(), FILE_MAP_WRITE, 0, 0, SurfaceBytes));
        if (!view_) winrt::throw_last_error();
        sequence_ = view_[0] & ~1u;
        Hide();
    }

    ~Writer() { Hide(); UnmapViewOfFile(view_); }
    void Hide() { InterlockedExchange(reinterpret_cast<LONG*>(view_ + 1), 0); }
    void Heartbeat() {
        const DWORD now = GetTickCount();
        InterlockedExchange(reinterpret_cast<LONG*>(view_ + 1), static_cast<LONG>(now ? now : ~0u));
    }

    void Publish(const D3D11_MAPPED_SUBRESOURCE& input, unsigned width, unsigned height) {
        const double ratio = std::min(1.0, std::min(double(LimitWidth) / width, double(LimitHeight) / height));
        const unsigned outWidth = std::max(1u, static_cast<unsigned>(width * ratio));
        const unsigned outHeight = std::max(1u, static_cast<unsigned>(height * ratio));
        // Sample the center of each output pixel. Clamp the source to the
        // capture's content area, which can be smaller than its pool texture.
        for (unsigned x = 0; x < outWidth; ++x)
            columns_[x] = static_cast<unsigned>((x + .5) * width / outWidth);

        sequence_ += 2;
        InterlockedExchange(reinterpret_cast<LONG*>(view_), static_cast<LONG>(sequence_ | 1));
        view_[2] = outWidth;
        view_[3] = outHeight;
        auto* output = view_ + HeaderBytes / 4;
        const auto* source = static_cast<const std::uint8_t*>(input.pData);
        for (unsigned y = 0; y < outHeight; ++y) {
            const auto sy = static_cast<unsigned>((y + .5) * height / outHeight);
            const auto* row = reinterpret_cast<const uint32_t*>(source + size_t(sy) * input.RowPitch);
            for (unsigned x = 0; x < outWidth; ++x) *output++ = row[columns_[x]] | 0xff000000u;
        }
        InterlockedExchange(reinterpret_cast<LONG*>(view_), static_cast<LONG>(sequence_));
        Heartbeat();
    }

private:
    winrt::handle mapping_;
    uint32_t* view_ = nullptr;
    uint32_t sequence_ = 0;
    std::array<unsigned, LimitWidth> columns_;
};

class CaptureJob {
public:
    CaptureJob(HWND window, DWORD pid)
        : window_(window), pid_(pid), stop_(CreateEventW(nullptr, TRUE, FALSE, nullptr)) {
        if (!stop_) winrt::throw_last_error();
        worker_ = std::thread([this] { Run(); });
    }

    ~CaptureJob() {
        SetEvent(stop_.get());
        if (worker_.joinable()) worker_.join();
    }
    CaptureState State() const { return state_.load(); }

private:
    bool ActiveWindow() const {
        DWORD current = 0;
        return GetWindowThreadProcessId(window_, &current) && current == pid_;
    }

    bool Paused() const {
        BOOL cloaked = FALSE;
        DwmGetWindowAttribute(window_, DWMWA_CLOAKED, &cloaked, sizeof(cloaked));
        return IsIconic(window_) || !IsWindowVisible(window_) || cloaked;
    }

    void Run() noexcept {
        try {
            winrt::init_apartment(winrt::apartment_type::multi_threaded);
            try { Capture(); }
            catch (...) { state_ = ActiveWindow() ? CaptureState::Failed : CaptureState::Closed; }
            winrt::uninit_apartment();
        } catch (...) { state_ = CaptureState::Failed; }
    }

    void Capture() {
        if (!ActiveWindow()) { state_ = CaptureState::Closed; return; }
        if (!GraphicsCaptureSession::IsSupported()) { state_ = CaptureState::Failed; return; }

        winrt::com_ptr<ID3D11Device> device;
        winrt::com_ptr<ID3D11DeviceContext> context;
        winrt::check_hresult(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr,
            D3D11_CREATE_DEVICE_BGRA_SUPPORT, nullptr, 0, D3D11_SDK_VERSION, device.put(), nullptr, context.put()));
        winrt::com_ptr<IInspectable> inspectable;
        winrt::check_hresult(CreateDirect3D11DeviceFromDXGIDevice(device.as<IDXGIDevice>().get(), inspectable.put()));
        const auto captureDevice = inspectable.as<IDirect3DDevice>();

        auto factory = winrt::get_activation_factory<GraphicsCaptureItem, IGraphicsCaptureItemInterop>();
        GraphicsCaptureItem item{nullptr};
        winrt::check_hresult(factory->CreateForWindow(window_, winrt::guid_of<GraphicsCaptureItem>(), winrt::put_abi(item)));
        auto size = item.Size();
        if (size.Width <= 0 || size.Height <= 0 || size.Width > 8192 || size.Height > 8192)
            winrt::throw_hresult(E_INVALIDARG);
        constexpr auto format = DirectXPixelFormat::B8G8R8A8UIntNormalized;
        auto pool = Direct3D11CaptureFramePool::CreateFreeThreaded(captureDevice, format, 2, size);
        auto session = pool.CreateCaptureSession(item);
        if (ApiInformation::IsPropertyPresent(L"Windows.Graphics.Capture.GraphicsCaptureSession", L"IsCursorCaptureEnabled"))
            session.IsCursorCaptureEnabled(false);
        Writer output;
        session.StartCapture();
        winrt::com_ptr<ID3D11Texture2D> staging;
        bool hasFrame = false;
        while (WaitForSingleObject(stop_.get(), CaptureInterval) == WAIT_TIMEOUT) {
            if (!ActiveWindow()) { state_ = CaptureState::Closed; break; }
            if (Paused()) {
                output.Hide();
                hasFrame = false;
                state_ = CaptureState::Waiting;
                continue;
            }

            auto frame = pool.TryGetNextFrame();
            if (auto newer = pool.TryGetNextFrame()) {
                if (frame) frame.Close();
                frame = std::move(newer);
            }
            if (!frame) {
                if (hasFrame) output.Heartbeat();
                continue;
            }
            auto content = frame.ContentSize();
            if (content.Width <= 0 || content.Height <= 0 || content.Width > 8192 || content.Height > 8192) {
                frame.Close();
                output.Hide();
                hasFrame = false;
                state_ = CaptureState::Waiting;
                continue;
            }
            if (content.Width != size.Width || content.Height != size.Height) {
                frame.Close();
                size = content;
                staging = nullptr;
                pool.Recreate(captureDevice, format, 2, size);
                output.Hide();
                hasFrame = false;
                continue;
            }
            auto access = frame.Surface().as<::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess>();
            winrt::com_ptr<ID3D11Texture2D> texture;
            winrt::check_hresult(access->GetInterface(__uuidof(ID3D11Texture2D), texture.put_void()));
            D3D11_TEXTURE2D_DESC description{};
            texture->GetDesc(&description);
            auto width = static_cast<UINT>(size.Width), height = static_cast<UINT>(size.Height);
            if (width > description.Width || height > description.Height) continue;
            if (!staging) {
                description.Width = width;
                description.Height = height;
                description.Usage = D3D11_USAGE_STAGING;
                description.BindFlags = description.MiscFlags = 0;
                description.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
                winrt::check_hresult(device->CreateTexture2D(&description, nullptr, staging.put()));
            }
            const D3D11_BOX area = { 0, 0, 0, width, height, 1 };
            context->CopySubresourceRegion(staging.get(), 0, 0, 0, 0, texture.get(), 0, &area);
            D3D11_MAPPED_SUBRESOURCE pixels{};
            winrt::check_hresult(context->Map(staging.get(), 0, D3D11_MAP_READ, 0, &pixels));
            try { output.Publish(pixels, width, height); }
            catch (...) { context->Unmap(staging.get(), 0); throw; }
            context->Unmap(staging.get(), 0);
            frame.Close();
            hasFrame = true;
            state_ = CaptureState::Live;
        }
        session.Close();
        pool.Close();
    }

    HWND window_;
    DWORD pid_;
    winrt::handle stop_;
    std::thread worker_;
    std::atomic<CaptureState> state_{CaptureState::Starting};
};

} // namespace

extern "C" __declspec(dllexport) void* LapDanceCaptureStart(HWND window, DWORD pid) noexcept {
    try { return new CaptureJob(window, pid); }
    catch (...) { return nullptr; }
}

extern "C" __declspec(dllexport) int LapDanceCaptureStatus(const void* job) noexcept {
    return job ? static_cast<int>(static_cast<const CaptureJob*>(job)->State()) : 0;
}

extern "C" __declspec(dllexport) void LapDanceCaptureStop(void* job) noexcept {
    delete static_cast<CaptureJob*>(job);
}

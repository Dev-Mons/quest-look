#include <windows.h>
#include <d3d11.h>
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>
#include <algorithm>
#include <atomic>
#include <memory>
#include <utility>

using namespace winrt;
using namespace winrt::Windows::Graphics::Capture;
using namespace winrt::Windows::Graphics::DirectX;
using namespace winrt::Windows::Graphics::DirectX::Direct3D11;
using Access = ::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess;

struct Apartment {
    bool initialized = false;

    Apartment() {
        try {
            init_apartment(apartment_type::multi_threaded);
            initialized = true;
        } catch (hresult_error const& error) {
            if (error.code() != RPC_E_CHANGED_MODE) throw;
        }
    }
    ~Apartment() { if (initialized) uninit_apartment(); }
};

struct Frame {
    Direct3D11CaptureFrame value;

    void close() noexcept {
        if (auto frame = std::exchange(value, nullptr)) {
            try { frame.Close(); } catch (...) {}
        }
    }
    ~Frame() { close(); }
};

struct Capture {
    Apartment apartment;
    HWND window = nullptr;
    GraphicsCaptureItem item{nullptr};
    std::shared_ptr<std::atomic_bool> closed = std::make_shared<std::atomic_bool>(false);
    winrt::event_token closedToken{};
    bool subscribed = false;
    com_ptr<ID3D11Device> device;
    com_ptr<ID3D11DeviceContext> context;
    IDirect3DDevice surfaceDevice{nullptr};
    Direct3D11CaptureFramePool pool{nullptr};
    GraphicsCaptureSession session{nullptr};
    com_ptr<ID3D11Texture2D> staging;
    UINT width = 0, height = 0;
    bool pending = false;
    int64_t pendingStamp = 0;
    winrt::Windows::Graphics::SizeInt32 size{};
    static constexpr auto format = DirectXPixelFormat::B8G8R8A8UIntNormalized;

    Capture() = default;

    Capture(HWND hwnd, UINT w, UINT h) : Capture() {
        window = hwnd;
        width = w;
        height = h;
        auto factory = get_activation_factory<GraphicsCaptureItem, IGraphicsCaptureItemInterop>();
        check_hresult(factory->CreateForWindow(hwnd, guid_of<GraphicsCaptureItem>(), put_abi(item)));
        closedToken = item.Closed([flag = closed](auto const&, auto const&) noexcept {
            flag->store(true, std::memory_order_release);
        });
        subscribed = true;
        size = item.Size();
        check_hresult(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr,
            D3D11_CREATE_DEVICE_BGRA_SUPPORT, nullptr, 0, D3D11_SDK_VERSION, device.put(), nullptr, context.put()));
        check_hresult(CreateDirect3D11DeviceFromDXGIDevice(device.as<IDXGIDevice>().get(),
            reinterpret_cast<::IInspectable**>(put_abi(surfaceDevice))));
        D3D11_TEXTURE2D_DESC desc{};
        desc.Width = width; desc.Height = height;
        desc.MipLevels = desc.ArraySize = desc.SampleDesc.Count = 1;
        desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        desc.Usage = D3D11_USAGE_STAGING;
        desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        check_hresult(device->CreateTexture2D(&desc, nullptr, staging.put()));
        pool = Direct3D11CaptureFramePool::CreateFreeThreaded(surfaceDevice, format, 2, size);
        session = pool.CreateCaptureSession(item);
        session.StartCapture();
    }

    ~Capture() {
        if (subscribed) item.Closed(closedToken);
        try { if (session) session.Close(); } catch (...) {}
        try { if (pool) pool.Close(); } catch (...) {}
    }

    bool invalidated() const noexcept {
        return closed->load(std::memory_order_acquire) || !IsWindow(window);
    }

    // Copy only the search region to the CPU. Never map an entire game frame.
    int read(BYTE* dest, int stride, double u, double v, int64_t* timestamp) {
        if (invalidated()) return -1;
        if (!pending) {
            Frame frame{pool.TryGetNextFrame()};
            if (!frame.value) return 0;
            // Drop a queued older frame before making time-sensitive steering decisions.
            if (auto newer = pool.TryGetNextFrame()) {
                frame.close();
                frame.value = std::move(newer);
            }
            if (invalidated()) return -1;
            auto actual = frame.value.ContentSize();
            if (actual.Width <= 0 || actual.Height <= 0) return 0;
            if (size.Width != actual.Width || size.Height != actual.Height) {
                frame.close();
                pool.Recreate(surfaceDevice, format, 2, actual);
                size = actual;
                return 0;
            }
            if (int(width) > size.Width || int(height) > size.Height) return -2;
            auto x = std::clamp(int(u * size.Width) - int(width / 2), 0, size.Width - int(width));
            auto y = std::clamp(int(v * size.Height) - int(height / 2), 0, size.Height - int(height));
            com_ptr<ID3D11Texture2D> texture;
            check_hresult(frame.value.Surface().as<Access>()->GetInterface(__uuidof(ID3D11Texture2D), texture.put_void()));
            D3D11_BOX box{UINT(x), UINT(y), 0, x + width, y + height, 1};
            pendingStamp = frame.value.SystemRelativeTime().count();
            context->CopySubresourceRegion(staging.get(), 0, 0, 0, 0, texture.get(), 0, &box);
            context->Flush();
            pending = true;
        }

        // Poll the same copy on the next read if the GPU is still busy.
        D3D11_MAPPED_SUBRESOURCE map{};
        auto result = context->Map(staging.get(), 0, D3D11_MAP_READ, D3D11_MAP_FLAG_DO_NOT_WAIT, &map);
        if (result == DXGI_ERROR_WAS_STILL_DRAWING) return 0;
        check_hresult(result);
        for (UINT row = 0; row < height; ++row)
            memcpy(dest + row * stride, static_cast<BYTE*>(map.pData) + row * map.RowPitch, width * 4);
        context->Unmap(staging.get(), 0);
        pending = false;
        *timestamp = pendingStamp;
        return invalidated() ? -1 : 1;
    }
};

extern "C" __declspec(dllexport) Capture* OpenWindowCapture(HWND hwnd, int width, int height) noexcept {
    try { return new Capture(hwnd, width, height); } catch (...) { return nullptr; }
}
extern "C" __declspec(dllexport) int ReadTimedFrame(Capture* c, BYTE* dest, int stride, double u, double v, int64_t* timestamp) noexcept {
    try { return c->read(dest, stride, u, v, timestamp); } catch (...) { return -1; }
}
extern "C" __declspec(dllexport) void CloseWindowCapture(Capture* c) noexcept { delete c; }

#include <windows.h>
#include <d3d11.h>
#include <dxgi1_3.h>
#include <wrl/client.h>
#include <algorithm>
#include <cmath>
#include <cstring>
#include <cstdint>
#include <memory>
#include <new>
#include "Reflex.h"
#include "Triangle.h"
#include "Bilinear.h"
#include "Upscale.h"
#include "Sharpen.h"
#include "EstimateMotion.h"
#include "Interpolate.h"

using Microsoft::WRL::ComPtr;

namespace
{
    constexpr uint32_t Fsr = 1, ReflexFeature = 2, FrameGeneration = 4;
    constexpr auto CaptureFormat = DXGI_FORMAT_B8G8R8A8_UNORM;
    constexpr float ClearBlack[] = { 0, 0, 0, 1 };

    // WinUI 3 and Windows.Foundation interop interfaces.
    struct __declspec(uuid("63aad0b8-7c24-40ff-85a8-640d944cc325")) SwapChainPanelNative : IUnknown
    {
        virtual HRESULT STDMETHODCALLTYPE SetSwapChain(IDXGISwapChain* chain) = 0;
    };
    struct __declspec(uuid("5b0d3235-4dba-4d44-865e-8f1d0e4fd04d")) MemoryBufferByteAccess : IUnknown
    {
        virtual HRESULT STDMETHODCALLTYPE GetBuffer(uint8_t** bytes, uint32_t* capacity) = 0;
    };

    struct GraphicsDevice
    {
        ComPtr<ID3D11Device> device;
        ComPtr<ID3D11DeviceContext> context;
        ComPtr<IDXGIAdapter> adapter;

        HRESULT Open()
        {
            const D3D_FEATURE_LEVEL features[] = { D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL_11_0 };
            HRESULT hr = D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                features, ARRAYSIZE(features), D3D11_SDK_VERSION, &device, nullptr, &context);
            if (FAILED(hr)) return hr;
            ComPtr<IDXGIDevice> dxgi;
            hr = device.As(&dxgi);
            return FAILED(hr) ? hr : dxgi->GetAdapter(&adapter);
        }

        bool IsNvidia() const
        {
            DXGI_ADAPTER_DESC desc{};
            return SUCCEEDED(adapter->GetDesc(&desc)) && desc.VendorId == 0x10de;
        }

        uint32_t Features() const
        {
            UINT support = 0;
            return SUCCEEDED(device->CheckFormatSupport(DXGI_FORMAT_R16G16B16A16_FLOAT, &support)) &&
                (support & D3D11_FORMAT_SUPPORT_TYPED_UNORDERED_ACCESS_VIEW) ? Fsr | FrameGeneration : Fsr;
        }
    };

    struct Texture
    {
        ComPtr<ID3D11Texture2D> texture;
        ComPtr<ID3D11ShaderResourceView> source;
        ComPtr<ID3D11RenderTargetView> target;
        ComPtr<ID3D11UnorderedAccessView> unordered;
        UINT width = 0, height = 0;

        HRESULT Resize(ID3D11Device* device, UINT w, UINT h, DXGI_FORMAT format, UINT bind)
        {
            if (texture && w == width && h == height) return S_OK;
            *this = {};
            D3D11_TEXTURE2D_DESC desc{};
            desc.Width = w;
            desc.Height = h;
            desc.MipLevels = desc.ArraySize = desc.SampleDesc.Count = 1;
            desc.Format = format;
            desc.BindFlags = bind | D3D11_BIND_SHADER_RESOURCE;
            HRESULT hr = device->CreateTexture2D(&desc, nullptr, &texture);
            if (SUCCEEDED(hr)) hr = device->CreateShaderResourceView(texture.Get(), nullptr, &source);
            if (SUCCEEDED(hr) && (bind & D3D11_BIND_RENDER_TARGET))
                hr = device->CreateRenderTargetView(texture.Get(), nullptr, &target);
            if (SUCCEEDED(hr) && (bind & D3D11_BIND_UNORDERED_ACCESS))
                hr = device->CreateUnorderedAccessView(texture.Get(), nullptr, &unordered);
            if (SUCCEEDED(hr)) { width = w; height = h; }
            return hr;
        }
    };

    struct Constants { float input[2], output[2], origin[2], unused[2]{}; };

    class Capture
    {
        GraphicsDevice graphics;
        Reflex reflex;
        ComPtr<IDXGISwapChain2> chain;
        ComPtr<ID3D11RenderTargetView> backBuffer;
        ComPtr<ID3D11VertexShader> triangle;
        ComPtr<ID3D11PixelShader> bilinear, upscale, sharpen, interpolate;
        ComPtr<ID3D11ComputeShader> estimateMotion;
        ComPtr<ID3D11SamplerState> sampler;
        ComPtr<ID3D11Buffer> constants;
        Texture latest, previous, scaled, interpolated, motion;
        std::unique_ptr<uint8_t[]> previousPixels;
        UINT width = 0, height = 0;
        float scaleX = 0, scaleY = 0;
        uint32_t enabled = 0;
        bool hasPrevious = false;

        HRESULT ResizeOutput(UINT w, UINT h, float xScale, float yScale)
        {
            if (w != width || h != height)
            {
                graphics.context->OMSetRenderTargets(0, nullptr, nullptr);
                backBuffer.Reset();
                HRESULT hr = chain->ResizeBuffers(0, w, h, DXGI_FORMAT_UNKNOWN, DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT);
                if (FAILED(hr)) return hr;
                ComPtr<ID3D11Texture2D> buffer;
                hr = chain->GetBuffer(0, IID_PPV_ARGS(&buffer));
                if (SUCCEEDED(hr)) hr = graphics.device->CreateRenderTargetView(buffer.Get(), nullptr, &backBuffer);
                if (FAILED(hr)) return hr;
                width = w;
                height = h;
            }
            if (scaleX == xScale && scaleY == yScale) return S_OK;
            const DXGI_MATRIX_3X2_F transform{ 1 / xScale, 0, 0, 1 / yScale, 0, 0 };
            HRESULT hr = chain->SetMatrixTransform(&transform);
            if (SUCCEEDED(hr)) { scaleX = xScale; scaleY = yScale; }
            return hr;
        }

        void SetConstants(UINT inW, UINT inH, UINT outW, UINT outH, UINT x = 0, UINT y = 0)
        {
            const Constants data{ {float(inW), float(inH)}, {float(outW), float(outH)}, {float(x), float(y)} };
            graphics.context->UpdateSubresource(constants.Get(), 0, nullptr, &data, 0, 0);
        }

        void Draw(ID3D11RenderTargetView* target, ID3D11PixelShader* shader, const D3D11_VIEWPORT& viewport,
            ID3D11ShaderResourceView* image, ID3D11ShaderResourceView* history = nullptr, ID3D11ShaderResourceView* vectors = nullptr)
        {
            auto* context = graphics.context.Get();
            ID3D11ShaderResourceView* inputs[]{ image, history, vectors };
            context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
            context->VSSetShader(triangle.Get(), nullptr, 0);
            context->PSSetShader(shader, nullptr, 0);
            context->PSSetConstantBuffers(0, 1, constants.GetAddressOf());
            context->PSSetSamplers(0, 1, sampler.GetAddressOf());
            context->RSSetViewports(1, &viewport);
            context->OMSetRenderTargets(1, &target, nullptr);
            context->PSSetShaderResources(0, ARRAYSIZE(inputs), inputs);
            context->Draw(3, 0);
            ID3D11ShaderResourceView* clear[3]{};
            context->PSSetShaderResources(0, ARRAYSIZE(clear), clear);
            context->OMSetRenderTargets(0, nullptr, nullptr);
        }

        HRESULT MakeInterpolatedFrame()
        {
            const UINT columns = (latest.width + 15) / 16, rows = (latest.height + 15) / 16;
            auto* device = graphics.device.Get();
            HRESULT hr = motion.Resize(device, columns, rows, DXGI_FORMAT_R16G16B16A16_FLOAT, D3D11_BIND_UNORDERED_ACCESS);
            if (SUCCEEDED(hr)) hr = interpolated.Resize(device, latest.width, latest.height, CaptureFormat, D3D11_BIND_RENDER_TARGET);
            if (FAILED(hr)) return hr;

            auto* context = graphics.context.Get();
            SetConstants(latest.width, latest.height, columns, rows);
            ID3D11ShaderResourceView* inputs[]{ latest.source.Get(), previous.source.Get() };
            context->CSSetShader(estimateMotion.Get(), nullptr, 0);
            context->CSSetConstantBuffers(0, 1, constants.GetAddressOf());
            context->CSSetShaderResources(0, ARRAYSIZE(inputs), inputs);
            context->CSSetUnorderedAccessViews(0, 1, motion.unordered.GetAddressOf(), nullptr);
            context->Dispatch((columns + 7) / 8, (rows + 7) / 8, 1);
            ID3D11UnorderedAccessView* clearOutput = nullptr;
            ID3D11ShaderResourceView* clearInputs[2]{};
            context->CSSetUnorderedAccessViews(0, 1, &clearOutput, nullptr);
            context->CSSetShaderResources(0, ARRAYSIZE(clearInputs), clearInputs);
            Draw(interpolated.target.Get(), interpolate.Get(), { 0, 0, float(latest.width), float(latest.height), 0, 1 },
                latest.source.Get(), previous.source.Get(), motion.source.Get());
            return S_OK;
        }

    public:
        HRESULT Open(IUnknown* panel, uint32_t features)
        {
            HRESULT hr = graphics.Open();
            if (FAILED(hr)) return hr;
            enabled = graphics.Features() & features;
            auto* device = graphics.device.Get();
            hr = device->CreateVertexShader(TriangleShader, sizeof(TriangleShader), nullptr, &triangle);
            if (SUCCEEDED(hr)) hr = device->CreatePixelShader(BilinearShader, sizeof(BilinearShader), nullptr, &bilinear);
            if (SUCCEEDED(hr) && (enabled & Fsr))
                hr = device->CreatePixelShader(UpscaleShader, sizeof(UpscaleShader), nullptr, &upscale);
            if (SUCCEEDED(hr) && (enabled & Fsr))
                hr = device->CreatePixelShader(SharpenShader, sizeof(SharpenShader), nullptr, &sharpen);
            if (SUCCEEDED(hr) && (enabled & FrameGeneration))
                hr = device->CreatePixelShader(InterpolateShader, sizeof(InterpolateShader), nullptr, &interpolate);
            if (SUCCEEDED(hr) && (enabled & FrameGeneration))
                hr = device->CreateComputeShader(EstimateMotionShader, sizeof(EstimateMotionShader), nullptr, &estimateMotion);
            if (FAILED(hr)) return hr;

            D3D11_SAMPLER_DESC samplerDesc{};
            samplerDesc.Filter = D3D11_FILTER_MIN_MAG_LINEAR_MIP_POINT;
            samplerDesc.AddressU = samplerDesc.AddressV = samplerDesc.AddressW = D3D11_TEXTURE_ADDRESS_CLAMP;
            samplerDesc.ComparisonFunc = D3D11_COMPARISON_NEVER;
            samplerDesc.MaxAnisotropy = 1;
            D3D11_BUFFER_DESC bufferDesc{};
            bufferDesc.ByteWidth = sizeof(Constants);
            bufferDesc.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
            hr = device->CreateSamplerState(&samplerDesc, &sampler);
            if (SUCCEEDED(hr)) hr = device->CreateBuffer(&bufferDesc, nullptr, &constants);
            if (FAILED(hr)) return hr;

            ComPtr<IDXGIFactory2> factory;
            hr = graphics.adapter->GetParent(IID_PPV_ARGS(&factory));
            if (FAILED(hr)) return hr;
            DXGI_SWAP_CHAIN_DESC1 desc{};
            desc.Width = desc.Height = 1;
            desc.Format = CaptureFormat;
            desc.SampleDesc.Count = 1;
            desc.BufferCount = 2;
            desc.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
            desc.Scaling = DXGI_SCALING_STRETCH;
            desc.SwapEffect = DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL;
            desc.AlphaMode = DXGI_ALPHA_MODE_IGNORE;
            desc.Flags = DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT;
            ComPtr<IDXGISwapChain1> created;
            hr = factory->CreateSwapChainForComposition(device, &desc, nullptr, &created);
            if (SUCCEEDED(hr)) hr = created.As(&chain);
            if (SUCCEEDED(hr)) hr = chain->SetMaximumFrameLatency(1);
            if (FAILED(hr)) return hr;
            hr = Attach(panel, chain.Get());
            if (FAILED(hr)) return hr;
            if ((features & ReflexFeature) && graphics.IsNvidia() && reflex.Open(device) && reflex.Enable())
                enabled |= ReflexFeature;
            if (enabled) return S_OK;
            Attach(panel, nullptr);
            return HRESULT_FROM_WIN32(ERROR_NOT_SUPPORTED);
        }

        static HRESULT Attach(IUnknown* panel, IDXGISwapChain* swapChain)
        {
            if (!panel) return E_POINTER;
            ComPtr<SwapChainPanelNative> native;
            HRESULT hr = panel->QueryInterface(IID_PPV_ARGS(&native));
            return FAILED(hr) ? hr : native->SetSwapChain(swapChain);
        }

        uint32_t ActiveFeatures() const
        {
            return reflex.Active() ? enabled : enabled & ~ReflexFeature;
        }

        HRESULT Upload(IUnknown* buffer, UINT w, UINT h, int stride, int start, bool dropDuplicates)
        {
            if (!buffer || w == 0 || h == 0 || w > 16384 || h > 16384 || stride < int(w * 4) || start < 0)
                return E_INVALIDARG;
            ComPtr<MemoryBufferByteAccess> memory;
            HRESULT hr = buffer->QueryInterface(IID_PPV_ARGS(&memory));
            uint8_t* bytes = nullptr;
            uint32_t capacity = 0;
            if (SUCCEEDED(hr)) hr = memory->GetBuffer(&bytes, &capacity);
            if (FAILED(hr)) return hr;
            if (!bytes || uint64_t(start) + uint64_t(stride) * (h - 1) + w * 4 > capacity) return E_INVALIDARG;
            if (dropDuplicates && (enabled & FrameGeneration))
            {
                const size_t rowSize = size_t(w) * 4;
                bool sameSize = previousPixels && latest.width == w && latest.height == h;
                if (!sameSize) previousPixels.reset(new (std::nothrow) uint8_t[rowSize * h]);
                if (!previousPixels) return E_OUTOFMEMORY;
                UINT matchingRows = 0;
                if (sameSize)
                    for (; matchingRows < h; ++matchingRows)
                        if (std::memcmp(previousPixels.get() + matchingRows * rowSize,
                            bytes + start + size_t(matchingRows) * stride, rowSize) != 0) break;
                if (matchingRows == h) return S_FALSE;
                for (UINT row = matchingRows; row < h; ++row)
                    std::memcpy(previousPixels.get() + row * rowSize, bytes + start + size_t(row) * stride, rowSize);
            }
            else previousPixels.reset();
            if (enabled & FrameGeneration) std::swap(latest, previous);
            hasPrevious = previous.texture && previous.width == w && previous.height == h;
            hr = latest.Resize(graphics.device.Get(), w, h, CaptureFormat, 0);
            if (FAILED(hr)) return hr;
            graphics.context->UpdateSubresource(latest.texture.Get(), 0, nullptr, bytes + start, stride, 0);
            return S_OK;
        }

        HRESULT Present(UINT w, UINT h, float xScale, float yScale, bool generated)
        {
            if (w == 0 || h == 0 || w > 16384 || h > 16384 || !std::isfinite(xScale) || !std::isfinite(yScale) ||
                xScale <= 0 || yScale <= 0 || !latest.texture) return E_INVALIDARG;
            if (generated && !hasPrevious) return S_FALSE;
            reflex.BeginFrame();
            // These markers describe the PC viewer's own frame preparation and presentation.
            reflex.Mark(Reflex::PrepareStart);
            const float scale = std::min(float(w) / latest.width, float(h) / latest.height);
            const UINT fitW = std::clamp(UINT(std::round(latest.width * scale)), 1u, w);
            const UINT fitH = std::clamp(UINT(std::round(latest.height * scale)), 1u, h);
            const UINT x = (w - fitW) / 2, y = (h - fitH) / 2;
            const D3D11_VIEWPORT viewport{ float(x), float(y), float(fitW), float(fitH), 0, 1 };
            HRESULT hr = ResizeOutput(w, h, xScale, yScale);
            reflex.Mark(Reflex::PrepareEnd);
            if (FAILED(hr)) return hr;
            reflex.Mark(Reflex::RenderStart);
            if (generated)
            {
                hr = MakeInterpolatedFrame();
                if (FAILED(hr)) return hr;
            }
            const Texture& input = generated ? interpolated : latest;
            graphics.context->ClearRenderTargetView(backBuffer.Get(), ClearBlack);
            if ((enabled & Fsr) && scale > 1)
            {
                hr = scaled.Resize(graphics.device.Get(), fitW, fitH, DXGI_FORMAT_R16G16B16A16_FLOAT, D3D11_BIND_RENDER_TARGET);
                if (FAILED(hr)) return hr;
                SetConstants(input.width, input.height, fitW, fitH);
                Draw(scaled.target.Get(), upscale.Get(), { 0, 0, float(fitW), float(fitH), 0, 1 }, input.source.Get());
                SetConstants(fitW, fitH, fitW, fitH, x, y);
                Draw(backBuffer.Get(), sharpen.Get(), viewport, scaled.source.Get());
            }
            else
            {
                SetConstants(input.width, input.height, fitW, fitH, x, y);
                Draw(backBuffer.Get(), bilinear.Get(), viewport, input.source.Get());
            }
            reflex.Mark(Reflex::RenderEnd);
            reflex.Mark(Reflex::PresentStart);
            hr = chain->Present(1, 0);
            reflex.Mark(Reflex::PresentEnd);
            reflex.Refresh();
            return hr;
        }
    };
}

#define CAPTURE_EXPORT extern "C" __declspec(dllexport)

CAPTURE_EXPORT uint32_t MidnaCaptureCapabilities()
{
    GraphicsDevice graphics;
    if (FAILED(graphics.Open())) return 0;
    Reflex reflex;
    return graphics.Features() | (graphics.IsNvidia() && reflex.Open(graphics.device.Get()) ? ReflexFeature : 0);
}

CAPTURE_EXPORT HRESULT MidnaCaptureCreate(IUnknown* panel, uint32_t features, Capture** result)
{
    if (!result) return E_POINTER;
    *result = nullptr;
    std::unique_ptr<Capture> renderer(new (std::nothrow) Capture);
    if (!renderer) return E_OUTOFMEMORY;
    HRESULT hr = renderer->Open(panel, features);
    if (SUCCEEDED(hr)) *result = renderer.release();
    return hr;
}

CAPTURE_EXPORT HRESULT MidnaCaptureUpload(Capture* renderer, IUnknown* buffer, UINT w, UINT h, int stride, int offset, int dropDuplicates)
{
    return renderer->Upload(buffer, w, h, stride, offset, dropDuplicates != 0);
}

CAPTURE_EXPORT HRESULT MidnaCapturePresent(Capture* renderer, UINT w, UINT h, float scaleX, float scaleY, int generated)
{
    return renderer->Present(w, h, scaleX, scaleY, generated != 0);
}

CAPTURE_EXPORT uint32_t MidnaCaptureActive(Capture* renderer) { return renderer->ActiveFeatures(); }
CAPTURE_EXPORT void MidnaCaptureDestroy(Capture* renderer) { delete renderer; }
CAPTURE_EXPORT HRESULT MidnaCaptureDetach(IUnknown* panel) { return Capture::Attach(panel, nullptr); }

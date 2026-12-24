#include <windows.h>
#include <objbase.h>
#include <propsys.h>
#include <shlwapi.h>
#include <thumbcache.h>
#include <wincodec.h>

#include <algorithm>
#include <cstdint>
#include <cstring>
#include <new>
#include <vector>

#include "ZipPreviewExtractor.h"

namespace {

// {8B4F2C1E-7A3D-4E91-9C65-2F1A8D3E4B70}
constexpr GUID CLSID_LabelCraftThumbnailProvider = {
    0x8b4f2c1e,
    0x7a3d,
    0x4e91,
    {0x9c, 0x65, 0x2f, 0x1a, 0x8d, 0x3e, 0x4b, 0x70}
};

// {E357FCCD-A995-4576-B01F-234630154E96}
constexpr IID kIidThumbnailProvider = {
    0xe357fccd,
    0xa995,
    0x4576,
    {0xb0, 0x1f, 0x23, 0x46, 0x30, 0x15, 0x4e, 0x96}
};

// {B824B49D-22AC-4161-AC8A-9916E8FA3F7F}
constexpr IID kIidInitializeWithStream = {
    0xb824b49d,
    0x22ac,
    0x4161,
    {0xac, 0x8a, 0x99, 0x16, 0xe8, 0xfa, 0x3f, 0x7f}
};

LONG g_dllRefCount = 0;

template <typename T>
class ComPtr {
public:
    ComPtr() = default;
    ~ComPtr() { Reset(); }
    ComPtr(const ComPtr&) = delete;
    ComPtr& operator=(const ComPtr&) = delete;

    T* Get() const { return ptr_; }
    T** Put() {
        Reset();
        return &ptr_;
    }
    T* operator->() const { return ptr_; }
    explicit operator bool() const { return ptr_ != nullptr; }

    void Reset(T* newPtr = nullptr) {
        if (ptr_) {
            ptr_->Release();
        }
        ptr_ = newPtr;
    }

private:
    T* ptr_ = nullptr;
};

HRESULT ReadAllFromStreamBounded(IStream* stream, std::size_t maxBytes, std::vector<std::uint8_t>& out) {
    out.clear();
    if (!stream) {
        return E_INVALIDARG;
    }

    STATSTG stat{};
    if (SUCCEEDED(stream->Stat(&stat, STATFLAG_NONAME))) {
        if (stat.cbSize.QuadPart > maxBytes) {
            return E_FAIL;
        }
        if (stat.cbSize.QuadPart > 0) {
            // 上限渐进预分配，避免恶意流伪造大 cbSize 诱发 OOM
            constexpr std::size_t kInitialReserveCap = 256u * 1024u;
            out.reserve(std::min<std::size_t>(static_cast<std::size_t>(stat.cbSize.QuadPart), kInitialReserveCap));
        }
    }

    LARGE_INTEGER zero{};
    stream->Seek(zero, STREAM_SEEK_SET, nullptr);

    std::uint8_t chunk[16384];
    for (;;) {
        ULONG bytesRead = 0;
        HRESULT hr = stream->Read(chunk, sizeof(chunk), &bytesRead);
        if (FAILED(hr)) {
            out.clear();
            return E_FAIL;
        }
        if (bytesRead == 0) {
            break;
        }
        if (out.size() + bytesRead > maxBytes) {
            out.clear();
            return E_FAIL;
        }
        out.insert(out.end(), chunk, chunk + bytesRead);
        if (hr == S_FALSE) {
            break;
        }
    }

    return out.empty() ? E_FAIL : S_OK;
}

HRESULT DecodePngToHBitmap(
    const std::vector<std::uint8_t>& pngBytes,
    UINT requestedMaxEdge,
    HBITMAP* phbmp,
    WTS_ALPHATYPE* pdwAlpha) {
    if (!phbmp || !pdwAlpha || pngBytes.empty()) {
        return E_INVALIDARG;
    }

    *phbmp = nullptr;
    *pdwAlpha = WTSAT_UNKNOWN;

    UINT targetMax = std::clamp<UINT>(requestedMaxEdge, 16u, labelcraft::shellext::kMaxPreviewDimension);

    HGLOBAL hMem = GlobalAlloc(GMEM_MOVEABLE, pngBytes.size());
    if (!hMem) {
        return E_OUTOFMEMORY;
    }

    void* memPtr = GlobalLock(hMem);
    if (!memPtr) {
        GlobalFree(hMem);
        return E_OUTOFMEMORY;
    }
    std::memcpy(memPtr, pngBytes.data(), pngBytes.size());
    GlobalUnlock(hMem);

    ComPtr<IStream> pngStream;
    HRESULT hr = CreateStreamOnHGlobal(hMem, TRUE, pngStream.Put());
    if (FAILED(hr)) {
        GlobalFree(hMem);
        return E_FAIL;
    }

    ComPtr<IWICImagingFactory> factory;
    hr = CoCreateInstance(
        CLSID_WICImagingFactory,
        nullptr,
        CLSCTX_INPROC_SERVER,
        IID_PPV_ARGS(factory.Put()));
    if (FAILED(hr)) {
        return E_FAIL;
    }

    ComPtr<IWICBitmapDecoder> decoder;
    hr = factory->CreateDecoder(GUID_ContainerFormatPng, nullptr, decoder.Put());
    if (FAILED(hr)) {
        return E_FAIL;
    }

    hr = decoder->Initialize(pngStream.Get(), WICDecodeMetadataCacheOnDemand);
    if (FAILED(hr)) {
        return E_FAIL;
    }

    ComPtr<IWICBitmapFrameDecode> frame;
    hr = decoder->GetFrame(0, frame.Put());
    if (FAILED(hr)) {
        return E_FAIL;
    }

    UINT srcW = 0, srcH = 0;
    hr = frame->GetSize(&srcW, &srcH);
    if (FAILED(hr) ||
        srcW == 0 || srcH == 0 ||
        srcW > labelcraft::shellext::kMaxPreviewDimension ||
        srcH > labelcraft::shellext::kMaxPreviewDimension) {
        return E_FAIL;
    }

    UINT dstW = srcW;
    UINT dstH = srcH;
    if (srcW > targetMax || srcH > targetMax) {
        double scale = std::min(
            static_cast<double>(targetMax) / static_cast<double>(srcW),
            static_cast<double>(targetMax) / static_cast<double>(srcH));
        dstW = std::max<UINT>(1u, static_cast<UINT>(srcW * scale));
        dstH = std::max<UINT>(1u, static_cast<UINT>(srcH * scale));
    }

    ComPtr<IWICBitmapSource> scaledSource;
    if (dstW != srcW || dstH != srcH) {
        ComPtr<IWICBitmapScaler> scaler;
        hr = factory->CreateBitmapScaler(scaler.Put());
        if (FAILED(hr)) {
            return E_FAIL;
        }
        hr = scaler->Initialize(frame.Get(), dstW, dstH, WICBitmapInterpolationModeFant);
        if (FAILED(hr)) {
            return E_FAIL;
        }
        hr = scaler->QueryInterface(IID_PPV_ARGS(scaledSource.Put()));
        if (FAILED(hr)) {
            return E_FAIL;
        }
    } else {
        hr = frame->QueryInterface(IID_PPV_ARGS(scaledSource.Put()));
        if (FAILED(hr)) {
            return E_FAIL;
        }
    }

    ComPtr<IWICFormatConverter> converter;
    hr = factory->CreateFormatConverter(converter.Put());
    if (FAILED(hr)) {
        return E_FAIL;
    }

    hr = converter->Initialize(
        scaledSource.Get(),
        GUID_WICPixelFormat32bppPBGRA,
        WICBitmapDitherTypeNone,
        nullptr,
        0.0,
        WICBitmapPaletteTypeCustom);
    if (FAILED(hr)) {
        return E_FAIL;
    }

    BITMAPINFO bmi{};
    bmi.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    bmi.bmiHeader.biWidth = static_cast<LONG>(dstW);
    bmi.bmiHeader.biHeight = -static_cast<LONG>(dstH); // Top-down DIB
    bmi.bmiHeader.biPlanes = 1;
    bmi.bmiHeader.biBitCount = 32;
    bmi.bmiHeader.biCompression = BI_RGB;

    void* dibBits = nullptr;
    HBITMAP hbmp = CreateDIBSection(nullptr, &bmi, DIB_RGB_COLORS, &dibBits, nullptr, 0);
    if (!hbmp || !dibBits) {
        if (hbmp) {
            DeleteObject(hbmp);
        }
        return E_OUTOFMEMORY;
    }

    UINT stride = dstW * 4u;
    UINT bufferSize = stride * dstH;
    hr = converter->CopyPixels(nullptr, stride, bufferSize, static_cast<BYTE*>(dibBits));
    if (FAILED(hr)) {
        DeleteObject(hbmp);
        return E_FAIL;
    }

    *phbmp = hbmp;
    *pdwAlpha = WTSAT_ARGB;
    return S_OK;
}

class CAlblThumbnailProvider final : public IInitializeWithStream, public IThumbnailProvider {
public:
    CAlblThumbnailProvider() {
        InterlockedIncrement(&g_dllRefCount);
    }

    ~CAlblThumbnailProvider() {
        if (stream_) {
            stream_->Release();
            stream_ = nullptr;
        }
        InterlockedDecrement(&g_dllRefCount);
    }

    // IUnknown
    IFACEMETHODIMP QueryInterface(REFIID riid, void** ppv) override {
        if (!ppv) {
            return E_POINTER;
        }
        *ppv = nullptr;
        if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, kIidThumbnailProvider)) {
            *ppv = static_cast<IThumbnailProvider*>(this);
        } else if (IsEqualIID(riid, kIidInitializeWithStream)) {
            *ppv = static_cast<IInitializeWithStream*>(this);
        } else {
            return E_NOINTERFACE;
        }
        AddRef();
        return S_OK;
    }

    IFACEMETHODIMP_(ULONG) AddRef() override {
        return static_cast<ULONG>(InterlockedIncrement(&refCount_));
    }

    IFACEMETHODIMP_(ULONG) Release() override {
        ULONG c = static_cast<ULONG>(InterlockedDecrement(&refCount_));
        if (c == 0) {
            delete this;
        }
        return c;
    }

    // IInitializeWithStream
    IFACEMETHODIMP Initialize(IStream* pstream, DWORD /*grfMode*/) override {
        if (!pstream) {
            return E_INVALIDARG;
        }
        if (stream_) {
            return HRESULT_FROM_WIN32(ERROR_ALREADY_INITIALIZED);
        }
        stream_ = pstream;
        stream_->AddRef();
        return S_OK;
    }

    // IThumbnailProvider
    IFACEMETHODIMP GetThumbnail(UINT cx, HBITMAP* phbmp, WTS_ALPHATYPE* pdwAlpha) override {
        if (!phbmp || !pdwAlpha) {
            return E_INVALIDARG;
        }
        *phbmp = nullptr;
        *pdwAlpha = WTSAT_UNKNOWN;

        if (!stream_) {
            return E_FAIL;
        }

        try {
            std::vector<std::uint8_t> zipBytes;
            if (FAILED(ReadAllFromStreamBounded(stream_, labelcraft::shellext::kMaxArchiveBytes, zipBytes))) {
                return E_FAIL;
            }

            std::vector<std::uint8_t> pngBytes;
            if (!labelcraft::shellext::ExtractPreviewPngFromZipBytes(zipBytes.data(), zipBytes.size(), pngBytes)) {
                return E_FAIL;
            }

            return DecodePngToHBitmap(pngBytes, cx, phbmp, pdwAlpha);
        } catch (const std::bad_alloc&) {
            *phbmp = nullptr;
            *pdwAlpha = WTSAT_UNKNOWN;
            return E_OUTOFMEMORY;
        } catch (...) {
            *phbmp = nullptr;
            *pdwAlpha = WTSAT_UNKNOWN;
            return E_FAIL;
        }
    }

private:
    LONG refCount_ = 1;
    IStream* stream_ = nullptr;
};

class CClassFactory final : public IClassFactory {
public:
    CClassFactory() {
        InterlockedIncrement(&g_dllRefCount);
    }

    ~CClassFactory() {
        InterlockedDecrement(&g_dllRefCount);
    }

    IFACEMETHODIMP QueryInterface(REFIID riid, void** ppv) override {
        if (!ppv) {
            return E_POINTER;
        }
        *ppv = nullptr;
        if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_IClassFactory)) {
            *ppv = static_cast<IClassFactory*>(this);
            AddRef();
            return S_OK;
        }
        return E_NOINTERFACE;
    }

    IFACEMETHODIMP_(ULONG) AddRef() override {
        return static_cast<ULONG>(InterlockedIncrement(&refCount_));
    }

    IFACEMETHODIMP_(ULONG) Release() override {
        ULONG c = static_cast<ULONG>(InterlockedDecrement(&refCount_));
        if (c == 0) {
            delete this;
        }
        return c;
    }

    IFACEMETHODIMP CreateInstance(IUnknown* pUnkOuter, REFIID riid, void** ppv) override {
        if (!ppv) {
            return E_POINTER;
        }
        *ppv = nullptr;
        if (pUnkOuter != nullptr) {
            return CLASS_E_NOAGGREGATION;
        }

        auto* provider = new (std::nothrow) CAlblThumbnailProvider();
        if (!provider) {
            return E_OUTOFMEMORY;
        }
        HRESULT hr = provider->QueryInterface(riid, ppv);
        provider->Release();
        return hr;
    }

    IFACEMETHODIMP LockServer(BOOL fLock) override {
        if (fLock) {
            InterlockedIncrement(&g_dllRefCount);
        } else {
            InterlockedDecrement(&g_dllRefCount);
        }
        return S_OK;
    }

private:
    LONG refCount_ = 1;
};

} // namespace

BOOL APIENTRY DllMain(HMODULE hModule, DWORD ulReasonForCall, LPVOID /*lpReserved*/) {
    if (ulReasonForCall == DLL_PROCESS_ATTACH) {
        DisableThreadLibraryCalls(hModule);
    }
    return TRUE;
}

STDAPI DllCanUnloadNow() {
    return g_dllRefCount == 0 ? S_OK : S_FALSE;
}

STDAPI DllGetClassObject(REFCLSID rclsid, REFIID riid, LPVOID* ppv) {
    if (!ppv) {
        return E_POINTER;
    }
    *ppv = nullptr;
    if (!IsEqualCLSID(rclsid, CLSID_LabelCraftThumbnailProvider)) {
        return CLASS_E_CLASSNOTAVAILABLE;
    }

    auto* factory = new (std::nothrow) CClassFactory();
    if (!factory) {
        return E_OUTOFMEMORY;
    }

    HRESULT hr = factory->QueryInterface(riid, ppv);
    factory->Release();
    return hr;
}

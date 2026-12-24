#include <windows.h>
#include <objbase.h>
#include <propsys.h>
#include <thumbcache.h>
#include <wincodec.h>

#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <string>
#include <vector>

#include "ZipPreviewExtractor.h"

#define CHECK(cond) \
    do { \
        if (!(cond)) { \
            std::fprintf(stderr, "CHECK FAILED at %s:%d: %s\n", __FILE__, __LINE__, #cond); \
            std::abort(); \
        } \
    } while (0)

namespace {

constexpr GUID CLSID_LabelCraftThumbnailProvider = {
    0x8b4f2c1e,
    0x7a3d,
    0x4e91,
    {0x9c, 0x65, 0x2f, 0x1a, 0x8d, 0x3e, 0x4b, 0x70}
};

using PfnDllGetClassObject = HRESULT(STDAPICALLTYPE*)(REFCLSID, REFIID, LPVOID*);
using PfnDllCanUnloadNow = HRESULT(STDAPICALLTYPE*)();

void AppendLe16(std::vector<std::uint8_t>& buf, std::uint16_t v) {
    buf.push_back(static_cast<std::uint8_t>(v & 0xFFu));
    buf.push_back(static_cast<std::uint8_t>((v >> 8) & 0xFFu));
}

void AppendLe32(std::vector<std::uint8_t>& buf, std::uint32_t v) {
    buf.push_back(static_cast<std::uint8_t>(v & 0xFFu));
    buf.push_back(static_cast<std::uint8_t>((v >> 8) & 0xFFu));
    buf.push_back(static_cast<std::uint8_t>((v >> 16) & 0xFFu));
    buf.push_back(static_cast<std::uint8_t>((v >> 24) & 0xFFu));
}

std::vector<std::uint8_t> BuildSingleEntryZip(
    const std::string& entryName,
    const std::vector<std::uint8_t>& compressedPayload,
    std::uint16_t method,
    std::uint32_t uncompressedSize,
    std::uint32_t crc32) {
    std::vector<std::uint8_t> zip;

    // Local File Header
    std::uint32_t lfhOffset = 0;
    AppendLe32(zip, 0x04034B50u);
    AppendLe16(zip, 20);
    AppendLe16(zip, 0);
    AppendLe16(zip, method);
    AppendLe16(zip, 0);
    AppendLe16(zip, 0);
    AppendLe32(zip, crc32);
    AppendLe32(zip, static_cast<std::uint32_t>(compressedPayload.size()));
    AppendLe32(zip, uncompressedSize);
    AppendLe16(zip, static_cast<std::uint16_t>(entryName.size()));
    AppendLe16(zip, 0);
    zip.insert(zip.end(), entryName.begin(), entryName.end());
    zip.insert(zip.end(), compressedPayload.begin(), compressedPayload.end());

    // Central Directory Header
    std::uint32_t cdOffset = static_cast<std::uint32_t>(zip.size());
    AppendLe32(zip, 0x02014B50u);
    AppendLe16(zip, 20);
    AppendLe16(zip, 20);
    AppendLe16(zip, 0);
    AppendLe16(zip, method);
    AppendLe16(zip, 0);
    AppendLe16(zip, 0);
    AppendLe32(zip, crc32);
    AppendLe32(zip, static_cast<std::uint32_t>(compressedPayload.size()));
    AppendLe32(zip, uncompressedSize);
    AppendLe16(zip, static_cast<std::uint16_t>(entryName.size()));
    AppendLe16(zip, 0);
    AppendLe16(zip, 0);
    AppendLe16(zip, 0);
    AppendLe16(zip, 0);
    AppendLe32(zip, 0);
    AppendLe32(zip, lfhOffset);
    zip.insert(zip.end(), entryName.begin(), entryName.end());
    std::uint32_t cdSize = static_cast<std::uint32_t>(zip.size()) - cdOffset;

    // End of Central Directory
    AppendLe32(zip, 0x06054B50u);
    AppendLe16(zip, 0);
    AppendLe16(zip, 0);
    AppendLe16(zip, 1);
    AppendLe16(zip, 1);
    AppendLe32(zip, cdSize);
    AppendLe32(zip, cdOffset);
    AppendLe16(zip, 0);

    return zip;
}

// Create a valid PNG using system WIC encoder (no external libraries).
std::vector<std::uint8_t> CreateTestPng(UINT width, UINT height) {
    IWICImagingFactory* factory = nullptr;
    HRESULT hr = CoCreateInstance(CLSID_WICImagingFactory, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&factory));
    CHECK(SUCCEEDED(hr) && factory != nullptr);

    IStream* memStream = nullptr;
    hr = CreateStreamOnHGlobal(nullptr, TRUE, &memStream);
    CHECK(SUCCEEDED(hr) && memStream != nullptr);

    IWICBitmapEncoder* encoder = nullptr;
    hr = factory->CreateEncoder(GUID_ContainerFormatPng, nullptr, &encoder);
    CHECK(SUCCEEDED(hr));
    hr = encoder->Initialize(memStream, WICBitmapEncoderNoCache);
    CHECK(SUCCEEDED(hr));

    IWICBitmapFrameEncode* frame = nullptr;
    hr = encoder->CreateNewFrame(&frame, nullptr);
    CHECK(SUCCEEDED(hr));
    hr = frame->Initialize(nullptr);
    CHECK(SUCCEEDED(hr));
    hr = frame->SetSize(width, height);
    CHECK(SUCCEEDED(hr));

    WICPixelFormatGUID fmt = GUID_WICPixelFormat32bppBGRA;
    hr = frame->SetPixelFormat(&fmt);
    CHECK(SUCCEEDED(hr));

    std::vector<std::uint8_t> pixels(static_cast<std::size_t>(width) * height * 4u, 0xFFu);
    // Paint a dark blue stripe in the middle
    for (UINT y = height / 4; y < (height * 3) / 4; ++y) {
        for (UINT x = 0; x < width; ++x) {
            std::size_t idx = (static_cast<std::size_t>(y) * width + x) * 4u;
            pixels[idx + 0] = 0xCCu; // B
            pixels[idx + 1] = 0x66u; // G
            pixels[idx + 2] = 0x00u; // R
            pixels[idx + 3] = 0xFFu; // A
        }
    }

    hr = frame->WritePixels(height, width * 4u, static_cast<UINT>(pixels.size()), pixels.data());
    CHECK(SUCCEEDED(hr));
    hr = frame->Commit();
    CHECK(SUCCEEDED(hr));
    hr = encoder->Commit();
    CHECK(SUCCEEDED(hr));

    STATSTG stat{};
    hr = memStream->Stat(&stat, STATFLAG_NONAME);
    CHECK(SUCCEEDED(hr));

    std::vector<std::uint8_t> out(static_cast<std::size_t>(stat.cbSize.QuadPart));
    LARGE_INTEGER zero{};
    memStream->Seek(zero, STREAM_SEEK_SET, nullptr);
    ULONG readBytes = 0;
    hr = memStream->Read(out.data(), static_cast<ULONG>(out.size()), &readBytes);
    CHECK(SUCCEEDED(hr) && readBytes == out.size());

    frame->Release();
    encoder->Release();
    memStream->Release();
    factory->Release();
    return out;
}

// Wrap arbitrary bytes in a valid DEFLATE stored-block stream (BTYPE=0) to test Inflate path.
std::vector<std::uint8_t> WrapAsDeflateStoredBlocks(const std::vector<std::uint8_t>& raw) {
    std::vector<std::uint8_t> out;
    std::size_t offset = 0;
    while (offset < raw.size() || (raw.empty() && out.empty())) {
        std::size_t chunk = std::min<std::size_t>(65535u, raw.size() - offset);
        bool isFinal = (offset + chunk >= raw.size());
        out.push_back(isFinal ? 0x01u : 0x00u); // BFINAL + BTYPE=00
        std::uint16_t len = static_cast<std::uint16_t>(chunk);
        std::uint16_t nlen = static_cast<std::uint16_t>(~len);
        AppendLe16(out, len);
        AppendLe16(out, nlen);
        out.insert(out.end(), raw.begin() + offset, raw.begin() + offset + chunk);
        offset += chunk;
        if (raw.empty()) break;
    }
    return out;
}

// Build a compact DEFLATE stream using fixed Huffman (BTYPE=1) that expands to > 4 MB of zeros (Zip Bomb).
std::vector<std::uint8_t> BuildDeflateZipBombOver4MB() {
    struct BitWriter {
        std::vector<std::uint8_t> out;
        std::uint32_t buf = 0;
        int bits = 0;
        void Write(std::uint32_t val, int n) {
            buf |= (val << bits);
            bits += n;
            while (bits >= 8) {
                out.push_back(static_cast<std::uint8_t>(buf & 0xFFu));
                buf >>= 8;
                bits -= 8;
            }
        }
        void WriteRev(std::uint32_t code, int n) {
            std::uint32_t rev = 0;
            for (int i = 0; i < n; ++i) {
                rev = (rev << 1) | ((code >> i) & 1u);
            }
            Write(rev, n);
        }
        void Flush() {
            if (bits > 0) {
                out.push_back(static_cast<std::uint8_t>(buf & 0xFFu));
                buf = 0;
                bits = 0;
            }
        }
    };

    BitWriter bw;
    bw.Write(1, 1); // BFINAL=1
    bw.Write(1, 2); // BTYPE=01 (fixed Huffman)

    // Literal 0x00 in fixed Huffman: 8-bit code 00110000 (0x30)
    bw.WriteRev(0x30u, 8);

    // Repeat 258 bytes at distance 1 (~17000 times => ~4.38 MB > 4 MB)
    // Length 258 => symbol 285 => 8-bit code 11000101 (0xC5), 0 extra bits
    // Distance 1 => symbol 0 => 5-bit code 00000, 0 extra bits
    for (int i = 0; i < 17000; ++i) {
        bw.WriteRev(0xC5u, 8);
        bw.WriteRev(0x00u, 5);
    }

    // End of block symbol 256 => 7-bit code 0000000
    bw.WriteRev(0x00u, 7);
    bw.Flush();
    return bw.out;
}

IStream* CreateStreamFromBytes(const std::vector<std::uint8_t>& bytes) {
    HGLOBAL hMem = GlobalAlloc(GMEM_MOVEABLE, bytes.empty() ? 1u : bytes.size());
    CHECK(hMem != nullptr);
    if (!bytes.empty()) {
        void* p = GlobalLock(hMem);
        CHECK(p != nullptr);
        std::memcpy(p, bytes.data(), bytes.size());
        GlobalUnlock(hMem);
    }
    IStream* stream = nullptr;
    HRESULT hr = CreateStreamOnHGlobal(hMem, TRUE, &stream);
    CHECK(SUCCEEDED(hr) && stream != nullptr);
    if (bytes.empty()) {
        ULARGE_INTEGER zero{};
        stream->SetSize(zero);
    }
    return stream;
}

HRESULT InvokeProvider(
    IClassFactory* factory,
    const std::vector<std::uint8_t>& zipBytes,
    UINT cx,
    HBITMAP* outBmp,
    WTS_ALPHATYPE* outAlpha) {
    IInitializeWithStream* initStream = nullptr;
    HRESULT hr = factory->CreateInstance(nullptr, IID_PPV_ARGS(&initStream));
    CHECK(SUCCEEDED(hr) && initStream != nullptr);

    IStream* stream = CreateStreamFromBytes(zipBytes);
    hr = initStream->Initialize(stream, STGM_READ);
    stream->Release();
    CHECK(SUCCEEDED(hr));

    IThumbnailProvider* provider = nullptr;
    hr = initStream->QueryInterface(IID_PPV_ARGS(&provider));
    CHECK(SUCCEEDED(hr) && provider != nullptr);

    HRESULT thumbHr = provider->GetThumbnail(cx, outBmp, outAlpha);
    provider->Release();
    initStream->Release();
    return thumbHr;
}

} // namespace

int main() {
    HRESULT hr = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
    CHECK(SUCCEEDED(hr));

    HMODULE dll = LoadLibraryW(L"LabelCraft.ShellExt.dll");
    if (!dll) {
        std::fprintf(stderr, "Failed to load LabelCraft.ShellExt.dll (err=%lu)\n", GetLastError());
        return 1;
    }

    auto getClassObject = reinterpret_cast<PfnDllGetClassObject>(reinterpret_cast<void*>(GetProcAddress(dll, "DllGetClassObject")));
    auto canUnloadNow = reinterpret_cast<PfnDllCanUnloadNow>(reinterpret_cast<void*>(GetProcAddress(dll, "DllCanUnloadNow")));
    CHECK(getClassObject != nullptr && canUnloadNow != nullptr);

    IClassFactory* factory = nullptr;
    hr = getClassObject(CLSID_LabelCraftThumbnailProvider, IID_PPV_ARGS(&factory));
    CHECK(SUCCEEDED(hr) && factory != nullptr);

    // TC-SHL-06: Valid Stored & Deflate ZIP with 320x200 PNG across multiple cx sizes
    auto validPng = CreateTestPng(320, 200);
    auto validCrc = labelcraft::shellext::ComputeCrc32(validPng.data(), validPng.size());

    auto storedZip = BuildSingleEntryZip("preview.png", validPng, 0, static_cast<std::uint32_t>(validPng.size()), validCrc);
    {
        UINT sizes[] = {64, 256, 512};
        for (UINT cx : sizes) {
            HBITMAP bmp = nullptr;
            WTS_ALPHATYPE alpha = WTSAT_UNKNOWN;
            hr = InvokeProvider(factory, storedZip, cx, &bmp, &alpha);
            CHECK(SUCCEEDED(hr) && bmp != nullptr && alpha == WTSAT_ARGB);

            BITMAP bm{};
            int got = GetObjectW(bmp, sizeof(bm), &bm);
            CHECK(got == sizeof(bm));
            CHECK(bm.bmBitsPixel == 32);
            CHECK(bm.bmWidth > 0 && bm.bmHeight > 0);
            CHECK(static_cast<UINT>(bm.bmWidth) <= cx && static_cast<UINT>(bm.bmHeight) <= cx);
            CHECK(static_cast<UINT>(bm.bmWidth) <= 320 && static_cast<UINT>(bm.bmHeight) <= 200);
            DeleteObject(bmp);
        }
    }

    auto deflatedPayload = WrapAsDeflateStoredBlocks(validPng);
    auto deflateZip = BuildSingleEntryZip("preview.png", deflatedPayload, 8, static_cast<std::uint32_t>(validPng.size()), validCrc);
    {
        HBITMAP bmp = nullptr;
        WTS_ALPHATYPE alpha = WTSAT_UNKNOWN;
        hr = InvokeProvider(factory, deflateZip, 128, &bmp, &alpha);
        CHECK(SUCCEEDED(hr) && bmp != nullptr && alpha == WTSAT_ARGB);
        BITMAP bm{};
        CHECK(GetObjectW(bmp, sizeof(bm), &bm) == sizeof(bm));
        CHECK(bm.bmWidth == 128 && bm.bmHeight == 80);
        DeleteObject(bmp);
    }

    // TC-SHL-07: Negative & adversarial cases must all return E_FAIL without crash
    auto assertFail = [&](const char* label, const std::vector<std::uint8_t>& data) {
        HBITMAP bmp = nullptr;
        WTS_ALPHATYPE alpha = WTSAT_UNKNOWN;
        HRESULT res = InvokeProvider(factory, data, 256, &bmp, &alpha);
        if (res != E_FAIL || bmp != nullptr) {
            std::fprintf(stderr, "Expected E_FAIL for case '%s', got hr=0x%08lx\n", label, static_cast<unsigned long>(res));
            std::abort();
        }
    };

    // 1. Empty & non-ZIP
    assertFail("empty", {});
    assertFail("random_bytes", {'n', 'o', 't', '-', 'a', '-', 'z', 'i', 'p', '!'});

    // 2. Missing preview.png
    auto missingPreviewZip = BuildSingleEntryZip("template.json", {'{', '}'}, 0, 2, labelcraft::shellext::ComputeCrc32(reinterpret_cast<const std::uint8_t*>("{}"), 2));
    assertFail("missing_preview", missingPreviewZip);

    // 3. Truncated ZIP
    std::vector<std::uint8_t> truncated(storedZip.begin(), storedZip.begin() + storedZip.size() / 2);
    assertFail("truncated_zip", truncated);

    // 4. Corrupted Deflate stream
    auto badDeflateZip = BuildSingleEntryZip("preview.png", {0xFFu, 0xFFu, 0x00u, 0x11u}, 8, 100, 0x12345678u);
    assertFail("corrupted_deflate", badDeflateZip);

    // 5. Declared uncompressed size > 4 MB
    auto declaredOver4MbZip = BuildSingleEntryZip("preview.png", validPng, 0, 5u * 1024u * 1024u, validCrc);
    assertFail("declared_over_4mb", declaredOver4MbZip);

    // 6. Zip Bomb (claims 100 bytes in header, actually inflates > 4 MB)
    auto bombDeflate = BuildDeflateZipBombOver4MB();
    auto bombZip = BuildSingleEntryZip("preview.png", bombDeflate, 8, 100u, 0u);
    assertFail("zip_bomb_over_4mb", bombZip);

    // 7. Oversized PNG dimensions (> 2048x2048)
    auto oversizedPng = CreateTestPng(2100, 100);
    auto oversizedCrc = labelcraft::shellext::ComputeCrc32(oversizedPng.data(), oversizedPng.size());
    auto oversizedZip = BuildSingleEntryZip("preview.png", oversizedPng, 0, static_cast<std::uint32_t>(oversizedPng.size()), oversizedCrc);
    assertFail("png_dimension_over_2048", oversizedZip);

    // 8. Re-initialize attempt must fail cleanly without leaking stream
    {
        IInitializeWithStream* initStream = nullptr;
        hr = factory->CreateInstance(nullptr, IID_PPV_ARGS(&initStream));
        CHECK(SUCCEEDED(hr) && initStream != nullptr);
        IStream* s1 = CreateStreamFromBytes(storedZip);
        IStream* s2 = CreateStreamFromBytes(storedZip);
        CHECK(SUCCEEDED(initStream->Initialize(s1, STGM_READ)));
        CHECK(FAILED(initStream->Initialize(s2, STGM_READ)));
        s1->Release();
        s2->Release();
        initStream->Release();
    }

    factory->Release();
    CHECK(canUnloadNow() == S_OK);

    FreeLibrary(dll);
    CoUninitialize();

    std::printf("ALL LabelCraft.ShellExt tests passed (TC-SHL-06 & TC-SHL-07).\n");
    return 0;
}

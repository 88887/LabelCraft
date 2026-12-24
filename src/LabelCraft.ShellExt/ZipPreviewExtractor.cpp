#include "ZipPreviewExtractor.h"

#include <algorithm>
#include <array>
#include <cctype>
#include <cstring>
#include <string>

namespace labelcraft::shellext {
namespace {

inline std::uint16_t ReadLe16(const std::uint8_t* p) {
    return static_cast<std::uint16_t>(p[0]) |
           (static_cast<std::uint16_t>(p[1]) << 8);
}

inline std::uint32_t ReadLe32(const std::uint8_t* p) {
    return static_cast<std::uint32_t>(p[0]) |
           (static_cast<std::uint32_t>(p[1]) << 8) |
           (static_cast<std::uint32_t>(p[2]) << 16) |
           (static_cast<std::uint32_t>(p[3]) << 24);
}

bool IsPreviewPngEntryName(const char* name, std::size_t len) {
    if (!name || len == 0 || len > 64) {
        return false;
    }

    std::string s(name, len);
    for (char& ch : s) {
        if (ch == '\\') {
            ch = '/';
        }
        ch = static_cast<char>(std::tolower(static_cast<unsigned char>(ch)));
    }

    if (s.rfind("./", 0) == 0) {
        s.erase(0, 2);
    }

    return s == "preview.png";
}

// ---------------------------------------------------------------------------
// Minimal, bounds-checked RFC 1951 (DEFLATE) Inflate decoder with hard output cap
// ---------------------------------------------------------------------------

struct BitReader {
    const std::uint8_t* data;
    std::size_t size;
    std::size_t bytePos = 0;
    std::uint32_t bitBuf = 0;
    int bitCount = 0;

    bool EnsureBits(int n) {
        while (bitCount < n) {
            if (bytePos >= size) {
                return false;
            }
            bitBuf |= static_cast<std::uint32_t>(data[bytePos++]) << bitCount;
            bitCount += 8;
        }
        return true;
    }

    bool ReadBits(int n, std::uint32_t& out) {
        if (n == 0) {
            out = 0;
            return true;
        }
        if (!EnsureBits(n)) {
            return false;
        }
        out = bitBuf & ((1u << n) - 1u);
        bitBuf >>= n;
        bitCount -= n;
        return true;
    }

    void AlignToByte() {
        int discard = bitCount & 7;
        bitBuf >>= discard;
        bitCount -= discard;
    }

    bool ReadAlignedBytes(std::uint8_t* dst, std::size_t count) {
        AlignToByte();
        while (count > 0 && bitCount >= 8) {
            *dst++ = static_cast<std::uint8_t>(bitBuf & 0xFFu);
            bitBuf >>= 8;
            bitCount -= 8;
            --count;
        }
        if (count == 0) {
            return true;
        }
        if (bytePos > size || count > size - bytePos) {
            return false;
        }
        std::memcpy(dst, data + bytePos, count);
        bytePos += count;
        return true;
    }
};

struct HuffmanTable {
    static constexpr int kMaxBits = 15;
    std::array<int, kMaxBits + 1> count{};
    std::vector<int> symbols;

    bool Build(const int* lengths, int numSymbols) {
        count.fill(0);
        for (int i = 0; i < numSymbols; ++i) {
            int len = lengths[i];
            if (len < 0 || len > kMaxBits) {
                return false;
            }
            if (len > 0) {
                count[len]++;
            }
        }

        // Validate Kraft inequality (allow incomplete single-symbol distance table)
        int left = 1;
        for (int len = 1; len <= kMaxBits; ++len) {
            left <<= 1;
            left -= count[len];
            if (left < 0) {
                return false; // over-subscribed
            }
        }

        std::array<int, kMaxBits + 1> offsets{};
        int total = 0;
        for (int len = 1; len <= kMaxBits; ++len) {
            offsets[len] = total;
            total += count[len];
        }

        symbols.assign(static_cast<std::size_t>(total), 0);
        for (int sym = 0; sym < numSymbols; ++sym) {
            int len = lengths[sym];
            if (len > 0) {
                symbols[static_cast<std::size_t>(offsets[len]++)] = sym;
            }
        }
        return true;
    }

    bool Decode(BitReader& br, int& outSym) const {
        int code = 0;
        int first = 0;
        int index = 0;
        for (int len = 1; len <= kMaxBits; ++len) {
            std::uint32_t bit = 0;
            if (!br.ReadBits(1, bit)) {
                return false;
            }
            code |= static_cast<int>(bit);
            int cnt = count[len];
            if (code - cnt < first) {
                std::size_t idx = static_cast<std::size_t>(index + (code - first));
                if (idx >= symbols.size()) {
                    return false;
                }
                outSym = symbols[idx];
                return true;
            }
            index += cnt;
            first += cnt;
            first <<= 1;
            code <<= 1;
        }
        return false;
    }
};

bool BuildFixedTables(HuffmanTable& litLen, HuffmanTable& dist) {
    int litLengths[288];
    for (int i = 0; i <= 143; ++i) litLengths[i] = 8;
    for (int i = 144; i <= 255; ++i) litLengths[i] = 9;
    for (int i = 256; i <= 279; ++i) litLengths[i] = 7;
    for (int i = 280; i <= 287; ++i) litLengths[i] = 8;

    int distLengths[32];
    for (int i = 0; i < 32; ++i) distLengths[i] = 5;

    return litLen.Build(litLengths, 288) && dist.Build(distLengths, 32);
}

bool BuildDynamicTables(BitReader& br, HuffmanTable& litLen, HuffmanTable& dist) {
    std::uint32_t hlitRaw = 0, hdistRaw = 0, hclenRaw = 0;
    if (!br.ReadBits(5, hlitRaw) || !br.ReadBits(5, hdistRaw) || !br.ReadBits(4, hclenRaw)) {
        return false;
    }

    int hlit = static_cast<int>(hlitRaw) + 257;
    int hdist = static_cast<int>(hdistRaw) + 1;
    int hclen = static_cast<int>(hclenRaw) + 4;
    if (hlit > 286 || hdist > 30) {
        return false;
    }

    static constexpr int kOrder[19] = {
        16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15
    };

    int codeLenLengths[19]{};
    for (int i = 0; i < hclen; ++i) {
        std::uint32_t v = 0;
        if (!br.ReadBits(3, v)) {
            return false;
        }
        codeLenLengths[kOrder[i]] = static_cast<int>(v);
    }

    HuffmanTable codeLenTable;
    if (!codeLenTable.Build(codeLenLengths, 19)) {
        return false;
    }

    int totalCodes = hlit + hdist;
    std::vector<int> lengths(static_cast<std::size_t>(totalCodes), 0);
    int idx = 0;
    while (idx < totalCodes) {
        int sym = 0;
        if (!codeLenTable.Decode(br, sym)) {
            return false;
        }

        if (sym <= 15) {
            lengths[static_cast<std::size_t>(idx++)] = sym;
        } else if (sym == 16) {
            if (idx == 0) {
                return false;
            }
            std::uint32_t extra = 0;
            if (!br.ReadBits(2, extra)) {
                return false;
            }
            int repeat = 3 + static_cast<int>(extra);
            int prev = lengths[static_cast<std::size_t>(idx - 1)];
            if (idx + repeat > totalCodes) {
                return false;
            }
            for (int r = 0; r < repeat; ++r) {
                lengths[static_cast<std::size_t>(idx++)] = prev;
            }
        } else if (sym == 17) {
            std::uint32_t extra = 0;
            if (!br.ReadBits(3, extra)) {
                return false;
            }
            int repeat = 3 + static_cast<int>(extra);
            if (idx + repeat > totalCodes) {
                return false;
            }
            idx += repeat; // already zero-initialized
        } else if (sym == 18) {
            std::uint32_t extra = 0;
            if (!br.ReadBits(7, extra)) {
                return false;
            }
            int repeat = 11 + static_cast<int>(extra);
            if (idx + repeat > totalCodes) {
                return false;
            }
            idx += repeat; // already zero-initialized
        } else {
            return false;
        }
    }

    if (lengths[256] == 0) {
        return false; // End-of-block symbol must be present
    }

    return litLen.Build(lengths.data(), hlit) &&
           dist.Build(lengths.data() + hlit, hdist);
}

bool InflateBounded(
    const std::uint8_t* src,
    std::size_t srcSize,
    std::size_t maxOutputBytes,
    std::vector<std::uint8_t>& out) {
    out.clear();
    BitReader br{src, srcSize};

    static constexpr int kLenBase[29] = {
        3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31,
        35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258
    };
    static constexpr int kLenExtra[29] = {
        0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2,
        3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0
    };
    static constexpr int kDistBase[30] = {
        1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193,
        257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577
    };
    static constexpr int kDistExtra[30] = {
        0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6,
        7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13
    };

    bool isFinal = false;
    while (!isFinal) {
        std::uint32_t bfinal = 0, btype = 0;
        if (!br.ReadBits(1, bfinal) || !br.ReadBits(2, btype)) {
            return false;
        }
        isFinal = (bfinal != 0);

        if (btype == 0) {
            std::uint8_t hdr[4]{};
            if (!br.ReadAlignedBytes(hdr, 4)) {
                return false;
            }
            std::uint16_t len = ReadLe16(hdr);
            std::uint16_t nlen = ReadLe16(hdr + 2);
            if (static_cast<std::uint16_t>(~len) != nlen) {
                return false;
            }
            if (out.size() + len > maxOutputBytes) {
                return false;
            }
            std::size_t oldSize = out.size();
            out.resize(oldSize + len);
            if (len > 0 && !br.ReadAlignedBytes(out.data() + oldSize, len)) {
                return false;
            }
        } else if (btype == 1 || btype == 2) {
            HuffmanTable litLen, dist;
            bool ok = (btype == 1)
                ? BuildFixedTables(litLen, dist)
                : BuildDynamicTables(br, litLen, dist);
            if (!ok) {
                return false;
            }

            for (;;) {
                int sym = 0;
                if (!litLen.Decode(br, sym)) {
                    return false;
                }
                if (sym < 256) {
                    if (out.size() >= maxOutputBytes) {
                        return false; // Zip bomb guard
                    }
                    out.push_back(static_cast<std::uint8_t>(sym));
                } else if (sym == 256) {
                    break;
                } else {
                    int lenIdx = sym - 257;
                    if (lenIdx < 0 || lenIdx >= 29) {
                        return false;
                    }
                    std::uint32_t extraLen = 0;
                    if (!br.ReadBits(kLenExtra[lenIdx], extraLen)) {
                        return false;
                    }
                    std::size_t matchLen = static_cast<std::size_t>(kLenBase[lenIdx] + static_cast<int>(extraLen));

                    int distSym = 0;
                    if (!dist.Decode(br, distSym) || distSym < 0 || distSym >= 30) {
                        return false;
                    }
                    std::uint32_t extraDist = 0;
                    if (!br.ReadBits(kDistExtra[distSym], extraDist)) {
                        return false;
                    }
                    std::size_t matchDist = static_cast<std::size_t>(kDistBase[distSym] + static_cast<int>(extraDist));
                    if (matchDist == 0 || matchDist > out.size()) {
                        return false;
                    }
                    if (out.size() + matchLen > maxOutputBytes) {
                        return false; // Zip bomb guard
                    }
                    for (std::size_t i = 0; i < matchLen; ++i) {
                        std::uint8_t b = out[out.size() - matchDist];
                        out.push_back(b);
                    }
                }
            }
        } else {
            return false; // Reserved block type 3
        }
    }

    return true;
}

bool HasPngSignature(const std::vector<std::uint8_t>& bytes) {
    static constexpr std::uint8_t kPngSig[8] = {0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A};
    return bytes.size() >= 8 && std::memcmp(bytes.data(), kPngSig, 8) == 0;
}

} // namespace

std::uint32_t ComputeCrc32(const std::uint8_t* data, std::size_t size) {
    std::uint32_t crc = 0xFFFFFFFFu;
    for (std::size_t i = 0; i < size; ++i) {
        crc ^= data[i];
        for (int b = 0; b < 8; ++b) {
            std::uint32_t mask = -(crc & 1u);
            crc = (crc >> 1) ^ (0xEDB88320u & mask);
        }
    }
    return ~crc;
}

bool ExtractPreviewPngFromZipBytes(
    const std::uint8_t* zipData,
    std::size_t zipSize,
    std::vector<std::uint8_t>& outPngBytes) {
    outPngBytes.clear();

    if (!zipData || zipSize < 22 || zipSize > kMaxArchiveBytes) {
        return false;
    }

    // Locate End of Central Directory (EOCD) scanning backwards up to 65535 + 22 bytes.
    std::size_t maxSearch = std::min<std::size_t>(zipSize, 65535u + 22u);
    std::size_t eocdOffset = zipSize;
    for (std::size_t back = 22; back <= maxSearch; ++back) {
        std::size_t pos = zipSize - back;
        if (ReadLe32(zipData + pos) == 0x06054B50u) {
            std::uint16_t commentLen = ReadLe16(zipData + pos + 20);
            if (pos + 22u + commentLen == zipSize) {
                eocdOffset = pos;
                break;
            }
        }
    }

    if (eocdOffset == zipSize) {
        return false;
    }

    std::uint16_t totalEntries = ReadLe16(zipData + eocdOffset + 10);
    std::uint32_t cdSize = ReadLe32(zipData + eocdOffset + 12);
    std::uint32_t cdOffset = ReadLe32(zipData + eocdOffset + 16);

    if (static_cast<std::uint64_t>(cdOffset) + cdSize > eocdOffset) {
        return false;
    }

    std::size_t cursor = cdOffset;
    std::size_t cdEnd = static_cast<std::size_t>(cdOffset) + cdSize;
    for (std::uint16_t i = 0; i < totalEntries; ++i) {
        if (cursor + 46u > cdEnd) {
            return false;
        }
        if (ReadLe32(zipData + cursor) != 0x02014B50u) {
            return false;
        }

        std::uint16_t flags = ReadLe16(zipData + cursor + 8);
        std::uint16_t method = ReadLe16(zipData + cursor + 10);
        std::uint32_t expectedCrc = ReadLe32(zipData + cursor + 16);
        std::uint32_t compSize = ReadLe32(zipData + cursor + 20);
        std::uint32_t uncompSize = ReadLe32(zipData + cursor + 24);
        std::uint16_t nameLen = ReadLe16(zipData + cursor + 28);
        std::uint16_t extraLen = ReadLe16(zipData + cursor + 30);
        std::uint16_t commentLen = ReadLe16(zipData + cursor + 32);
        std::uint32_t localHeaderOffset = ReadLe32(zipData + cursor + 42);

        std::size_t entryTotal = 46u + nameLen + extraLen + commentLen;
        if (cursor + entryTotal > cdEnd) {
            return false;
        }

        const char* namePtr = reinterpret_cast<const char*>(zipData + cursor + 46u);
        if (IsPreviewPngEntryName(namePtr, nameLen)) {
            // Reject encrypted entries
            if ((flags & 0x0001u) != 0) {
                return false;
            }
            // Enforce hard 4 MB uncompressed & compressed bounds
            if (uncompSize == 0 || uncompSize > kMaxPreviewPngBytes || compSize > kMaxPreviewPngBytes) {
                return false;
            }
            if (localHeaderOffset > zipSize || zipSize - localHeaderOffset < 30u) {
                return false;
            }

            const std::uint8_t* lfh = zipData + localHeaderOffset;
            if (ReadLe32(lfh) != 0x04034B50u) {
                return false;
            }

            std::uint16_t lfhNameLen = ReadLe16(lfh + 26);
            std::uint16_t lfhExtraLen = ReadLe16(lfh + 28);
            std::uint64_t dataOffset = static_cast<std::uint64_t>(localHeaderOffset) + 30u + lfhNameLen + lfhExtraLen;
            if (dataOffset > zipSize || compSize > zipSize - dataOffset) {
                return false;
            }

            const std::uint8_t* payload = zipData + dataOffset;
            if (method == 0) {
                if (compSize != uncompSize) {
                    return false;
                }
                outPngBytes.assign(payload, payload + compSize);
            } else if (method == 8) {
                std::vector<std::uint8_t> inflated;
                inflated.reserve(std::min<std::size_t>(uncompSize, 256u * 1024u));
                if (!InflateBounded(payload, compSize, kMaxPreviewPngBytes, inflated)) {
                    return false;
                }
                if (inflated.size() != uncompSize) {
                    return false;
                }
                outPngBytes.swap(inflated);
            } else {
                return false; // Unsupported compression method
            }

            if (ComputeCrc32(outPngBytes.data(), outPngBytes.size()) != expectedCrc) {
                outPngBytes.clear();
                return false;
            }

            if (!HasPngSignature(outPngBytes)) {
                outPngBytes.clear();
                return false;
            }

            return true;
        }

        cursor += entryTotal;
    }

    return false;
}

} // namespace labelcraft::shellext

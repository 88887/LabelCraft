#pragma once

#include <cstddef>
#include <cstdint>
#include <vector>

namespace labelcraft::shellext {

constexpr std::size_t kMaxArchiveBytes = 64u * 1024u * 1024u;      // 64 MB 流读取上限
constexpr std::size_t kMaxPreviewPngBytes = 4u * 1024u * 1024u;    // 4 MB preview.png 解压硬上限
constexpr std::uint32_t kMaxPreviewDimension = 2048u;              // PNG 宽高硬上限 2048x2048

// 从只读 ZIP 字节缓冲区中安全提取 preview.png（支持 Stored=0 与 Deflate=8）。
// 严格执行大小上限、边界校验、防 Zip Bomb 与 CRC32 校验；任何异常返回 false。
bool ExtractPreviewPngFromZipBytes(
    const std::uint8_t* zipData,
    std::size_t zipSize,
    std::vector<std::uint8_t>& outPngBytes);

// 计算标准 IEEE 802.3 CRC32（同时供测试复用）。
std::uint32_t ComputeCrc32(const std::uint8_t* data, std::size_t size);

} // namespace labelcraft::shellext

// mkvsdc_shader_extract: collects every Xbox 360 shader container from this game's Unreal Engine 3
// packages (Asset\*.xxx), so the native renderer's shader cache can be built from the player's own disc
// files, with no dump run (tools/nr_build_shader_cache.py, NOTES.md "Native renderer").
//
//   mkvsdc_shader_extract <game folder> [<update folder>] <out folder>
//
// Package layout (big endian): tag 9E2A83C1, version, header size, "MK8 ", 0x1E, folder string, flags,
// 7 count/offset words, a zero word, GUID, generations, engine/cooker versions, compression flag 2 (LZO), chunk count,
// then {offset, size, compressed offset, compressed size} per chunk. Small packages are instead one
// compressed chunk from byte 0. A chunk is: tag, block size, total compressed / uncompressed size, a
// {compressed, uncompressed} pair per block, then the LZO1X blocks.
// Output: <xxh3 of the container, 16 hex digits>.bin, the names the game's own dump uses
// (mkvsdc_native_shader_dump).
#include <algorithm>
#include <atomic>
#include <cstdint>
#include <cstdio>
#include <filesystem>
#include <fstream>
#include <mutex>
#include <string>
#include <thread>
#include <unordered_set>
#include <vector>

#include <xxhash.h>

namespace fs = std::filesystem;
using Bytes = std::vector<uint8_t>;

namespace {
constexpr uint32_t kTag = 0x9E2A83C1;

uint32_t Be32(const uint8_t* p) {
  return uint32_t(p[0]) << 24 | uint32_t(p[1]) << 16 | uint32_t(p[2]) << 8 | p[3];
}

// LZO1X decoder written from the stream format. Every read and copy is bounds checked. Returns the
// number of bytes produced, or -1 for a damaged stream.
int64_t Lzo1x(const uint8_t* in, size_t in_size, uint8_t* out, size_t out_size) {
  size_t ip = 0, op = 0;
  bool ok = true;
  auto byte = [&]() -> uint32_t {
    if (ip >= in_size) {
      ok = false;
      return 0;
    }
    return in[ip++];
  };
  auto length = [&](uint32_t bits, uint32_t mask) -> size_t {
    if (bits) return bits;
    size_t n = mask;
    for (;;) {
      const uint32_t b = byte();
      if (!ok) return 0;
      if (b) return n + b;
      n += 255;
    }
  };
  auto literals = [&](size_t n) {
    if (n > in_size - ip || n > out_size - op) {
      ok = false;
      return;
    }
    std::copy_n(in + ip, n, out + op);
    ip += n;
    op += n;
  };
  auto match = [&](size_t dist, size_t n) {
    if (dist == 0 || dist > op || n > out_size - op) {
      ok = false;
      return;
    }
    for (; n; --n, ++op) out[op] = out[op - dist];
  };

  // state: literals copied by the previous instruction (0..3), 4 = a long literal run.
  uint32_t state = 0;
  if (in_size && in[0] > 17) {
    const size_t n = in[ip++] - 17;
    literals(n);
    state = n < 4 ? uint32_t(n) : 4;
  }
  while (ok) {
    const uint32_t t = byte();
    if (!ok) break;
    uint32_t next = 0;
    if (t >= 64) {
      const uint32_t h = byte();
      match((h << 3) + ((t >> 2) & 7) + 1, (t >> 5) + 1);
      next = t & 3;
    } else if (t >= 32) {
      const size_t n = length(t & 31, 31) + 2;
      const uint32_t lo = byte(), hi = byte();
      match(((hi << 8 | lo) >> 2) + 1, n);
      next = lo & 3;
    } else if (t >= 16) {
      const size_t n = length(t & 7, 7) + 2;
      const uint32_t lo = byte(), hi = byte();
      const size_t dist = (size_t(t & 8) << 11) + ((hi << 8 | lo) >> 2);
      if (dist == 0) return ok ? int64_t(op) : -1;  // end of stream
      match(dist + 16384, n);
      next = lo & 3;
    } else if (state == 0) {
      literals(length(t, 15) + 3);
      state = 4;
      continue;
    } else {
      const uint32_t h = byte();
      const bool far_match = state == 4;
      match((h << 2) + (t >> 2) + (far_match ? 2049 : 1), far_match ? 3 : 2);
      next = t & 3;
    }
    if (!ok) break;
    literals(next);
    state = next;
  }
  return -1;
}

// One compressed chunk at p, appended to out.
bool Chunk(const uint8_t* p, size_t avail, Bytes& out) {
  if (avail < 16 || Be32(p) != kTag) return false;
  const uint32_t block = Be32(p + 4), total = Be32(p + 12);
  if (!block || block > (1u << 24) || total > (1u << 30)) return false;
  const size_t blocks = (size_t(total) + block - 1) / block;
  size_t data = 16 + blocks * 8;
  if (data > avail) return false;
  size_t at = out.size(), done = 0;
  out.resize(at + total);
  for (size_t i = 0; i < blocks; ++i) {
    const uint32_t c = Be32(p + 16 + i * 8), u = Be32(p + 20 + i * 8);
    if (c > avail - data || u > total - done) return false;
    if (Lzo1x(p + data, c, out.data() + at + done, u) != int64_t(u)) return false;
    data += c;
    done += u;
  }
  return done == total;
}

// The package's chunks, each decompressed into its own buffer (a shader never crosses an export, and an
// export can cross a chunk, so neighbouring chunks are joined).
bool Unpack(const Bytes& file, Bytes& out, int depth = 0) {
  const uint8_t* b = file.data();
  const size_t size = file.size();
  if (size < 32 || Be32(b) != kTag || depth > 2) return false;
  if (Be32(b + 4) == 0x20000) {  // whole package compressed
    Bytes whole;
    return Chunk(b, size, whole) && Unpack(whole, out, depth + 1);
  }
  size_t o = 20;
  const uint32_t name = Be32(b + o);
  if (name > 1024 || o + 4 + name + 80 > size) return false;
  o += 4 + name + 32 + 4 + 16;  // folder string, flags + 7 words, one zero word, GUID
  const uint32_t generations = Be32(b + o);
  if (generations > 64) return false;
  o += 4 + size_t(generations) * 12;
  if (o + 16 > size) return false;
  // Some packages carry two generation words instead of three: find {2 = LZO, count, first chunk}.
  size_t table = 0;
  for (size_t t = o >= 16 ? o - 16 : 0; t + 24 <= size && t < o + 64; ++t) {
    if (Be32(b + t) != 2) continue;
    const uint32_t n = Be32(b + t + 4);
    if (n == 0 || n > 65536 || t + 8 + size_t(n) * 16 > size) continue;
    const uint32_t first = Be32(b + t + 16);
    if (first >= t && first <= size - 4 && Be32(b + first) == kTag) {
      table = t;
      break;
    }
  }
  if (!table) {  // not compressed
    out = file;
    return true;
  }
  const uint32_t n = Be32(b + table + 4);
  for (uint32_t i = 0; i < n; ++i) {
    const uint8_t* e = b + table + 8 + size_t(i) * 16;
    const uint32_t at = Be32(e + 8), len = Be32(e + 12);
    if (at > size || len > size - at || !Chunk(b + at, len, out)) return false;
  }
  return true;
}
}  // namespace

int main(int argc, char** argv) {
  if (argc != 3 && argc != 4) {
    std::fprintf(stderr, "usage: mkvsdc_shader_extract <game folder> [<update folder>] <out folder>\n");
    return 1;
  }
  const fs::path out_dir = argv[argc - 1];
  std::vector<fs::path> files;
  std::error_code ec;
  for (int a = 1; a < argc - 1; ++a)
  for (fs::recursive_directory_iterator it(argv[a], ec), end; it != end; it.increment(ec)) {
    if (ec) break;
    std::string ext = it->path().extension().string();
    std::transform(ext.begin(), ext.end(), ext.begin(), [](unsigned char c) { return char(std::tolower(c)); });
    if ((ext == ".xxx" || ext == ".xex") && it->is_regular_file()) files.push_back(it->path());
  }
  if (files.empty()) {
    std::fprintf(stderr, "no .xxx packages under %s\n", argv[1]);
    return 1;
  }
  fs::create_directories(out_dir, ec);

  std::mutex lock;
  std::unordered_set<uint64_t> seen;
  std::atomic<size_t> next{0}, failed{0}, found{0};
  std::atomic<bool> write_error{false};
  auto worker = [&] {
    for (size_t i; (i = next.fetch_add(1)) < files.size();) {
      Bytes raw, data;
      {
        std::ifstream in(files[i], std::ios::binary | std::ios::ate);
        if (in) {
          raw.resize(size_t(in.tellg()));
          in.seekg(0);
          in.read(reinterpret_cast<char*>(raw.data()), std::streamsize(raw.size()));
        }
      }
      // The TU1 default.xex is stored decrypted and uncompressed (tools/xex_tu.py): scanned as it is.
      const bool xex = raw.size() > 4 && Be32(raw.data()) == 0x58455832;
      if (xex) data = raw;
      if (raw.empty() || (!xex && !Unpack(raw, data))) {
        ++failed;
        std::fprintf(stderr, "could not unpack %s\n", files[i].string().c_str());
        continue;
      }
      // Container: 102A1100 (pixel) / 102A1101 (vertex), virtual size, physical size.
      for (size_t o = 0; o + 36 <= data.size(); ++o) {
        const uint8_t* p = data.data() + o;
        if (p[0] != 0x10 || p[1] != 0x2A || p[2] != 0x11 || p[3] > 1) continue;
        const uint64_t v = Be32(p + 4), ph = Be32(p + 8), size = v + ph;
        if (v < 36 || ph == 0 || (ph & 3) || size > (1u << 20) || size > data.size() - o) continue;
        ++found;
        const uint64_t hash = XXH3_64bits(p, size_t(size));
        {
          std::lock_guard<std::mutex> g(lock);
          if (!seen.insert(hash).second) continue;
        }
        char name[32];
        std::snprintf(name, sizeof name, "%016llX.bin", static_cast<unsigned long long>(hash));
        std::ofstream of(out_dir / name, std::ios::binary | std::ios::trunc);
        of.write(reinterpret_cast<const char*>(p), std::streamsize(size));
        if (!of) write_error = true;
      }
    }
  };
  // Capped: every worker holds one unpacked package (up to a few hundred MB).
  const unsigned threads = std::clamp(std::thread::hardware_concurrency() / 2, 1u, 8u);
  std::vector<std::thread> pool;
  for (unsigned t = 0; t < threads; ++t) pool.emplace_back(worker);
  for (auto& t : pool) t.join();
  std::printf("%zu packages, %zu failed, %zu shaders found, %zu different\n", files.size(), failed.load(),
              found.load(), seen.size());
  return (failed || write_error || seen.empty()) ? 2 : 0;
}

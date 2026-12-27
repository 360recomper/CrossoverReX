// Development only (--mkvsdc_heap_check=2560): watches one size of the game's memory blocks. A block that was handed back
// and then written to by somebody is logged with who had it, who gave it back and who runs now.
// The game's allocator (sub_82798BA8 / sub_82797E30, called with its lock held) keeps each 64 KB page for one size;
// a free block's first two words are the next free block and how many are free in a row.
#include <algorithm>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <map>
#include <mutex>
#include <string>
#include <unordered_map>

#include <rex/cvar.h>
#include <rex/logging.h>
#include <rex/ppc/function.h>

REXCVAR_DEFINE_INT32(mkvsdc_heap_check, 0, "mkvsdc", "Watch free memory blocks of this size for stray writes (0 = off; development)");

namespace {
struct Block {
  uint32_t size = 0, had[14] = {}, gave[14] = {}, next = 0, count = 0;
};
std::unordered_map<uint32_t, Block> g_used, g_free;
std::map<uint32_t, Block> g_all;  // every block in use
std::mutex g_all_lock;
int g_reports = 0;

uint32_t Load32(const uint8_t *base, uint32_t a) {
  const uint8_t *p = base + a;
  return uint32_t(p[0]) << 24 | uint32_t(p[1]) << 16 | uint32_t(p[2]) << 8 | p[3];
}

void Callers(PPCContext &ctx, const uint8_t *base, uint32_t (&out)[14]) {
  uint32_t sp = ctx.r1.u32;
  const uint32_t top = Load32(base, ctx.r13.u32 + 0x70);  // where this thread's stack begins
  out[0] = uint32_t(ctx.lr);
  for (int i = 1; i < 14; ++i) {
    const uint32_t up = sp >= 0x10000 && sp < top ? Load32(base, sp) : 0;
    if (up <= sp || up - sp > 0x20000 || up >= top) break;
    out[i] = Load32(base, up - 8);
    sp = up;
  }
}

std::string Text(const uint32_t (&a)[14]) {
  std::string s;
  char b[12];
  for (uint32_t x : a) {
    if (!x) break;
    std::snprintf(b, sizeof b, " %08X", x);
    s += b;
  }
  return s;
}

std::string Bytes(const uint8_t *base, uint32_t a, int n) {
  std::string s;
  char b[4];
  for (int i = 0; i < n; ++i) {
    std::snprintf(b, sizeof b, i % 4 ? "%02X" : " %02X", base[a + i]);
    s += b;
  }
  return s;
}

// The page's own record: 8 blocks in use, 12 its size class (16 = block size).
uint32_t PageOf(const uint8_t *base, uint32_t heap, uint32_t p) {
  const uint32_t table = Load32(base, heap + ((p >> 27) + 846) * 4);
  return table ? table + ((p >> 11) & 0xFFE0) : 0;
}

void Check(PPCContext &ctx, const uint8_t *base, uint32_t size) {
  for (auto it = g_free.begin(); it != g_free.end();) {
    const uint32_t p = it->first;
    const Block &b = it->second;
    if (Load32(base, p) == b.next && Load32(base, p + 4) == b.count) { ++it; continue; }
    if (++g_reports <= 12) {
      uint32_t now[14] = {};
      Callers(ctx, base, now);
      REXLOG_ERROR("heap check: free block {:08X} was written to (was {:08X} {:08X}):{}", p, b.next, b.count, Bytes(base, p, 64));
      REXLOG_ERROR("heap check:   had it ({} bytes):{}", b.size, Text(b.had));
      REXLOG_ERROR("heap check:   gave it back:{}", Text(b.gave));
      REXLOG_ERROR("heap check:   running now:{}", Text(now));
      REXLOG_ERROR("heap check:   its end:{}", Bytes(base, p + size - 32, 32));
      for (const uint32_t q : {p - size, p + size}) {
        const auto u = g_used.find(q);
        REXLOG_ERROR("heap check:   neighbour {:08X} {} ({} bytes):{} | {}", q, u == g_used.end() ? "not in use" : "in use",
                     u == g_used.end() ? 0 : u->second.size, u == g_used.end() ? "" : Text(u->second.had), Bytes(base, q + size - 32, 32));
      }
    }
    it = g_free.erase(it);
  }
}
}  // namespace

REX_EXTERN(__imp__sub_82798BA8);
extern "C" REX_FUNC(sub_82798BA8) {
  const uint32_t size = uint32_t(REXCVAR_GET(mkvsdc_heap_check));
  if (!size) return __imp__sub_82798BA8(ctx, base);
  const uint32_t heap = ctx.r3.u32, want = ctx.r4.u32;
  Check(ctx, base, size);
  Block b;
  b.size = want;
  Callers(ctx, base, b.had);
  __imp__sub_82798BA8(ctx, base);
  const uint32_t p = ctx.r3.u32, page = p ? PageOf(base, heap, p) : 0;
  g_free.erase(p);
  if (std::lock_guard<std::mutex> g(g_all_lock); p) g_all[p] = b;
  if (want < 32769 && page && Load32(base, Load32(base, page + 12) + 16) == size) g_used[p] = b;
}

REX_EXTERN(__imp__sub_82797E30);
extern "C" REX_FUNC(sub_82797E30) {
  const uint32_t size = uint32_t(REXCVAR_GET(mkvsdc_heap_check)), p = ctx.r4.u32;
  if (!size || !p) return __imp__sub_82797E30(ctx, base);
  Check(ctx, base, size);
  if (std::lock_guard<std::mutex> g(g_all_lock); true) g_all.erase(p);
  const auto it = g_used.find(p);
  if (it == g_used.end()) return __imp__sub_82797E30(ctx, base);
  Block b = it->second;
  g_used.erase(it);
  Callers(ctx, base, b.gave);
  const bool last = Load32(base, PageOf(base, ctx.r3.u32, p) + 8) == 1;  // the whole page goes back
  __imp__sub_82797E30(ctx, base);
  if (last) {
    for (auto f = g_free.begin(); f != g_free.end();) f = f->first >> 16 == p >> 16 ? g_free.erase(f) : std::next(f);
    return;
  }
  b.next = Load32(base, p);
  b.count = Load32(base, p + 4);
  g_free[p] = b;
}

// Every read of the background loader is ordered here (r4 = file name, r5 = place in the file, r6 = bytes, r7 = bytes
// unpacked, r8 = where to). A read that does not fit the block it goes to is logged with who ordered it.
REX_EXTERN(__imp__sub_82275D08);
extern "C" REX_FUNC(sub_82275D08) {
  if (REXCVAR_GET(mkvsdc_heap_check)) {
    const uint32_t name = Load32(base, ctx.r4.u32), packed = ctx.r6.u32, full = ctx.r7.u32, to = ctx.r8.u32, n = full ? full : packed;
    uint32_t by[14] = {}, had[14] = {}, block = 0, size = 0;
    Callers(ctx, base, by);
    {
      std::lock_guard<std::mutex> g(g_all_lock);
      if (auto it = g_all.upper_bound(to); it != g_all.begin()) {
        --it;
        block = it->first, size = it->second.size;
        std::copy(std::begin(it->second.had), std::end(it->second.had), had);
      }
    }
    // FMOD's own books: bytes in use, the most so far, its limit (0 = none)
    const uint32_t fmod = Load32(base, 0x82F61A18), pool = fmod ? Load32(base, fmod + 4) : 0;
    if (pool) REXLOG_INFO("heap check: sound memory {} KB, most {} KB, limit {} KB", Load32(base, pool + 28) / 1024, Load32(base, pool + 288) / 1024, Load32(base, pool + 316) / 1024);
    const bool inside = to < block + size, bad = !inside || to + n > block + size;
    REXLOG_INFO("heap check: read {} at {:X}, {} bytes (unpacked {}) to {:08X}, block {:08X} of {}{}, by{}, block by{}", name ? reinterpret_cast<const char *>(base + name) : "?",
                ctx.r5.u64, packed, full, to, block, size, !bad ? "" : inside ? " TOO SMALL" : " NOT IN IT", Text(by), Text(had));
  }
  __imp__sub_82275D08(ctx, base);
}

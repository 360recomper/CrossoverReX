// This game (Unreal Engine 3): vertex declarations rebuilt from the vertex shader's own fetches.
//
// UE3's Xbox RHI draws with pre-bound vertex shaders: RHISetBoundShaderState sub_825F2260 and its
// stream setter sub_825F2080 both call SetVertexDeclaration(NULL), and every vfetch in the shader
// already names its stream (fetch constant), byte offset, stride and format. The native renderer
// builds its host input layout from a D3D vertex declaration, so without one every draw was dropped
// (run n6: "drop reason 5: decl 0x0"). This builds the declaration the shader implies:
//   - semantic (usage, usage index) per vfetch from the container's vertex element table (the same
//     table XenosRecomp declares the shader's inputs from, keyed by the vfetch's instruction index);
//   - stream = 95 - vertex fetch constant (SetStreamSource sub_827E7008 writes constant 95 - stream);
//     a mini fetch shares the previous full fetch's constant;
//   - offset = vfetch offset * 4; type = the X360 D3DDECLTYPE with the vfetch's format and its
//     signed / integer bits (D3DDECLTYPE bit 8 = signed, bit 9 = integer, low 6 bits = format).
// The stride comes from the stream binding as for any declaration.

#include <algorithm>
#include <atomic>
#include <cstring>
#include <mutex>
#include <unordered_map>
#include <vector>

#include <xxhash.h>

#include "core/logging.h"
#include "core/memory_helpers.h"
#include "gpu/d3d.h"
#include "gpu/format.h"
#include "gpu/resources.h"
#include "gpu/vertex_declaration.h"

namespace bd::gpu {

namespace {

constexpr D3DDeclType kTypes[] = {
    D3DDeclType::kFloat1,    D3DDeclType::kFloat2,      D3DDeclType::kFloat3,    D3DDeclType::kFloat4,
    D3DDeclType::kUByte4N,   D3DDeclType::kUByte4,      D3DDeclType::kUByte4NAlt, D3DDeclType::kUByte4Alt,
    D3DDeclType::kShort2,    D3DDeclType::kShort4,      D3DDeclType::kShort2N,   D3DDeclType::kShort4N,
    D3DDeclType::kUShort2N,  D3DDeclType::kUShort4N,    D3DDeclType::kUShort2,   D3DDeclType::kUShort4,
    D3DDeclType::kUInt1,     D3DDeclType::kInt1,        D3DDeclType::kUDec3,     D3DDeclType::kDec3N,
    D3DDeclType::kDec3NAlt,  D3DDeclType::kDec3NAlt2,   D3DDeclType::kDhen3N,    D3DDeclType::kFloat16_2,
    D3DDeclType::kFloat16_4,
};

bool IsFloatFormat(u32 format) {
  // 32_FLOAT, 32_32_FLOAT, 32_32_32_32_FLOAT, 32_32_32_FLOAT, 16_16_FLOAT, 16_16_16_16_FLOAT.
  return format == 36 || format == 37 || format == 38 || format == 57 || format == 31 || format == 32;
}

// The X360 D3DDECLTYPE for a vfetch's format and number format; 0 when none fits.
u32 DeclTypeFor(u32 format, bool is_signed, bool is_integer) {
  u32 by_format = 0;
  for (D3DDeclType t : kTypes) {
    const u32 v = u32(t);
    if ((v & 0x3F) != format)
      continue;
    if (IsFloatFormat(format))
      return v;
    if (((v >> 8) & 1u) == u32(is_signed) && ((v >> 9) & 1u) == u32(is_integer))
      return v;
    if (!by_format)
      by_format = v;
  }
  return by_format;
}

}  // namespace

// The container is a temporary buffer (UE3 frees it after the create; run n11 saw one address
// reused by many shaders), so what the declaration needs from it is copied when the shader is
// created: the vertex element table and where the code starts in the physical block.
struct VsLayout {
  u32 physical_offset = 0, code_size = 0;
  struct Fetch {
    u32 address, usage, usage_index;
    u32 dst = ~0u;  // the container's vfetch at `address`: destination register and swizzle
    u32 swizzle = 0;
  };
  std::vector<Fetch> fetches;
};
std::mutex g_layout_mutex;
std::unordered_map<u32, VsLayout> g_layouts;  // D3D vertex shader object -> layout

void MkvsdcNoteVertexShader(u32 shader_va, u32 container_va) {
  const auto *bytes = bd::mem::try_at<const u8>(container_va);
  if (!shader_va || !bytes)
    return;
  const auto *container = reinterpret_cast<const ShaderContainer *>(bytes);
  const u32 virtual_size = container->virtualSize, physical_size = container->physicalSize;
  const u32 so = container->shaderOffset;
  if (so + 0x24 > virtual_size)
    return;
  const auto *vs = reinterpret_cast<const be_u32 *>(bytes + so);
  VsLayout layout;
  layout.physical_offset = vs[0];
  layout.code_size = vs[1];
  const u32 field18 = vs[6], count = vs[7];
  if (count == 0 || count > 64 || so + 0x24 + 4 * (field18 + count) > virtual_size ||
      layout.physical_offset + layout.code_size > physical_size)
    return;
  // The container's own microcode follows its virtual part (the block the shader cache hashes).
  const auto *original = bd::mem::try_at<const be_u32>(container_va + virtual_size + layout.physical_offset);
  for (u32 i = 0; i < count; ++i) {
    const u32 value = vs[9 + field18 + i];
    VsLayout::Fetch f{value & 0xFFFu, (value >> 12) & 0xFu, (value >> 16) & 0xFu};
    if (original && f.address * 12 + 12 <= layout.code_size && (u32(original[f.address * 3]) & 0x1F) == 0) {
      f.dst = (u32(original[f.address * 3]) >> 12) & 0x3F;
      f.swizzle = u32(original[f.address * 3 + 1]) & 0xFFF;
    }
    layout.fetches.push_back(f);
  }
  std::sort(layout.fetches.begin(), layout.fetches.end(),
            [](const VsLayout::Fetch &x, const VsLayout::Fetch &y) { return x.address < y.address; });
  std::lock_guard lock(g_layout_mutex);
  g_layouts[shader_va] = std::move(layout);
}

namespace {
GuestVertexDeclaration *BuildDecl(const VsLayout &layout, const be_u32 *code) {
  const u32 code_words = layout.code_size / 4;
  std::vector<GuestVertexElement> elements;
  // The live vfetches at the table's addresses, in code order (a mini fetch shares the previous full
  // fetch's constant). The register function reorders the fetches (run n26: the skinned shader's
  // fetch at 16 was the container's 18), so each element takes the live fetch writing its container
  // fetch's destination register and swizzle; the address only when that is not found.
  struct Live {
    u32 w0, w1, w2, fetch_const;
    bool used;
  };
  std::vector<Live> live;
  u32 running_const = ~0u;
  for (const auto &f : layout.fetches) {
    if (f.address * 3 + 2 >= code_words)
      return nullptr;
    const u32 w0 = code[f.address * 3], w1 = code[f.address * 3 + 1], w2 = code[f.address * 3 + 2];
    if ((w0 & 0x1F) != 0) {  // FetchOpcode::VertexFetch
      static std::atomic<u32> s_logs{0};
      if (s_logs.fetch_add(1, std::memory_order_relaxed) < 16)
        BD_WARN("native: prebound decl: no vfetch at {}: {:08X} {:08X} {:08X}", f.address, w0, w1, w2);
      return nullptr;
    }
    const bool mini = (w1 >> 30) & 1u;
    const u32 fetch_const = ((w0 >> 20) & 0x1F) * 3 + ((w0 >> 25) & 0x3);
    if (!mini || running_const == ~0u)
      running_const = fetch_const;
    live.push_back({w0, w1, w2, running_const, false});
  }
  // Pair the two lists: destination register and swizzle; then destination register and the components
  // written, since the register function also rewrites the swizzle for the stream's format (16-bit
  // formats: 688 becomes 4C1, FC8 becomes FC1; the UE3 particles' half4 colour, which otherwise took
  // the position fetch and drew white / magenta fire); what is left, by address, then any free one.
  const auto written = [](u32 swizzle) {
    u32 mask = 0;
    for (u32 c = 0; c < 4; ++c)
      mask |= u32(((swizzle >> (3 * c)) & 7u) != 7u) << c;  // 7 = component not written
    return mask;
  };
  std::vector<size_t> picks(layout.fetches.size(), ~size_t(0));
  const auto take = [&](size_t n, auto &&match) {
    if (picks[n] != ~size_t(0))
      return;
    for (size_t k = 0; k < live.size(); ++k) {
      const size_t i = (n + k) % live.size();  // its own address first
      if (!live[i].used && match(live[i])) {
        picks[n] = i;
        live[i].used = true;
        return;
      }
    }
  };
  for (u32 pass = 0; pass < 2; ++pass)
    for (size_t n = 0; n < picks.size(); ++n) {
      const auto &f = layout.fetches[n];
      if (f.dst != ~0u)
        take(n, [&](const Live &l) {
          return ((l.w0 >> 12) & 0x3F) == f.dst &&
                 (pass == 0 ? (l.w1 & 0xFFF) == f.swizzle : written(l.w1 & 0xFFF) == written(f.swizzle));
        });
    }
  for (size_t n = 0; n < picks.size(); ++n)
    take(n, [](const Live &) { return true; });
  for (size_t n = 0; n < layout.fetches.size(); ++n) {
    const auto &f = layout.fetches[n];
    const size_t pick = picks[n];
    const u32 w0 = live[pick].w0, w1 = live[pick].w1, w2 = live[pick].w2;
    const u32 last_const = live[pick].fetch_const;
    const u32 format = (w1 >> 16) & 0x3F;
    // vfetch dword 1: bit 12 format_comp_all (signed), bit 13 num_format_all (integer, else
    // normalized), bit 14 signed_rf_mode_all (XenosRecomp shader_code.h VertexFetchInstruction).
    const bool is_signed = (w1 >> 12) & 1u, is_integer = (w1 >> 13) & 1u;
    if (pick != n) {
      static std::atomic<u32> s_moved{0};
      if (s_moved.fetch_add(1, std::memory_order_relaxed) < 8)
        BD_INFO("native: prebound vfetch {} usage {}/{} (container r{}) is the live fetch at {} (format {} "
                "signed {} integer {}): the register function reordered the fetches",
                f.address, f.usage, f.usage_index, f.dst, layout.fetches[pick].address, format, is_signed,
                is_integer);
    }
    const i32 offset_dwords = i32(w2 << 1) >> 9;  // bits 8..30, signed
    // One line per kind of rewritten swizzle: what the stream format's component order needs.
    if (f.dst != ~0u && (w1 & 0xFFF) != f.swizzle) {
      static std::mutex s_kinds_mutex;
      static std::vector<u64> s_kinds;
      const u64 kind = u64(f.usage) << 40 | u64(f.usage_index) << 36 | u64(format) << 24 | u64(f.swizzle) << 12 | (w1 & 0xFFF);
      std::lock_guard kinds_lock(s_kinds_mutex);
      if (s_kinds.size() < 48 && std::find(s_kinds.begin(), s_kinds.end(), kind) == s_kinds.end()) {
        s_kinds.push_back(kind);
        BD_INFO("native: prebound swizzle rewritten: usage {}/{} format {} signed {} integer {}: {:03X} -> {:03X}",
                f.usage, f.usage_index, format, is_signed, is_integer, f.swizzle, w1 & 0xFFF);
      }
    }
    u32 type = DeclTypeFor(format, is_signed, is_integer);
    // 8_8_8_8 whose rewritten swizzle trades x and z (688 -> 60A, E88 -> E0A) is a D3DCOLOR, stored
    // blue first: UE3's vertex light maps (TEXCOORD5-7) and COLOR1. Read as UBYTE4N the baked light had
    // red and blue swapped.
    if (format == 6 && !is_signed && !is_integer && f.dst != ~0u) {
      u32 bgra = 0;
      for (u32 c = 0; c < 4; ++c) {
        const u32 from = (f.swizzle >> (3 * c)) & 7u;
        bgra |= (from == 0 ? 2u : from == 2 ? 0u : from) << (3 * c);
      }
      if (bgra != f.swizzle && (w1 & 0xFFF) == bgra)
        type = u32(D3DDeclType::kD3DColor);
    }
    const u32 key = f.usage << 8 | f.usage_index;
    if (std::any_of(elements.begin(), elements.end(), [&](const GuestVertexElement &e) {
          return (u32(e.usage) << 8 | u32(e.usageIndex)) == key;
        }))
      continue;  // UFC yInstance: two fetches of one element
    if (!type || last_const > 95 || offset_dwords < 0) {
      static std::atomic<u32> s_logs{0};
      if (s_logs.fetch_add(1, std::memory_order_relaxed) < 16)
        BD_WARN("native: prebound vfetch at {} not mapped (format {} signed {} integer {} const {} offset {})",
                f.address, format, is_signed, is_integer, last_const, offset_dwords);
      continue;
    }
    GuestVertexElement e{};
    e.stream = u16(95 - last_const);
    e.offset = u16(offset_dwords * 4);
    e.type = type;
    e.usage = u8(f.usage);
    e.usageIndex = u8(f.usage_index);
    elements.push_back(e);
  }
  // Two different semantics on the same bytes: log the live fetches (the particle shaders).
  static std::atomic<u32> s_shared{0};
  for (size_t i = 0; i < elements.size(); ++i)
    for (size_t j = 0; j < i; ++j)
      if (elements[i].stream == elements[j].stream && elements[i].offset == elements[j].offset &&
          s_shared.fetch_add(1, std::memory_order_relaxed) < 4) {
        for (size_t n = 0; n < live.size(); ++n) {
          const auto &f = layout.fetches[n];
          BD_INFO("native: prebound shared bytes: fetch {} table usage {}/{} r{} swz {:03X} | live {:08X} {:08X} "
                  "{:08X}: r{} swz {:03X} mini {} const {} format {} stride {} offset {}",
                  f.address, f.usage, f.usage_index, f.dst, f.swizzle, live[n].w0, live[n].w1, live[n].w2,
                  (live[n].w0 >> 12) & 0x3F, live[n].w1 & 0xFFF, (live[n].w1 >> 30) & 1u, live[n].fetch_const,
                  (live[n].w1 >> 16) & 0x3F, live[n].w2 & 0xFF, i32(live[n].w2 << 1) >> 9);
        }
        i = elements.size() - 1;
        break;
      }
  if (elements.empty())
    return nullptr;
  GuestVertexElement end{};
  end.stream = 0xFF;
  end.type = u32(D3DDeclType::kUnused);
  elements.push_back(end);
  return CreateVertexDeclaration(elements.data());
}
}  // namespace

// At SetVertexShader: the declaration the shader object's live microcode (object +32, set by the
// register function sub_827EC168; the container held unbound placeholders) implies. Cached by the
// fetch words, so a rebind with other formats gets its own declaration.
GuestVertexDeclaration *MkvsdcDeclForBoundShader(u32 shader_va) {
  VsLayout layout;
  {
    std::lock_guard lock(g_layout_mutex);
    auto it = g_layouts.find(shader_va);
    if (it == g_layouts.end())
      return nullptr;
    layout = it->second;
  }
  const u32 microcode_va = bd::mem::try_load<u32>(shader_va + 32);
  const auto *code = bd::mem::try_at<const be_u32>(microcode_va + layout.physical_offset);
  if (!code)
    return nullptr;
  u64 key = XXH3_64bits(&shader_va, 4);
  for (const auto &f : layout.fetches)
    if (f.address * 12 + 12 <= layout.code_size)
      key = XXH3_64bits_withSeed(code + f.address * 3, 12, key);
  static std::mutex s_mutex;
  static std::unordered_map<u64, GuestVertexDeclaration *> s_cache;
  {
    std::lock_guard lock(s_mutex);
    if (auto it = s_cache.find(key); it != s_cache.end())
      return it->second;
  }
  GuestVertexDeclaration *decl = BuildDecl(layout, code);
  std::lock_guard lock(s_mutex);
  s_cache[key] = decl;
  return decl;
}

}  // namespace bd::gpu

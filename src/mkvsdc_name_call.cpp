// The announcer's name call of a mod's fighter on the select screen.
//
// The announcer's sound bank is fixed: a new recording in it crashes the game, and only four spare places are left (they carry
// Smoke, Quan Chi, Kung Lao and Johnny Cage). So a mod may bring <fighter>_name.wav (48 kHz, stereo, 16 bit) next to its packages.
// It is added to the finished sound frames on their way out: 6 channels of 256 big-endian floats, one after the other. Muting, the
// output device and recordings therefore treat it like every other sound of the game.
#include "mkvsdc_pch.h"

#include <algorithm>
#include <cstdio>
#include <cstring>
#include <filesystem>
#include <mutex>
#include <string>
#include <vector>

#include <rex/cvar.h>
#include <rex/logging.h>

#include "mkvsdc_mods.h"

namespace {
constexpr size_t kSamples = 256;
constexpr size_t kCentre = 2;  // the game's own announcer speaks from the centre
constexpr size_t kLongest = 48000 * 2 * 4;  // 4 s; a name takes about one

std::mutex g_lock;
std::vector<int16_t> g_call;  // left, right, left, ...
size_t g_at = 0;

std::vector<int16_t> ReadWav(const std::filesystem::path &file) {
  std::vector<uint8_t> d;
  if (FILE *f = _wfopen(file.c_str(), L"rb")) {
    d.resize(kLongest * 2 + 4096);
    d.resize(std::fread(d.data(), 1, d.size(), f));
    std::fclose(f);
  }
  auto u32 = [&](size_t o) { uint32_t v; std::memcpy(&v, &d[o], 4); return v; };
  if (d.size() < 44 || std::memcmp(&d[0], "RIFF", 4) || std::memcmp(&d[8], "WAVE", 4)) return {};
  bool fits = false;
  for (size_t o = 12; o + 8 <= d.size();) {
    const size_t size = u32(o + 4), body = o + 8, left = d.size() - body;
    if (!std::memcmp(&d[o], "fmt ", 4) && size >= 16 && left >= 16)
      fits = u32(body) == 0x00020001 && u32(body + 4) == 48000 && (u32(body + 12) >> 16) == 16;  // PCM, stereo; rate; bits
    if (!std::memcmp(&d[o], "data", 4)) {
      if (!fits) return {};
      std::vector<int16_t> s(std::min({size, left, kLongest * 2}) / 4 * 2);
      std::memcpy(s.data(), &d[body], s.size() * 2);
      return s;
    }
    if (size > left) break;
    o = body + size + (size & 1);
  }
  return {};
}
}  // namespace

// fighter: the package name without CHAR_. False: no mod brings a call for him.
bool MkvsdcPlayNameCall(const std::string &fighter) {
  const std::filesystem::path root = MkvsdcModsRoot();
  if (root.empty() || fighter.empty() || fighter.find_first_of("/\\:.") != std::string::npos) return false;
  auto call = ReadWav(root / "Asset" / (fighter + "_name.wav"));
  if (call.empty()) return false;
  std::lock_guard lock(g_lock);
  g_call = std::move(call);
  g_at = 0;
  return true;
}

// samples: the guest address of a finished frame, just before it goes to the output.
void MkvsdcMixNameCall(uint8_t *base, uint32_t samples) {
  std::lock_guard lock(g_lock);
  if (g_call.empty() || !samples) return;
  for (size_t i = 0; i < kSamples && g_at + 1 < g_call.size(); ++i, g_at += 2) {
    const uint32_t at = samples + uint32_t((kCentre * kSamples + i) * 4);
    uint32_t bits = REX_LOAD_U32(at);
    float v;
    std::memcpy(&v, &bits, 4);
    v = std::clamp(v + (g_call[g_at] + g_call[g_at + 1]) / 65536.0f, -1.0f, 1.0f);
    std::memcpy(&bits, &v, 4);
    REX_STORE_U32(at, bits);
  }
  if (g_at + 1 >= g_call.size()) g_call.clear();
}

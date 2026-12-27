// Development aid: pad presses timed by the game instead of the clock, for unattended test runs.
//
// mkvsdc_test_pads = a text file, one press per line, '#' starts a comment:
//   <phase> <t> <pad> <hold> BUTTON...
// phase: S = the select screen has opened, F1 / F2 / F3 = that round has gone live (the first frame of a fight that
// takes input); t and hold in seconds. BUTTON also STICKUP, STICKDOWN, STICKLEFT, STICKRIGHT (left stick, side steps), STICK:<angle> (0 right, 90 up), SET:name=value. The pads themselves are connected by the SDK's input_script ("pad 0"), whose own
// events (seconds since start) still count; loading times no longer shift the fight's presses.

#include <algorithm>
#include <chrono>
#include <cmath>
#include <cstdint>
#include <cstdlib>
#include <fstream>
#include <mutex>
#include <sstream>
#include <string>
#include <thread>
#include <vector>

#include <rex/cvar.h>
#include <rex/hook.h>
#include <rex/logging.h>
#include <rex/ppc/context.h>
#include <rex/ppc/function.h>
#include <rex/system/kernel_state.h>
#include <rex/system/xmemory.h>

REXCVAR_DEFINE_STRING(mkvsdc_test_pads, "", "mkvsdc", "Pad presses for self-tests, timed from the select screen / each round (development)");
REXCVAR_DEFINE_INT32(mkvsdc_memory_log, 0, "mkvsdc", "Log the game's memory use when it changes, looking every this many ms (0 = off; development)");

namespace {
// Pages of the game's address ranges in use, in MB: 0x00000000, 0x40000000 (its ordinary memory), then the
// console's 512 MB of physical memory (pictures, meshes, sound).
void MemoryLog(rex::memory::Memory *memory, int every) {
  uint32_t last[3] = {}, peak[3] = {};
  for (;;) {
    std::this_thread::sleep_for(std::chrono::milliseconds(every));
    const uint32_t at[2] = {0x10000, 0x40000000};
    uint32_t mb[3] = {}, size[3] = {};
    for (int i = 0; i < 3; ++i) {
      const auto *heap = i < 2 ? memory->LookupHeap(at[i]) : memory->GetPhysicalHeap();
      if (!heap) continue;
      mb[i] = uint32_t(uint64_t(heap->reserved_page_count()) * heap->page_size() >> 20);
      size[i] = uint32_t(uint64_t(heap->total_page_count()) * heap->page_size() >> 20);
      peak[i] = std::max(peak[i], mb[i]);
    }
    if (std::equal(mb, mb + 3, last)) continue;
    std::copy(mb, mb + 3, last);
    REXLOG_INFO("memory: low {}/{} MB, main {}/{} MB, physical {}/{} MB (most {} / {} / {})", mb[0], size[0], mb[1], size[1],
                mb[2], size[2], peak[0], peak[1], peak[2]);
  }
}

using Clock = std::chrono::steady_clock;
struct Press { int phase; double t; uint32_t pad; double hold; uint32_t buttons; bool logged; int angle = -1; std::string set; };

std::mutex g_lock;
std::vector<Press> g_presses;
bool g_read = false, g_live = false;
int g_round = 0;
Clock::time_point g_since[8];  // [0] select screen, [n] round n
bool g_on[8] = {};

uint32_t Button(const std::string &n) {
  static const std::pair<const char *, uint32_t> all[] = {
      {"UP", 0x1}, {"DOWN", 0x2}, {"LEFT", 0x4}, {"RIGHT", 0x8}, {"START", 0x10}, {"BACK", 0x20},
      {"LB", 0x100}, {"RB", 0x200}, {"A", 0x1000}, {"B", 0x2000}, {"X", 0x4000}, {"Y", 0x8000},
      {"STICKUP", 0x10000}, {"STICKDOWN", 0x20000}, {"STICKLEFT", 0x40000}, {"STICKRIGHT", 0x80000}, {"LT", 0x100000}, {"RT", 0x200000}};
  for (const auto &[name, bit] : all)
    if (n == name) return bit;
  REXLOG_ERROR("test pads: unknown button {}", n);
  return 0;
}

void Read() {
  g_read = true;
  std::ifstream in(REXCVAR_GET(mkvsdc_test_pads));
  std::string line;
  while (std::getline(in, line)) {
    std::istringstream words(line.substr(0, line.find('#')));
    std::string phase, b;
    Press p{};
    if (!(words >> phase >> p.t >> p.pad >> p.hold)) continue;
    p.phase = phase == "S" ? 0 : phase.size() == 2 && phase[0] == 'F' && phase[1] >= '1' && phase[1] <= '7' ? phase[1] - '0' : -1;
    if (p.phase < 0) { REXLOG_ERROR("test pads: unknown phase {}", phase); continue; }
    while (words >> b) {
      if (b.rfind("STICK:", 0) == 0) p.angle = std::atoi(b.c_str() + 6);  // left stick at that angle, 0 = right, 90 = up
      else if (b.rfind("SET:", 0) == 0) p.set = b.substr(4);  // SET:name=value: change a setting at that time
      else p.buttons |= Button(b);
    }
    g_presses.push_back(p);
  }
  REXLOG_INFO("test pads: {} presses", g_presses.size());
}

uint32_t Load32(const uint8_t *base, uint32_t a) {
  const uint8_t *p = base + a;
  return uint32_t(p[0]) << 24 | uint32_t(p[1]) << 16 | uint32_t(p[2]) << 8 | p[3];
}
}  // namespace

void MkvsdcTestPadsSelectOpened() {
  if (REXCVAR_GET(mkvsdc_test_pads).empty()) return;
  std::lock_guard<std::mutex> g(g_lock);
  g_since[0] = Clock::now();
  g_on[0] = true;
  g_round = 0;
  for (int i = 1; i < 8; ++i) g_on[i] = false;
}

// The game's only way to a pad: XInputGetState(user, X_INPUT_STATE *): packet number, then the buttons.
REX_EXTERN(__imp__sub_827D2078);
extern "C" REX_FUNC(sub_827D2078) {
  const uint32_t user = ctx.r3.u32, state = ctx.r4.u32;
  __imp__sub_827D2078(ctx, base);
  if (static std::once_flag once; REXCVAR_GET(mkvsdc_memory_log) > 0)
    std::call_once(once, [] { std::thread(MemoryLog, REX_KERNEL_MEMORY(), REXCVAR_GET(mkvsdc_memory_log)).detach(); });
  if (ctx.r3.u32 != 0 || user > 3 || state < 0x10000 || REXCVAR_GET(mkvsdc_test_pads).empty()) return;
  std::lock_guard<std::mutex> g(g_lock);
  if (!g_read) Read();
  constexpr uint32_t kFightState = 0x82FC8910 + 0x36A88;  // bit 0: the round is live
  const bool live = Load32(base, kFightState) & 1;
  if (live && !g_live && g_on[0] && g_round < 7) {
    g_on[++g_round] = true;
    g_since[g_round] = Clock::now();
    REXLOG_INFO("test pads: round {} live", g_round);
  }
  g_live = live;
  uint32_t buttons = 0;
  int angle = -1;
  const auto now = Clock::now();
  for (Press &p : g_presses) {
    if (p.pad != user || !g_on[p.phase]) continue;
    const double t = std::chrono::duration<double>(now - g_since[p.phase]).count();
    if (t < p.t || t >= p.t + p.hold) continue;
    buttons |= p.buttons;
    if (p.angle >= 0) angle = p.angle;
    if (!p.logged) {
      p.logged = true;
      if (const size_t eq = p.set.find('='); eq != std::string::npos) rex::cvar::SetFlagByName(p.set.substr(0, eq), p.set.substr(eq + 1));
      REXLOG_INFO("test pads: phase {} t {:.2f} pad {} buttons {:04X}", p.phase, p.t, p.pad, p.buttons);
    }
  }
  if (g_on[1]) base[state + 4] = base[state + 5] = 0;  // in the fight only this file counts: no late menu presses
  base[state + 4] |= uint8_t(buttons >> 8);
  base[state + 5] |= uint8_t(buttons);
  const auto axis = [&](uint32_t at, uint32_t plus, uint32_t minus) {
    if (!(buttons & (plus | minus))) return;
    base[state + at] = buttons & plus ? 0x7F : 0x80;
    base[state + at + 1] = buttons & plus ? 0xFF : 0x00;
  };
  if (buttons & 0x100000) base[state + 6] = 0xFF;  // triggers
  if (buttons & 0x200000) base[state + 7] = 0xFF;
  axis(8, 0x80000, 0x40000);
  axis(10, 0x10000, 0x20000);
  if (angle >= 0) {
    const int x = int(32767 * std::cos(angle * 0.01745329)), y = int(32767 * std::sin(angle * 0.01745329));
    base[state + 8] = uint8_t(x >> 8), base[state + 9] = uint8_t(x);
    base[state + 10] = uint8_t(y >> 8), base[state + 11] = uint8_t(y);
  }
}

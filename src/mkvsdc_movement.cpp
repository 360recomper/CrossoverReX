// This game: movement choices. mkvsdc_movement = original | clean | stick, read anew at every pad poll, so it can change during a fight.
//   original  D-pad = walk, jump, duck; left stick = walk and side step. The stick walks only when held almost flat.
//   clean     the same, but the stick's up / down count only from 40 degrees off flat on: sloppy walking no longer side steps.
//   stick     everything on the left stick: a tap up / down side steps (tap, then hold = side walk), holding up jumps, holding
//             down ducks. The D-pad stays as it is.
//
// The game asks one function for every direction, sub_82688308(player, switch): 3 / 4 = up / down, 0xD / 0xE = right / left (D-pad and
// stick together), 0x28 / 0x29 = down / up on the stick only (side step). Only the stick's share of these six answers changes here.
// Left alone: the recorder of special moves (sub_82696700), fights with other controls (close-up fights, free fall: the side step
// command is not registered there), online matches, and the computer (its key presses never come from a stick).

#include <cmath>
#include <cstdint>
#include <cstring>
#include <string>

#include <rex/cvar.h>
#include <rex/hook.h>
#include <rex/logging.h>
#include <rex/ppc/context.h>
#include <rex/ppc/function.h>

REXCVAR_DEFINE_STRING(mkvsdc_movement, "original", "mkvsdc", "Movement controls: original, clean or stick");
REXCVAR_DEFINE_DOUBLE(mkvsdc_step_dodge, 1.0, "mkvsdc",
                      "Experiment, not offered anywhere: size of a hit against a fighter in the middle of a side step (1 = original, 0 = no hit)");

namespace {
constexpr uint32_t kGame = 0x82FC8910, kPlayerSize = 0xDA9C;  // two player records, then:
constexpr uint32_t kFlags = kGame + 0x36A88, kTick = kGame + 0x36A94;
constexpr uint32_t kState = 168, kPlayerPad = 124, kOpponent = 160, kLife = 0xC63C;
constexpr uint32_t kSideStepRegistered = 0xC6D4 + 0x29 * 92;    // the command "stick up" of the normal fight
constexpr uint32_t kPads = 0x82FC6F00, kPadSize = 1084, kPadCount = 4, kPadAll = 40, kPadStick = 44;  // bits 1 up, 2 down, 4 left, 8 right
constexpr uint32_t kRaw = 0x83009470, kRawSize = 240;           // XInput states: +12 left stick x, +14 y

constexpr uint32_t kTapTicks = 8;      // a push let go within this many ticks (60 a second) is a tap; held longer = jump / duck
constexpr uint32_t kTapWaits = 10;     // a tap made a moment too early (end of a punch) still counts this long

enum class Mode { kOriginal, kClean, kStick };
enum class Push { kNone, kPending, kHeld, kSide };  // kSide: this push means side step / side walk

struct Stick {
  bool on = false;             // this pad's stick answers come from here
  bool pushed = false;         // out of the middle
  bool from_flat = false;      // the push began while walking
  int zone = 0;                // 0 middle or flat, 1 up, 2 down
  bool left = false, right = false;
  Push push = Push::kNone;
  uint32_t since = 0;          // tick the push began
  int tap = 0;                 // 1 up, 2 down: a tap waiting for the fighter
  uint32_t tap_at = 0;
};

Mode g_mode = Mode::kOriginal;
Stick g_stick[kPadCount];
uint32_t g_step_began[2] = {};  // tick of the last frame that was no side step
int g_as_today = 0;  // > 0: the special move recorder is asking

uint32_t Load32(const uint8_t *base, uint32_t a) {
  const uint8_t *p = base + a;
  return uint32_t(p[0]) << 24 | uint32_t(p[1]) << 16 | uint32_t(p[2]) << 8 | p[3];
}
float LoadFloat(const uint8_t *base, uint32_t a) {
  const uint32_t v = Load32(base, a);
  float f;
  std::memcpy(&f, &v, 4);
  return f;
}
void Store32(uint8_t *base, uint32_t a, uint32_t v) {
  for (int i = 0; i < 4; ++i) base[a + i] = uint8_t(v >> (24 - 8 * i));
}
void StoreFloat(uint8_t *base, uint32_t a, float f) {
  uint32_t v;
  std::memcpy(&v, &f, 4);
  Store32(base, a, v);
}
float Axis(const uint8_t *base, uint32_t a) { return int16_t(base[a] << 8 | base[a + 1]) / 32767.0f; }

bool SideStepping(uint32_t state) { return state == 0x2002 || state == 0x200C || state == 0x200D; }

void Update(const uint8_t *base, uint32_t pad, uint32_t player) {
  Stick &s = g_stick[pad];
  const uint32_t now = Load32(base, kTick), at = kPads + pad * kPadSize;
  const float x = Axis(base, kRaw + pad * kRawSize + 12), y = Axis(base, kRaw + pad * kRawSize + 14);
  const float size = std::hypot(x, y);
  const bool was_flat = s.pushed && s.zone == 0;
  s.pushed = (Load32(base, at + kPadStick) & 0xF) != 0 && size >= (s.pushed ? 0.28f : 0.35f);
  const float angle = s.pushed ? std::atan2(std::fabs(y), std::fabs(x)) * 57.29578f : 0.0f;  // 0 flat, 90 straight up or down
  float limit = 40.0f;
  if (g_mode == Mode::kStick) limit = s.zone ? 30.0f : was_flat ? 45.0f : 35.0f;
  const int zone = s.pushed && angle >= limit ? (y > 0 ? 1 : 2) : 0;
  s.right = s.pushed && x > 0 && angle <= 67.5f;
  s.left = s.pushed && x < 0 && angle <= 67.5f;
  if (g_mode == Mode::kClean) {
    s.zone = zone;
    return;
  }

  const uint32_t state = Load32(base, player + kState);
  if (s.since > now) s.since = now;    // a new round starts the clock again
  if (s.tap_at > now) s.tap = 0;
  if (s.tap && (SideStepping(state) || now - s.tap_at > kTapWaits)) {
    if (s.zone == s.tap) s.push = Push::kSide;  // tapped and already pushed again: side walk
    s.tap = 0;
  }
  if (zone != s.zone) {
    if (s.zone && s.push == Push::kPending && !s.pushed && now - s.since <= kTapTicks) {  // let go, not rolled on to a side
      s.tap = s.zone;
      s.tap_at = now;
    }
    s.zone = zone;
    s.push = Push::kNone;
    if (zone) {
      s.since = now;
      s.from_flat = was_flat;
      const bool shoulder = Load32(base, at + kPadAll) & 0xD000;  // LB, LT, RT: ducking block, LT side step: no waiting
      s.push = s.tap == zone || SideStepping(state) ? Push::kSide : shoulder ? Push::kHeld : Push::kPending;
    }
  } else if (s.push == Push::kPending && now - s.since >= kTapTicks) {
    s.push = Push::kHeld;
  }
}

// The answer for one of the six direction switches, or -1 for "not a direction".
int Answer(const uint8_t *base, const Stick &s, uint32_t pad, uint32_t what) {
  const uint32_t at = kPads + pad * kPadSize, all = Load32(base, at + kPadAll), stick = Load32(base, at + kPadStick);
  const uint32_t dpad = all & ~stick & 0xF;
  const bool clean = g_mode == Mode::kClean;
  const bool held = clean || s.push == Push::kHeld;
  const bool sides = clean || s.push == Push::kNone || s.push == Push::kHeld || (s.push == Push::kPending && s.from_flat);
  switch (what) {
    case 0x80000003: return (dpad & 1) || (held && s.zone == 1);
    case 0x80000004: return (dpad & 2) || (held && s.zone == 2);
    case 0x8000000D: return (dpad & 8) || (sides && s.right);
    case 0x8000000E: return (dpad & 4) || (sides && s.left);
    case 0x80000028: return clean ? s.zone == 2 : s.tap == 2 || (s.push == Push::kSide && s.zone == 2);
    case 0x80000029: return clean ? s.zone == 1 : s.tap == 1 || (s.push == Push::kSide && s.zone == 1);
  }
  return -1;
}
}  // namespace

REX_EXTERN(sub_826FB398);  // the running online match, 0 = none

// Reads all pads, once per frame.
REX_EXTERN(__imp__sub_826E9680);
extern "C" REX_FUNC(sub_826E9680) {
  __imp__sub_826E9680(ctx, base);
  for (uint32_t p = 0; p < 2; ++p)
    if (Load32(base, kGame + p * kPlayerSize + kState) != 0x2002) g_step_began[p] = Load32(base, kTick);
  const std::string mode = REXCVAR_GET(mkvsdc_movement);
  const Mode now = mode == "stick" ? Mode::kStick : mode == "clean" ? Mode::kClean : Mode::kOriginal;
  if (now != g_mode) {
    g_mode = now;
    for (Stick &s : g_stick) s = {};
  }
  if (g_mode == Mode::kOriginal) return;
  sub_826FB398(ctx, base);
  const bool online = ctx.r3.u32 != 0;
  uint32_t owner[kPadCount] = {};
  for (uint32_t p = 0; p < 2; ++p) {
    const uint32_t player = kGame + p * kPlayerSize, off = Load32(base, player + kPlayerPad) - kPads;
    if (off % kPadSize == 0 && off / kPadSize < kPadCount && Load32(base, player + kSideStepRegistered)) owner[off / kPadSize] = player;
  }
  for (uint32_t pad = 0; pad < kPadCount; ++pad) {
    if (online || !owner[pad]) {
      g_stick[pad] = {};
      continue;
    }
    g_stick[pad].on = true;
    Update(base, pad, owner[pad]);
  }
}

// Experiment (mkvsdc_step_dodge). A punch or kick is a few balls along the attacker's limb, tested each tick of the blow against the
// balls that make up the other one's body. sub_826968B8(attacker, limb, size, ...) places the attacker's balls; its size (normally 1.3)
// is made smaller while the other one is in ticks 4 to 24 of a side step. Throws, projectiles and close-up fights do not come this way.
bool Dodging(const uint8_t *base, uint32_t attacker, uint32_t &step) {
  const uint32_t victim = Load32(base, attacker + kOpponent), p = victim == kGame ? 0 : victim == kGame + kPlayerSize ? 1 : 2;
  if (p > 1 || Load32(base, victim + kState) != 0x2002) return false;
  step = Load32(base, kTick) - g_step_began[p];
  return step >= 4 && step <= 24;
}
REX_EXTERN(__imp__sub_826968B8);
extern "C" REX_FUNC(sub_826968B8) {
  const double size = REXCVAR_GET(mkvsdc_step_dodge);
  uint32_t step;
  if (size != 1.0 && size > 0 && Dodging(base, ctx.r3.u32, step)) ctx.f1.f64 *= size;
  __imp__sub_826968B8(ctx, base);
}
// How far the middle of the nearest hit ball is from the skin of the other one's body (below the ball's size = hit).
float Gap(const uint8_t *base, uint32_t attacker, float &ball) {
  const uint32_t mine = Load32(base, attacker + 164), his = Load32(base, Load32(base, attacker + kOpponent) + 164);
  const uint32_t hits = mine ? Load32(base, mine + 20) : 0, body = his ? Load32(base, his + 24) : 0;
  float best = 9999;
  for (uint32_t i = 0, n = hits && body ? Load32(base, hits) : 0; i < n && i < 40; ++i)
    for (uint32_t k = 0, m = Load32(base, his + 560); k < m && k < 100; ++k) {
      const uint32_t a = hits + 36 + i * 76, c = body + 28 + k * 76;  // x, y, z, size
      const float dx = LoadFloat(base, a) - LoadFloat(base, c), dy = LoadFloat(base, a + 4) - LoadFloat(base, c + 4);
      const float dz = LoadFloat(base, a + 8) - LoadFloat(base, c + 8);
      const float gap = std::sqrt(dx * dx + dy * dy + dz * dz) - LoadFloat(base, c + 12);
      if (gap < best) best = gap, ball = LoadFloat(base, a + 12);
    }
  return best;
}
// The test itself: 1 = hit. Size 0 = nothing hits in those ticks.
REX_EXTERN(__imp__sub_82684298);
extern "C" REX_FUNC(sub_82684298) {
  const uint32_t attacker = ctx.r3.u32;
  const double size = REXCVAR_GET(mkvsdc_step_dodge);
  uint32_t step = 0;
  if (size == 1.0 || !Dodging(base, attacker, step)) {
    __imp__sub_82684298(ctx, base);
    return;
  }
  float ball = 0;
  const float gap = Gap(base, attacker, ball);
  if (size > 0) __imp__sub_82684298(ctx, base);
  else ctx.r3.u64 = 0;
  REXLOG_INFO("step dodge: tick {} step {} gap {:.1f} ball {:.1f} hit {}", Load32(base, kTick), step, gap, ball, ctx.r3.u32 & 0xFF);
}

// Which direction goes into the list of presses that special moves are read from: always as in the original.
REX_EXTERN(__imp__sub_82696700);
extern "C" REX_FUNC(sub_82696700) {
  ++g_as_today;
  __imp__sub_82696700(ctx, base);
  --g_as_today;
}

// Is this switch held?
REX_EXTERN(__imp__sub_82688308);
extern "C" REX_FUNC(sub_82688308) {
  const uint32_t player = ctx.r3.u32, what = ctx.r4.u32;
  __imp__sub_82688308(ctx, base);
  if (g_mode == Mode::kOriginal || g_as_today) return;
  const uint32_t off = Load32(base, player + kPlayerPad) - kPads;
  if (off % kPadSize || off / kPadSize >= kPadCount || !g_stick[off / kPadSize].on) return;
  const int answer = Answer(base, g_stick[off / kPadSize], off / kPadSize, what);
  if (answer < 0) return;
  const uint32_t flags = Load32(base, kFlags);  // the original's own conditions: alive, and the fight takes input
  const bool may = LoadFloat(base, player + kLife) > 0 && ((flags & 1) || !(flags & 0x400));
  ctx.r3.u64 = may && answer;
}

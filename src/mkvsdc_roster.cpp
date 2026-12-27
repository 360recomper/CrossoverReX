// Play as fighters the select screen doesn't offer (the hidden boss).
//
// Each player's record points at a "char_<name>" text that the select screen or the ladder filled in, and
// LoadFighters loads the character package by that text. Changing the text right before the load is enough:
// the package brings its own model, move script, sounds, name and portrait. Set with
// mkvsdc_p1_fighter / mkvsdc_p2_fighter (F4 menu, "Fighters").
//
// mkvsdc_roster_trace: development aid, logs every new (caller, fighter name) pair the game turns into a
// string, with the guest call chain.

#include <atomic>
#include <cctype>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <mutex>
#include <set>
#include <string>

#include <rex/cvar.h>
#include <rex/hook.h>
#include <rex/logging.h>
#include <rex/ppc/context.h>
#include <rex/ppc/function.h>

#include "mkvsdc_costumes.h"

REXCVAR_DEFINE_BOOL(mkvsdc_roster_trace, false, "mkvsdc", "Log where the game handles fighter names (development)");
REXCVAR_DEFINE_BOOL(mkvsdc_select_dark_kahn, true, "mkvsdc", "The hidden boss in the select screen's extra fighters");
REXCVAR_DEFINE_BOOL(mkvsdc_uncut_fatalities, true, "mkvsdc",
                    "The two fatalities cut in the North American release, as in the European one");
REXCVAR_DEFINE_STRING(mkvsdc_p1_fighter, "off", "mkvsdc",
                      "Player 1 fights as this character whatever was picked, e.g. darkkahn (off = as picked)");
REXCVAR_DEFINE_STRING(mkvsdc_p2_fighter, "off", "mkvsdc",
                      "Player 2 / the opponent is this character whatever was picked (off = as picked)");

REXCVAR_DECLARE(bool, headless);

namespace {
uint32_t Load32(const uint8_t *base, uint32_t a) {
  const uint8_t *p = base + a;
  return uint32_t(p[0]) << 24 | uint32_t(p[1]) << 16 | uint32_t(p[2]) << 8 | p[3];
}

void Trace(const char *what, const PPCContext &ctx, const uint8_t *base, uint32_t str) {
  if (str < 0x10000)
    return;
  const char *s = reinterpret_cast<const char *>(base + str);
  const bool picture = s[0] && s[1] && s[2] == '_' && (std::strncmp(s + 3, "BD_", 3) == 0 || std::strncmp(s + 3, "HD_", 3) == 0);
  if (!picture && ((s[0] | 32) != 'c' || _strnicmp(s, "char_", 5) != 0))
    return;
  static std::mutex lock;
  static std::set<std::string> seen;
  char line[256];
  int n = std::snprintf(line, sizeof line, "%s %.40s @%08X lr %08X", what, s, str, uint32_t(ctx.lr));
  uint32_t sp = ctx.r1.u32;
  for (int i = 0; i < 6 && sp > 0x10000; ++i) {
    const uint32_t up = Load32(base, sp);
    if (up <= sp || up - sp > 0x10000 || (up & 0xFFFF) == 0)
      break;  // top of the stack
    sp = up;
    n += std::snprintf(line + n, sizeof line - n, " %08X", Load32(base, sp - 8));
  }
  std::lock_guard<std::mutex> g(lock);
  if (seen.size() < 3000 && seen.insert(line).second)
    REXLOG_INFO("roster: {}", line);
}

// Player records start here, one every kPlayerSize bytes; +24 points at the "char_<name>" text.
constexpr uint32_t kPlayers = 0x82FC8910, kPlayerSize = 55964, kNameOffset = 24;
// 1 = the next call of the loader starts a new load, 2 = it waits for the current one.
constexpr uint32_t kLoadState = 0x82FC88F0;
constexpr size_t kNameSpace = 64;  // the two name buffers are 0x44 bytes apart

void SetFighter(uint8_t *base, int player, const std::string &fighter) {
  if (fighter.empty() || fighter == "off")
    return;
  const uint32_t text = Load32(base, kPlayers + player * kPlayerSize + kNameOffset);
  if (text < 0x10000)
    return;
  char *now = reinterpret_cast<char *>(base + text);
  const std::string name = "char_" + fighter;
  if (_strnicmp(now, "char_", 5) != 0 || name.size() >= kNameSpace || _stricmp(now, name.c_str()) == 0)
    return;
  REXLOG_INFO("roster: player {} {} -> {}", player + 1, now, name);
  std::memcpy(now, name.c_str(), name.size() + 1);
}
}  // namespace

std::atomic<bool> g_fighters_loaded{false};

// LoadFighters(): called every frame until both character packages are in.
REX_EXTERN(__imp__sub_82632388);
extern "C" REX_FUNC(sub_82632388) {
  if (Load32(base, kLoadState) == 1) {
    g_fighters_loaded = true;
    SetFighter(base, 0, REXCVAR_GET(mkvsdc_p1_fighter));
    SetFighter(base, 1, REXCVAR_GET(mkvsdc_p2_fighter));
    MkvsdcCostumesBeforeLoad(ctx, base);
  }
  __imp__sub_82632388(ctx, base);
}

// LinkScript(script): refuses a script whose version isn't the game's and leaves its tables empty, which
// the caller then reads (null read). The DLC fighter prototype was built before the retail game. Its
// scripts use the same instructions, but they call the engine's built-in functions by number
// (group << 16 | index) and reach into the player record by offset, and both shifted before release.
// The shifts below come from lining its scripts up with the retail fighter's from which they were made (NOTES.md).
// Functions of the shared scripts are found by name, and eight of those moved to another script.
constexpr uint32_t kScriptVersion = 0x71B0C9C6, kPrototypeScriptVersion = 0xA61D0C6B;

struct Shift {
  uint32_t first, last, delta;
};
constexpr Shift kFunctionShifts[] = {
    {0x5C06003A, 0x5C06003E, 5},  {0x5C060047, 0x5C06006A, 6},  {0x5C06006B, 0x5C060072, 7},
    {0x5C0600B0, 0x5C0600B0, 8},  {0x5C0600B9, 0x5C0600B9, 9},  {0x5C0600F6, 0x5C060119, 15},
    {0x5C06011B, 0x5C060127, 17}, {0x5C06012A, 0x5C0601B8, 19}, {0x5C0601D0, 0x5C06021F, 21},
    {0x5C060227, 0x5C060227, 22}, {0x5C06024F, 0x5C060279, 26}, {0x7DD70042, 0x7DD70045, 2},
    {0x7DD70057, 0x7DD70057, 3},  {0xA9030044, 0xA9030075, 4},  {0xBE360076, 0xBE36007A, 2},
    {0xE4E8000E, 0xE4E8000E, 1},
};
constexpr Shift kPlayerOffsetShifts[] = {
    {0x36A58, 0x36A58, 0x30}, {0x36AA0, 0x36AA0, 0x34}, {0x3E574, 0x3E574, 0x3C}, {0x3E980, 0x3E980, 0x6C}};

void Store32(uint8_t *base, uint32_t a, uint32_t v) {
  const uint8_t b[4] = {uint8_t(v >> 24), uint8_t(v >> 16), uint8_t(v >> 8), uint8_t(v)};
  std::memcpy(base + a, b, 4);
}

template <size_t N>
uint32_t Shifted(const Shift (&table)[N], uint32_t v) {
  for (const Shift &s : table)
    if (v >= s.first && v <= s.last) return v + s.delta;
  return v;
}

// Script layout: 12 header words (version, functions, variables, externs, records, ..), then each table with
// one pointer slot per entry, strings, constants, code. An instruction is function, table, line << 16 | arg
// count, args; a lone 0 is a return.
constexpr const char *kMovedToSharedReactions[] = {
    "r_boxing_punch2gut", "r_boxing_uppercut", "r_boxing_head_hook", "request_close_in_kombat_end",
    "r_boxing_throw_kneetoface_low", "r_boxing_st_cik_sway_ender", "r_boxing_st_cik_duck_ender",
    "r_throw_block_punch02"};

// externs: 6 words each, word 0 = function name, word 1 = script name (offsets into the strings, 1-based).
uint32_t MoveExterns(uint8_t *base, uint32_t externs, uint32_t count, uint32_t strings, uint32_t string_bytes) {
  auto text = [&](uint32_t offset) {
    return offset && offset <= string_bytes ? reinterpret_cast<char *>(base + strings + offset - 1) : nullptr;
  };
  constexpr char kNew[] = "SharedReactions.mko";
  // Her script has no such text; this variable's name is never looked up and is long enough to hold it.
  constexpr char kSpare[] = "MKONLINE_CHAT_USER_NAME_OPENTAG_HILITE";
  uint32_t target = 0;
  for (uint32_t i = 0; i + sizeof kSpare <= string_bytes && !target; ++i)
    if (std::memcmp(base + strings + i, kSpare, sizeof kSpare) == 0) target = i + 1;
  if (!target) return 0;
  uint32_t moved = 0;
  for (uint32_t i = 0; i < count; ++i) {
    const char *name = text(Load32(base, externs + i * 24)), *script = text(Load32(base, externs + i * 24 + 4));
    if (!name || !script || _stricmp(script, "KloseKombat.mko") != 0) continue;
    for (const char *m : kMovedToSharedReactions)
      if (std::strcmp(name, m) == 0) Store32(base, externs + i * 24 + 4, target), ++moved;
  }
  if (moved) std::memcpy(base + strings + target - 1, kNew, sizeof kNew);
  return moved;
}

void ConvertPrototypeScript(uint8_t *base, uint32_t data, uint32_t size) {
  uint32_t h[12];
  for (uint32_t i = 0; i < 12; ++i) h[i] = Load32(base, data + i * 4);
  const uint32_t end = data + size;
  uint32_t o = data + 0x30 + h[2] * 4;
  const uint32_t functions = o;
  for (uint32_t i = 0; i < h[2]; ++i) {
    if (o + 44 > end) return;
    o += 44 + Load32(base, o + 36) * 20;
  }
  const uint32_t externs = o + h[3] * 20 + h[4] * 4;
  const uint32_t strings = externs + h[4] * 24 + h[5] * 16 + h[7] * 8;
  const uint32_t code = strings + h[9] + h[10];
  if (code > end) return;
  uint32_t calls = 0, offsets = 0;
  for (uint32_t i = 0, f = functions; i < h[2]; ++i) {
    uint32_t p = code + Load32(base, f + 8) * 4;
    const uint32_t stop = p + Load32(base, f + 12);
    f += 44 + Load32(base, f + 36) * 20;
    if (p < code || stop > end) return;
    bool after_height_field = false;
    while (p + 12 <= stop) {
      const uint32_t op = Load32(base, p);
      if (op == 0) {
        p += 4;
        continue;
      }
      const uint32_t table = Load32(base, p + 4), args = Load32(base, p + 8) & 0xFFFF, a = p + 12;
      if (args > 64 || a + args * 4 > stop) break;
      if (op == 63 && args >= 1) {
        const uint32_t v = Load32(base, a), n = Shifted(kFunctionShifts, v);
        if (n != v) Store32(base, a, n), ++calls;
      } else if (op == 7 && (table == 16 || table == 24) && args >= 3) {
        const uint32_t v = Load32(base, a + 8);
        const uint32_t n = after_height_field && v == 0x34 ? 0x3C : Shifted(kPlayerOffsetShifts, v);
        after_height_field = v == 0x36AA0;
        if (n != v) Store32(base, a + 8, n), ++offsets;
      }
      p = a + args * 4;
    }
  }
  const uint32_t moved = MoveExterns(base, externs, h[4], strings, h[9]);
  Store32(base, data + 4, kScriptVersion);
  REXLOG_INFO("roster: prototype script converted ({} functions, {} calls, {} offsets, {} moved)", h[2], calls,
              offsets, moved);
}

void MkvsdcEndingsScriptLoaded(uint8_t *base, uint32_t script, uint32_t data, uint32_t size);  // src/mkvsdc_endings.cpp
void MkvsdcEndingsAsked(uint8_t *base, const char *package);
void MkvsdcEndingsMovieOpened(const char *name);
REX_EXTERN(__imp__sub_826AB0F8);
extern "C" REX_FUNC(sub_826AB0F8) {
  const uint32_t data = Load32(base, ctx.r3.u32 + 128), size = Load32(base, ctx.r3.u32 + 132);
  if (data > 0x10000 && size > 0x30 && Load32(base, data + 4) == kPrototypeScriptVersion)
    ConvertPrototypeScript(base, data, size);
  if (data > 0x10000 && size > 0x30 && Load32(base, data + 4) == kScriptVersion)
    MkvsdcEndingsScriptLoaded(base, ctx.r3.u32, data, size);
  __imp__sub_826AB0F8(ctx, base);
}

// Fills the select screen's extra row for local play (RB opens it: the two bosses, then DLC fighters).
// IsDLC(name) says yes for the hidden boss only while that list is built. sub_82637210 does the same for online
// play and is left alone, so that nobody online is sent a fighter they can't pick.
void MkvsdcTestPadsSelectOpened();  // src/dev/mkvsdc_test_pads.cpp
void MkvsdcSelectGrowList(PPCContext &ctx, uint8_t *base);   // src/mkvsdc_select.cpp
void MkvsdcSelectListReady(PPCContext &ctx, uint8_t *base);  // src/mkvsdc_select.cpp: the extra fighters as tiles
thread_local bool g_building_extra_list = false;
REX_EXTERN(__imp__sub_82636FC0);
void MkvsdcFillExtraList(PPCContext &ctx, uint8_t *base) {
  g_building_extra_list = REXCVAR_GET(mkvsdc_select_dark_kahn);
  __imp__sub_82636FC0(ctx, base);
  g_building_extra_list = false;
  MkvsdcSelectGrowList(ctx, base);
}
extern "C" REX_FUNC(sub_82636FC0) {
  MkvsdcFillExtraList(ctx, base);
  REXLOG_INFO("roster: select screen has {} extra fighters", Load32(base, 0x8300754C));
  MkvsdcSelectListReady(ctx, base);
  MkvsdcTestPadsSelectOpened();
}
thread_local std::string g_extra_asked;  // the fighter IsDLC was asked about last
REX_EXTERN(__imp__sub_826DD740);
extern "C" REX_FUNC(sub_826DD740) {
  if (ctx.r3.u32 > 0x10000) {
    g_extra_asked = reinterpret_cast<const char *>(base + ctx.r3.u32);
    MkvsdcEndingsAsked(base, g_extra_asked.c_str());
  }
  if (g_building_extra_list && ctx.r3.u32 && _stricmp(reinterpret_cast<const char *>(base + ctx.r3.u32), "char_darkkahn") == 0) {
    ctx.r3.u64 = 1;
    return;
  }
  __imp__sub_826DD740(ctx, base);
}

// OpenMovie(name, ..): Movies/<name>.wmv
REX_EXTERN(__imp__sub_8266F2E0);
extern "C" REX_FUNC(sub_8266F2E0) {
  if (ctx.r3.u32 > 0x10000) MkvsdcEndingsMovieOpened(reinterpret_cast<const char *>(base + ctx.r3.u32));
  __imp__sub_8266F2E0(ctx, base);
}

// PlaySoundEvent(name, ..). The select screen (PSelect_PlayCharacterSelectSound) has the announcer laugh for every
// download fighter but the two bosses, right after asking IsDLC(his package). If the announcer's bank has a call
// with the fighter's name (mods bring one: vo_anno_name_<name>), that one is played. A mod's own recording comes first.
bool MkvsdcPlayNameCall(const std::string &fighter);  // src/mkvsdc_name_call.cpp
REX_EXTERN(__imp__sub_826E0B38);  // FindSoundEvent(name, int *slot, int *index): the event or 0
REX_EXTERN(__imp__sub_826E54F8);
extern "C" REX_FUNC(sub_826E54F8) {
  static const char kLaugh[] = "snd_vo_anno_shell.vo_anno_laugh";
  const uint32_t name = ctx.r3.u32;
  if (name > 0x10000 && std::strcmp(reinterpret_cast<const char *>(base + name), kLaugh) == 0 &&
      _strnicmp(g_extra_asked.c_str(), "char_", 5) == 0) {
    if (MkvsdcPlayNameCall(g_extra_asked.substr(5))) {
      REXLOG_INFO("roster: name call of {} from the mod's recording", g_extra_asked);
      ctx.r3.u64 = 0;
      return;
    }
    std::string call = "snd_vo_anno_shell.vo_anno_name_";
    for (const char c : g_extra_asked.substr(5)) call += char(std::tolower(static_cast<unsigned char>(c)));
    if (call.size() < 100) {
      const PPCContext before = ctx;
      ctx.r1.u32 -= 256;
      const uint32_t text = ctx.r1.u32 + 128;
      std::memcpy(base + text, call.c_str(), call.size() + 1);
      ctx.r3.u64 = text;
      ctx.r4.u64 = ctx.r1.u32 + 112;
      ctx.r5.u64 = ctx.r1.u32 + 116;
      __imp__sub_826E0B38(ctx, base);
      const bool found = ctx.r3.u32 != 0;
      REXLOG_INFO("roster: name call {} {}", call, found ? "played" : "not there, the laugh instead");
      if (found) {
        const uint32_t stack = ctx.r1.u32;
        ctx = before;
        ctx.r1.u32 = stack;
        ctx.r3.u64 = text;
        __imp__sub_826E54F8(ctx, base);
        ctx.r1 = before.r1;
        return;
      }
      ctx = before;
    }
  }
  __imp__sub_826E54F8(ctx, base);
}

// IsLocked(FString *name): anyone it doesn't know, the hidden boss included, counts as locked.
REX_EXTERN(__imp__sub_826343B0);
extern "C" REX_FUNC(sub_826343B0) {
  const uint32_t text = ctx.r3.u32 ? Load32(base, ctx.r3.u32) : 0;
  if (text > 0x10000 && REXCVAR_GET(mkvsdc_select_dark_kahn) &&
      _stricmp(reinterpret_cast<const char *>(base + text), "char_darkkahn") == 0) {
    ctx.r3.u64 = 0;
    return;
  }
  __imp__sub_826343B0(ctx, base);
}

// FString(const char *): r3 = this, r4 = text.
REX_EXTERN(__imp__sub_82255018);
extern "C" REX_FUNC(sub_82255018) {
  if (REXCVAR_GET(mkvsdc_roster_trace))
    Trace("str", ctx, base, ctx.r4.u32);
  const uint32_t result = ctx.r3.u32, text = ctx.r4.u32;
  __imp__sub_82255018(ctx, base);
  // The disc has no select screen pictures of the hidden boss (DC_BD_DarkKahn_1.tga, DC_HD_DarkKahn.tga): borrow
  // the first boss's, by renaming the copy that was just made.
  if (text > 0x10000 && std::memcmp(base + text, "DC_", 3) == 0 &&
      _strnicmp(reinterpret_cast<const char *>(base + text + 6), "DarkKahn", 8) == 0) {
    char *copy = reinterpret_cast<char *>(base + Load32(base, result));
    if (Load32(base, result) > 0x10000 && std::strncmp(copy, "DC_", 3) == 0) {
      std::memcpy(copy, "MK", 2);
      std::memcpy(copy + 6, "Shao", 4);
    }
  }
}

// IsNorthAmerica(): the console's region, asked by the scripts of the boot legal screen (left alone: no fighter
// has been loaded by then) and of the two cut fatalities, which cut away from the shot
// there. Both versions are on every disc (fatality_1_cam_<name>, fatality_1_cam_<name>_eu).
REX_EXTERN(__imp__sub_8262CAB0);
extern "C" REX_FUNC(sub_8262CAB0) {
  __imp__sub_8262CAB0(ctx, base);
  // The SDK reports a console of every region, which already means "not North America".
  if (g_fighters_loaded) {
    ctx.r3.u64 = REXCVAR_GET(mkvsdc_uncut_fatalities) ? 0 : 1;
    REXLOG_INFO("roster: first fatality, {} version", ctx.r3.u32 ? "cut" : "uncut");
  }
}

// GConfig->GetInt(section, key, int *value, file). The clips of each fighter go into one block of the "Animation heap",
// sized by [PackageBudget.Character] AnimSequence=4811161 (Xe-MK8Engine.ini); the heap itself is made from the same
// number. Nothing checks it: a fighter with more clips writes over what lies behind, and the game crashes on the first
// frame of the fight. Fighters from mods bring longer clips, so both get more room.
REX_EXTERN(__imp__sub_8225FD38);
extern "C" REX_FUNC(sub_8225FD38) {
  constexpr uint32_t kClipBytes = 9811161;
  const uint32_t section = ctx.r4.u32, key = ctx.r5.u32, value = ctx.r6.u32;
  __imp__sub_8225FD38(ctx, base);
  if (REXCVAR_GET(mkvsdc_roster_trace) && section >= 0x10000 && key >= 0x10000 && value >= 0x10000)
    REXLOG_INFO("roster: ini [{}] {} = {}", reinterpret_cast<const char *>(base + section), reinterpret_cast<const char *>(base + key), Load32(base, value));
  if (section < 0x10000 || key < 0x10000 || value < 0x10000 ||
      std::strcmp(reinterpret_cast<const char *>(base + key), "AnimSequence") != 0 ||
      std::strcmp(reinterpret_cast<const char *>(base + section), "PackageBudget.Character") != 0)
    return;
  const uint32_t was = Load32(base, value);
  if (was >= kClipBytes)
    return;
  uint8_t *p = base + value;
  p[0] = uint8_t(kClipBytes >> 24), p[1] = uint8_t(kClipBytes >> 16), p[2] = uint8_t(kClipBytes >> 8), p[3] = uint8_t(kClipBytes);
  REXLOG_INFO("roster: room for a fighter's clips {} -> {} bytes", was, kClipBytes);
}

// ShowMessageBox(user, title, text, button count, buttons, focused button, ..): a second player who joins has no
// profile, so the game asks "You are not signed in .. Sign in / Continue without saving". Only player 1 has a
// profile here and the box needs a mouse, so answer with the second button.
REX_EXTERN(__imp__sub_827D1810);
extern "C" REX_FUNC(sub_827D1810) {
  const uint32_t user = ctx.r3.u32, buttons = ctx.r6.u32;
  const bool answer = user >= 1 && user <= 3 && buttons == 2 && !REXCVAR_GET(headless);
  REXLOG_INFO("message box: user {} buttons {}{}", user, buttons, answer ? ", answered: continue without saving" : "");
  if (answer) {
    ctx.r8.u64 = 1;
    REXCVAR_SET(headless, true);
  }
  __imp__sub_827D1810(ctx, base);
  if (answer) REXCVAR_SET(headless, false);
}

// PickOpponent(player, char *name, size, ladder step): r4 = the name it writes.
REX_EXTERN(__imp__sub_82638ED0);
extern "C" REX_FUNC(sub_82638ED0) {
  const uint32_t name = ctx.r4.u32, step = ctx.r6.u32;
  __imp__sub_82638ED0(ctx, base);
  if (REXCVAR_GET(mkvsdc_roster_trace))
    REXLOG_INFO("roster: opponent for step {} = {}", step, reinterpret_cast<const char *>(base + name));
}

// Localize(section, key, fallback): "BUG ME" on screen means the key isn't in Coalesced.<language>.
REX_EXTERN(__imp__sub_826DB640);
extern "C" REX_FUNC(sub_826DB640) {
  const uint32_t section = ctx.r3.u32, key = ctx.r4.u32;
  __imp__sub_826DB640(ctx, base);
  if (REXCVAR_GET(mkvsdc_roster_trace) && section > 0x10000 && key > 0x10000 && ctx.r3.u32 > 0x10000) {
    static std::set<std::string> seen;
    static std::mutex lock;
    const auto s = [&](uint32_t a) { return std::string(reinterpret_cast<const char *>(base + a)); };
    const std::string line = s(section) + "." + s(key) + " = " + s(ctx.r3.u32);
    std::lock_guard<std::mutex> g(lock);
    if (seen.size() < 3000 && seen.insert(line).second)
      REXLOG_INFO("roster: text {}", line);
  }
}

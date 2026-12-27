// This game: more costumes for a fighter, chosen on the character select screen with LB (setting: mkvsdc_costumes).
//
// A mod brings the fighter's package a second time, with another body, as "CHAR_<Fighter>~<number>_<Label>.xxx" beside the
// other packages ("CHAR_Scorpion~2_Klassic.xxx"). Inside it is still the package CHAR_Scorpion: when the game opens that
// file to load the fighter, it gets the chosen one instead. Everything else (moves, voice, menus) stays the fighter's.
//
// Each player's choice is remembered per fighter until the game is closed. An opponent whom nobody chose on the select
// screen wears the game's own costume. In a fight of a fighter against himself there is one package, and player 1's
// choice counts.
//
// The hint under the tiles is an ImGui overlay.

#include <algorithm>
#include <atomic>
#include <cctype>
#include <chrono>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <filesystem>
#include <map>
#include <memory>
#include <mutex>
#include <string>
#include <vector>

#include <imgui.h>

#include <rex/cvar.h>
#include <rex/filesystem.h>
#include <rex/hook.h>
#include <rex/logging.h>
#include <rex/ppc/context.h>
#include <rex/ppc/function.h>
#include <rex/runtime.h>
#include <rex/ui/imgui_dialog.h>
#include <rex/ui/imgui_drawer.h>
#include <rex/ui/windowed_app_context.h>

#include "mkvsdc_costumes.h"
#include "mkvsdc_mods.h"
#include "mkvsdc_settings_menu.h"

REXCVAR_DEFINE_BOOL(mkvsdc_costumes, true, "mkvsdc", "LB on the character select screen changes a fighter's costume (needs a costume mod)");
REXCVAR_DEFINE_INT32(mkvsdc_p1_costume, 0, "mkvsdc", "Player 1's costume whatever was chosen, 0 = as chosen (development)");
REXCVAR_DEFINE_INT32(mkvsdc_p2_costume, 0, "mkvsdc", "Player 2's costume whatever was chosen, 0 = as chosen (development)");

REX_EXTERN(__imp__sub_822E5598);  // makes the grid of a cape's bones
REX_EXTERN(__imp__sub_82276A18);  // handle of a file: (result, file manager, name {text, length, room}); opened once, then kept by name
REX_EXTERN(__imp__sub_82628600);  // ButtonPressed(pad, mask)
REX_EXTERN(__imp__sub_82760990);  // empties place n of the four package files kept in memory
REX_EXTERN(__imp__sub_822CD618);  // CollectGarbage(flags to keep, everything at once)

namespace {
constexpr uint32_t kLB = 0x1000;
constexpr uint32_t kPlayers = 0x82FC8910, kPlayerSize = 55964, kNameOffset = 24;  // as in mkvsdc_roster.cpp

uint32_t Load32(const uint8_t *base, uint32_t a) {
  const uint8_t *p = base + a;
  return uint32_t(p[0]) << 24 | uint32_t(p[1]) << 16 | uint32_t(p[2]) << 8 | p[3];
}
std::string Lower(std::string s) {
  for (char &c : s) c = char(std::tolower(static_cast<unsigned char>(c)));
  return s;
}

struct Costume {
  int number = 0;
  std::string file, label;
};
using Costumes = std::vector<Costume>;

std::string AssetFolder() {
  const std::filesystem::path root = MkvsdcModsRoot();
  return root.empty() ? std::string() : rex::path_to_utf8(root / "Asset");
}

// fighter (package without "char_", small letters) -> his extra costumes in the order of their numbers
const std::map<std::string, Costumes> &All() {
  static const std::map<std::string, Costumes> all = [] {
    std::map<std::string, Costumes> m;
    const std::string folder = AssetFolder();
    std::error_code e;
    if (folder.empty()) return m;
    size_t files = 0;
    for (const auto &entry : std::filesystem::directory_iterator(rex::to_path(folder), e)) {
      const std::string name = rex::path_to_utf8(entry.path().filename());
      const size_t mark = name.find('~');
      if (name.size() > 80 || mark == std::string::npos || mark < 6 || Lower(name.substr(0, 5)) != "char_" ||
          Lower(rex::path_to_utf8(entry.path().extension())) != ".xxx")
        continue;
      Costume c;
      c.file = name;
      size_t at = mark + 1;
      while (at < name.size() && std::isdigit(static_cast<unsigned char>(name[at]))) c.number = c.number * 10 + (name[at++] - '0');
      if (at < name.size() && name[at] == '_') ++at;
      c.label = name.substr(at, name.size() - 4 - at);
      std::replace(c.label.begin(), c.label.end(), '_', ' ');
      if (c.number <= 0) continue;
      m[Lower(name.substr(5, mark - 5))].push_back(c);
      ++files;
    }
    for (auto &[fighter, list] : m)
      std::sort(list.begin(), list.end(), [](const Costume &a, const Costume &b) { return a.number < b.number; });
    REXLOG_INFO("costume: {} costumes for {} fighters", files, m.size());
    return m;
  }();
  return all;
}

int64_t Now() {
  return std::chrono::duration_cast<std::chrono::milliseconds>(std::chrono::steady_clock::now().time_since_epoch()).count();
}

// What the hint shows; written by the game, read by the UI thread.
struct Shown {
  int64_t at = 0;       // when this player was last seen choosing
  std::string fighter;
  int index = 0;  // 0 = the game's own costume
};
std::mutex g_lock;
Shown g_shown[2];
std::map<std::string, int> g_choice[2];  // fighter -> index
bool g_chose[2] = {};                    // this player moved the cursor on the last select screen
std::map<std::string, int> g_worn;       // fighter -> index of the costume of his last fight
std::atomic<bool> g_hint{false};
bool g_open = false;  // the select screen, not online

// The costume to load for this fighter, 0 = the game's own.
int Wanted(const uint8_t *base, const std::string &fighter) {
  const int forced[2] = {REXCVAR_GET(mkvsdc_p1_costume), REXCVAR_GET(mkvsdc_p2_costume)};
  std::lock_guard<std::mutex> g(g_lock);
  for (int p = 0; p < 2; ++p) {
    const uint32_t text = Load32(base, kPlayers + p * kPlayerSize + kNameOffset);
    if (text < 0x10000 || Lower(std::string(reinterpret_cast<const char *>(base + text), strnlen(reinterpret_cast<const char *>(base + text), 64))) != "char_" + fighter)
      continue;
    if (forced[p]) return forced[p];
    if (!g_chose[p]) continue;
    const auto it = g_choice[p].find(fighter);
    return it == g_choice[p].end() ? 0 : it->second;
  }
  return 0;
}

// ---- the hint ----

class Hint final : public rex::ui::ImGuiDialog {
 public:
  explicit Hint(rex::ui::ImGuiDrawer *d) : ImGuiDialog(d) {}

 protected:
  void OnClose() override { g_hint.store(false); }

  void OnDraw(ImGuiIO &io) override {
    Shown shown[2];
    {
      std::lock_guard<std::mutex> g(g_lock);
      shown[0] = g_shown[0], shown[1] = g_shown[1];
    }
    const int64_t now = Now();
    if (now - std::max(shown[0].at, shown[1].at) > 1500) {
      Close();
      return;
    }
    // The game's 16:9 picture in the middle of the window.
    float w = io.DisplaySize.x, h = io.DisplaySize.y;
    const float x0 = std::max(0.0f, (w - h * 16 / 9) / 2), y0 = std::max(0.0f, (h - w * 9 / 16) / 2);
    w -= 2 * x0, h -= 2 * y0;
    ImDrawList *list = ImGui::GetForegroundDrawList();
    for (int p = 0; p < 2; ++p)
      if (now - shown[p].at < 250) DrawPlayer(list, shown[p], p, x0, y0, w, h);
  }

 private:
  void DrawPlayer(ImDrawList *list, const Shown &s, int p, float x0, float y0, float w, float h) {
    const auto it = All().find(s.fighter);
    if (it == All().end()) return;
    const Costumes &c = it->second;
    // The first outfit of a fighter from another game is that game's.
    static const std::map<std::string, const char *> kFirst = {
        {"humansmoke", "MK9 Default"}, {"quanchimk9", "MK9 Default"}, {"kunglaomk9", "MK9 Default"}, {"johnnycage", "MK9 Default"},
        {"ermacsouls", "MK9 Default"}, {"reptilemk9", "MK9 Default"}, {"harly", "Injustice Default"}, {"doomsdaymk", "Injustice Default"},
        {"raventitan", "Injustice Default"}, {"aquamaninj", "Injustice Default"}};
    const auto first = kFirst.find(s.fighter);
    const std::string label = s.index > 0 && s.index <= int(c.size()) ? c[size_t(s.index) - 1].label : first != kFirst.end() ? first->second : "Original";
    const std::string count = std::to_string(s.index + 1) + " / " + std::to_string(c.size() + 1);
    const ImU32 ink = IM_COL32(244, 244, 246, 255), soft = IM_COL32(190, 190, 200, 255), side = p ? IM_COL32(70, 120, 255, 255) : IM_COL32(230, 40, 40, 255);
    ImFont *font = mkvsdc_settings_menu::Font(h * 0.031f);
    if (!font) font = ImGui::GetFont();
    const float size = font->LegacySize;
    const auto wide = [&](const std::string &t) { return font->CalcTextSizeA(size, 10000, 0, t.c_str()).x; };

    // [LB] Costume: Klassic  3 / 5     player 1 from the left edge of the tiles, player 2 up to the right edge
    const std::string what = "Costume: ";
    const float pad = size * 0.45f, box = wide("LB") + pad * 1.2f, total = box + pad + wide(what) + wide(label) + pad * 2 + wide(count);
    const float middle = y0 + h * 0.977f, top = middle - size * 0.62f, bottom = middle + size * 0.62f;
    float x = p ? x0 + w * 0.883f - total : x0 + w * 0.119f;
    list->AddRectFilled(ImVec2(x - pad, top), ImVec2(x + total + pad, bottom), IM_COL32(8, 8, 10, 215), size * 0.25f);
    list->AddRect(ImVec2(x - pad, top), ImVec2(x + total + pad, bottom), side, size * 0.25f, 0, std::max(1.0f, h / 720));
    list->AddRectFilled(ImVec2(x, top + size * 0.13f), ImVec2(x + box, bottom - size * 0.13f), IM_COL32(225, 225, 230, 255), size * 0.3f);
    const float text = middle - size * 0.5f;
    list->AddText(font, size, ImVec2(x + pad * 0.6f, text), IM_COL32(10, 10, 12, 255), "LB");
    x += box + pad;
    list->AddText(font, size, ImVec2(x, text), soft, what.c_str());
    x += wide(what);
    list->AddText(font, size, ImVec2(x, text), ink, label.c_str());
    x += wide(label) + pad * 2;
    list->AddText(font, size, ImVec2(x, text), soft, count.c_str());
  }
};

void OpenHint() {
  if (g_hint.exchange(true)) return;
  auto *rt = rex::Runtime::instance();
  if (!rt || !rt->app_context()) {
    g_hint.store(false);
    return;
  }
  rt->app_context()->CallInUIThreadDeferred([] {
    auto *r = rex::Runtime::instance();
    if (r && r->imgui_drawer()) new Hint(r->imgui_drawer());  // deletes itself on Close()
    else g_hint.store(false);
  });
}
}  // namespace

// ---- the select screen (called by mkvsdc_select.cpp) ----


void MkvsdcCostumesScreenOpened(bool online) {
  g_open = !online;
  std::lock_guard<std::mutex> g(g_lock);
  g_chose[0] = g_chose[1] = false;
}

void MkvsdcCostumesScreenClosed() { g_open = false; }

// Once a frame for every player who is choosing. fighter: the package under the cursor without "char_".
void MkvsdcCostumesTick(PPCContext &ctx, uint8_t *base, int player, uint32_t pad, const std::string &fighter) {
  if (!g_open || !REXCVAR_GET(mkvsdc_costumes) || player < 0 || player > 1) return;
  const std::string who = Lower(fighter);
  const auto it = All().find(who);
  bool pressed = false;
  if (it != All().end()) {
    const PPCContext saved = ctx;
    ctx.r3.u64 = pad, ctx.r4.u64 = kLB;
    __imp__sub_82628600(ctx, base);
    pressed = ctx.r3.u32 != 0;
    ctx = saved;
  }
  {
    std::lock_guard<std::mutex> g(g_lock);
    g_chose[player] = true;
    if (it == All().end()) return;
    int &index = g_choice[player][who];
    Shown &s = g_shown[player];
    s.at = Now();
    if (pressed) {
      index = (index + 1) % (int(it->second.size()) + 1);
      REXLOG_INFO("costume: player {} {} {} {}", player + 1, who, index, index ? it->second[size_t(index) - 1].label : "Original");
    }
    s.fighter = who;
    s.index = index;
  }
  OpenHint();
}

// ---- the game's files ----

// Called by LoadFighters (mkvsdc_roster.cpp) when it starts on the next fight's two fighters; the last fight's are let go
// by then. Settles what both wear: later reads of the file (the game streams textures) must come from the same costume.
// Two things keep a fighter from being read again, and he would keep the last fight's costume: his objects stay until the
// engine cleans up at some later time, and the files of the last two fighters are kept in memory (places 0 and 1 of the
// table at 0x8300E7E8: name 8, size, used, address, number).
void MkvsdcCostumesBeforeLoad(PPCContext &ctx, uint8_t *base) {
  if (!REXCVAR_GET(mkvsdc_costumes)) return;
  bool other = false;
  for (int p = 0; p < 2; ++p) {
    const uint32_t text = Load32(base, kPlayers + p * kPlayerSize + kNameOffset);
    if (text < 0x10000) continue;
    const std::string name = Lower(std::string(reinterpret_cast<const char *>(base + text), strnlen(reinterpret_cast<const char *>(base + text), 64)));
    const auto it = name.size() > 5 ? All().find(name.substr(5)) : All().end();
    if (it == All().end()) continue;
    const int index = std::clamp(Wanted(base, it->first), 0, int(it->second.size()));
    std::lock_guard<std::mutex> g(g_lock);
    int &worn = g_worn[it->first];
    if (worn != index) other = true;
    worn = index;
    REXLOG_INFO("costume: player {} {} wears {}", p + 1, it->first, index ? it->second[size_t(index) - 1].file : "his own");
  }
  g_open = false;
  if (!other) return;
  const PPCContext saved = ctx;
  ctx.r3.u64 = 1ull << 58;  // the engine's own flags for this (its "OBJ GARBAGE" command)
  ctx.r4.u64 = 1;
  __imp__sub_822CD618(ctx, base);
  for (uint32_t place = 0; place < 2; ++place) {
    if (!Load32(base, 0x8300E7E8 + place * 24 + 16)) continue;
    ctx = saved;
    ctx.r3.u64 = place;
    __imp__sub_82760990(ctx, base);
  }
  ctx = saved;
}

// "..\Asset\CHAR_Scorpion.xxx" -> the chosen costume's file
extern "C" REX_FUNC(sub_82276A18) {
  const uint32_t name = ctx.r5.u32, chars = name > 0x10000 ? Load32(base, name) : 0;
  if (chars > 0x10000 && REXCVAR_GET(mkvsdc_costumes)) {
    const char *text = reinterpret_cast<const char *>(base + chars);
    const size_t size = strnlen(text, 200);
    size_t slash = size;
    while (slash > 0 && text[slash - 1] != '\\' && text[slash - 1] != '/') --slash;
    if (size < 200 && size - slash > 9 && _strnicmp(text + slash, "char_", 5) == 0 && _stricmp(text + size - 4, ".xxx") == 0) {
      const std::string fighter = Lower(std::string(text + slash + 5, size - slash - 9));
      const auto it = All().find(fighter);
      int index = 0;
      if (it != All().end()) {
        std::lock_guard<std::mutex> g(g_lock);
        const auto worn = g_worn.find(fighter);
        index = worn == g_worn.end() ? 0 : worn->second;
      }
      if (index > 0) {
        const std::string other = std::string(text, slash) + it->second[size_t(index) - 1].file;
        const PPCRegister stack = ctx.r1;
        const uint32_t room = (stack.u32 - 512) & ~15u, length = uint32_t(other.size()) + 1;
        const auto store = [&](uint32_t a, uint32_t v) {
          const uint8_t b[4] = {uint8_t(v >> 24), uint8_t(v >> 16), uint8_t(v >> 8), uint8_t(v)};
          std::memcpy(base + a, b, 4);
        };
        store(room, stack.u32);
        store(room + 112, room + 128);
        store(room + 116, length);
        store(room + 120, length);
        std::memcpy(base + room + 128, other.c_str(), length);
        ctx.r1.u64 = room;
        ctx.r5.u64 = room + 112;
        __imp__sub_82276A18(ctx, base);
        ctx.r1 = stack;
        return;
      }
    }
  }
  __imp__sub_82276A18(ctx, base);
}

// CapeGrid(cloth, ..): finds the bones of a cape by the names they have in the game's own body ("CLOTH_Cape_C1") for a
// smoother cape. Another body has others: the places it did not find stay -1 and the smoothing then writes anywhere.
extern "C" REX_FUNC(sub_822E5598) {
  const uint32_t cloth = ctx.r3.u32;
  __imp__sub_822E5598(ctx, base);
  const uint32_t grid = Load32(base, cloth + 132), n = Load32(base, cloth + 136);
  bool whole = true;
  for (uint32_t i = 0; i < n && i < 256; ++i) whole &= Load32(base, grid + i * 4) != 0xFFFFFFFF;
  if (whole) return;
  std::memset(base + cloth + 144, 0, 8);  // no rows, no columns
  REXLOG_INFO("costume: a cape without the game's bone names, not smoothed");
}

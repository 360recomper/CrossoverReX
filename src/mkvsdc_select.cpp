// This game: the extra fighters as real tiles of the character select screen (a third row, smaller tiles when there are many).
// Setting: mkvsdc_select_grid (off = the original grid with the hidden RB row).
//
// The game keeps working with its own RB row ("extra row"): a list without a size limit, one selected index per player.
// This file only shows that list as tiles and moves the cursor through it:
//   - tiles: copies of the movie's own tile (exported as MK_scorpion_mc), made with attachMovie once the list is filled
//   - cursor: PlayerSelect.mko asks "was RB pressed" and "LEFT / RIGHT"; stepping onto a new tile answers RB (enter the
//     extra row) with the index already set, stepping off it answers RB again (leave) with row and column already set
//   - the names above the grid move up: one number in the loaded movie
// Everything else (locks, names, voices, big pictures, random select, starting) stays the game's own work. Online play keeps
// the RB row.

#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstdlib>
#include <cstring>
#include <filesystem>
#include <string>
#include <utility>
#include <vector>

#include <rex/cvar.h>
#include <rex/hook.h>
#include <rex/logging.h>
#include <rex/ppc/context.h>
#include <rex/ppc/function.h>

#include "mkvsdc_costumes.h"
#include "mkvsdc_mods.h"

REXCVAR_DEFINE_BOOL(mkvsdc_select_grid, true, "mkvsdc", "Extra fighters as tiles on the select screen (off = the original RB row)");
REXCVAR_DEFINE_INT32(mkvsdc_select_grid_fake, 0, "mkvsdc", "Repeat the extra fighters until there are this many (development)");
REXCVAR_DEFINE_BOOL(mkvsdc_select_trace, false, "mkvsdc", "Log what the scripts tell their movies (development)");

REX_EXTERN(__imp__sub_822550D0);  // ~FString()
REX_EXTERN(__imp__sub_822B52B8);  // FString(FName)
REX_EXTERN(__imp__sub_82575868);  // room for one more element of (size, array)
REX_EXTERN(__imp__sub_82628600);  // ButtonPressed(pad, mask)
REX_EXTERN(__imp__sub_82634ED0);  // loads <fighter>_<suffix>[_n] of every download fighter (suffix, 4:3)
REX_EXTERN(__imp__sub_82635178);  // NextExtraFighter(player, char *name, size)
REX_EXTERN(__imp__sub_826352A0);  // PreviousExtraFighter(player, char *name, size)
REX_EXTERN(__imp__sub_82637610);  // CurrentExtraFighter(player, char *name, size)
REX_EXTERN(__imp__sub_826B78D0);  // script call MemSet(address, value, size)
REX_EXTERN(__imp__sub_826C8B30);  // script call ButtonHeld(pad, mask)
REX_EXTERN(__imp__sub_826C8B78);  // script call ButtonPressed(pad, mask)
REX_EXTERN(__imp__sub_826D9320);  // UIElement::Invoke(method, format, arguments)
REX_EXTERN(__imp__sub_826DA198);  // OpenMovie(name, ..)
REX_EXTERN(__imp__sub_826DB850);  // DownloadContentID(package)
REX_EXTERN(__imp__sub_826DD5F8);  // IsMK(package)
REX_EXTERN(__imp__sub_826FB398);  // the online session or 0
REX_EXTERN(__imp__sub_82761CE8);  // LoadPackage(group, name, -1)
REX_EXTERN(__imp__sub_82786160);  // GFx memory file(this, name, data, size)
extern "C" REX_FUNC(sub_826DD740);  // IsDLC(package), mkvsdc_roster.cpp
extern "C" REX_FUNC(sub_826343B0);  // IsLocked(FString *), mkvsdc_roster.cpp
void MkvsdcFillExtraList(PPCContext &ctx, uint8_t *base);  // mkvsdc_roster.cpp

namespace {
constexpr uint32_t kExtraList = 0x83007548, kExtraCount = 0x8300754C, kExtraIndex = 0x83007560;
constexpr uint32_t kScriptMachine = 0x83008B88;  // -> +32 result, +64 -> +4, +8, .. arguments of the current engine call
// pselect_plyr_data: 72 bytes a player
constexpr uint32_t kPlayerData = 72, kPad = 0, kInRow = 12, kState = 24, kRow = 28, kColumn = 32, kRandom = 44;
constexpr uint32_t kUp = 1, kDown = 2, kLeft = 4, kRight = 8, kBack = 128, kRB = 0x2000;
constexpr int kOldColumns = 10, kOldRows = 2;

uint32_t Load32(const uint8_t *base, uint32_t a) {
  const uint8_t *p = base + a;
  return uint32_t(p[0]) << 24 | uint32_t(p[1]) << 16 | uint32_t(p[2]) << 8 | p[3];
}
void Store32(uint8_t *base, uint32_t a, uint32_t v) {
  const uint8_t b[4] = {uint8_t(v >> 24), uint8_t(v >> 16), uint8_t(v >> 8), uint8_t(v)};
  std::memcpy(base + a, b, 4);
}
const char *Text(const uint8_t *base, uint32_t a) { return a > 0x10000 ? reinterpret_cast<const char *>(base + a) : ""; }

// The two movies (1280x720 and 640x480 stages). x, y = the first old tile; parent = where heads1 / heads2 rest.
struct Movie {
  double x, y, step_x, step_y, parent_x[2], parent_y;
};
constexpr Movie kMovies[2] = {{150.8, 499.0, 97.95, 93.05, {691.5, 1181.25}, 547.1}, {50.0, 331.0, 53.95, 58.9, {591.0, 860.9}, 384.0}};

struct Fighter {
  std::string name;  // package without "char_"
  bool mk = false, dc = false, dlc = false, locked = false, own_ui = false;  // own_ui: his pictures are in <name>_UI
  uint32_t id = 0;
  int column = 0, row = 0, state = 0;  // state: the frame its tile shows (2 = nobody)
};
struct Grid {
  int columns = kOldColumns, rows = kOldRows;
  double scale = 1;
  int left() const { return (columns - kOldColumns) / 2; }
  int top() const { return rows - kOldRows; }
};

bool g_active = false, g_painted = false, g_narrow = false;
uint32_t g_screen = 0, g_players = 0;  // the movie's UI element, pselect_plyr_data
uint32_t g_cleared[3] = {};            // the last 72 byte blocks the script cleared
Grid g_grid;
std::vector<Fighter> g_fighters;  // in the game's list order (= index)
bool g_leaving[2] = {};           // B was pressed on a new tile, the game asks "still wish to exit?"
int g_target[2] = {-1, -1};       // the extra fighter the cursor steps to next
int g_shown[2] = {};              // DLC_SetState of each player while in the extra row, 0 = not there

// A call into the game with room on its stack for texts and arguments.
class Call {
 public:
  Call(PPCContext &ctx, uint8_t *base) : ctx_(ctx), base_(base), saved_(ctx) {
    ctx_.r1.u32 = (saved_.r1.u32 - 2048) & ~15u;
    Store32(base_, ctx_.r1.u32, saved_.r1.u32);
    next_ = ctx_.r1.u32 + 256;
  }
  ~Call() { ctx_ = saved_; }
  Call(const Call &) = delete;
  Call &operator=(const Call &) = delete;
  uint32_t Room(uint32_t bytes) {
    const uint32_t a = next_;
    next_ = (next_ + bytes + 15) & ~15u;
    std::memset(base_ + a, 0, bytes);
    return a;
  }
  uint32_t Put(const std::string &s) {
    const uint32_t a = Room(uint32_t(s.size()) + 1);
    std::memcpy(base_ + a, s.c_str(), s.size() + 1);
    return a;
  }
  template <typename F>
  uint32_t operator()(F *f, uint32_t a, uint32_t b = 0, uint32_t c = 0, uint32_t d = 0) {
    ctx_.r3.u64 = a, ctx_.r4.u64 = b, ctx_.r5.u64 = c, ctx_.r6.u64 = d;
    f(ctx_, base_);
    return ctx_.r3.u32;
  }

 private:
  PPCContext &ctx_;
  uint8_t *base_;
  PPCContext saved_;
  uint32_t next_;
};

// movie.<method>(..): texts and whole numbers, as the scripts do it.
struct Argument {
  std::string text;
  int number = 0;
  bool is_text = false;
  Argument(const char *s) : text(s), is_text(true) {}
  Argument(const std::string &s) : text(s), is_text(true) {}
  Argument(int n) : number(n) {}
};
void Invoke(PPCContext &ctx, uint8_t *base, const std::string &method, const std::vector<Argument> &args) {
  Call call(ctx, base);
  std::string format;
  const uint32_t list = call.Room(uint32_t(args.size() + 1) * 8);
  for (size_t i = 0; i < args.size(); ++i) {
    format += format.empty() ? "" : ",";
    format += args[i].is_text ? "%s" : "%d";
    Store32(base, list + uint32_t(i) * 8 + 4, args[i].is_text ? call.Put(args[i].text) : uint32_t(args[i].number));
  }
  call(&__imp__sub_826D9320, g_screen, call.Put(method), call.Put(format), list);
}

// movie.SetVariable(path, number)
void SetNumber(PPCContext &ctx, uint8_t *base, const std::string &path, double value) {
  const uint32_t movie = Load32(base, g_screen + 76);
  if (movie < 0x10000) return;
  const uint32_t set = Load32(base, Load32(base, movie) + 44);
  Call call(ctx, base);
  const uint32_t v = call.Room(16), text = call.Put(path);
  uint64_t bits;
  std::memcpy(&bits, &value, 8);
  Store32(base, v, 3);  // a number
  Store32(base, v + 8, uint32_t(bits >> 32));
  Store32(base, v + 12, uint32_t(bits));
  ctx.r3.u64 = movie, ctx.r4.u64 = text, ctx.r5.u64 = v, ctx.r6.u64 = 0;
  if (PPCFunc *f = rex::runtime::ResolveIndirectFunction(set)) f(ctx, base);
}

int Extras() { return int(g_fighters.size()); }

// The smallest grid that holds everybody. The old 10 x 2 tiles stay together at the bottom, in the middle.
Grid GridFor(int extras) {
  Grid g;
  if (extras <= 0) return g;
  for (const Grid &k : {Grid{10, 3, 1.0}, Grid{14, 3, 10 / 14.0}, Grid{14, 4, 10 / 14.0}, Grid{16, 5, 0.6}, Grid{20, 6, 0.5}}) {
    g = k;
    if (extras <= k.columns * k.rows - kOldColumns * kOldRows) break;
  }
  return g;
}
bool IsOld(int column, int row) {
  return row >= g_grid.top() && column >= g_grid.left() && column < g_grid.left() + kOldColumns;
}
int ExtraAt(int column, int row) {
  for (int i = 0; i < Extras(); ++i)
    if (g_fighters[i].column == column && g_fighters[i].row == row) return i;
  return -1;
}

// The first side from the left, the second from the right, everyone else after the first; the columns beside the old tiles first, then the rows above.
void Place() {
  g_grid = GridFor(Extras());
  std::vector<std::pair<int, int>> cells;  // column, row
  for (int row = g_grid.top(); row < g_grid.rows; ++row)
    for (int c = 0; c < g_grid.left(); ++c) cells.push_back({c, row});
  for (int row = g_grid.top() - 1; row >= 0; --row)
    for (int c = 0; c < g_grid.columns; ++c) cells.push_back({c, row});
  for (int row = g_grid.top(); row < g_grid.rows; ++row)
    for (int c = g_grid.columns - 1; c >= g_grid.left() + kOldColumns; --c) cells.push_back({c, row});
  std::vector<int> sides[2];
  for (int i = 0; i < Extras(); ++i) sides[g_fighters[i].dc].push_back(i);
  for (auto &side : sides)
    std::stable_sort(side.begin(), side.end(), [](int a, int b) {
      const auto key = [](const Fighter &f) { return std::make_pair(f.mk || f.dc ? (f.dlc ? 1 : 0) : 2, f.id); };
      return key(g_fighters[a]) < key(g_fighters[b]);
    });
  std::vector<std::pair<int, int>> taken;
  const auto put = [&](const std::vector<int> &side, bool mirrored) {
    size_t next = 0;
    for (const int i : side) {
      g_fighters[i].column = g_fighters[i].row = -1;
      while (next < cells.size()) {
        std::pair<int, int> cell = cells[next++];
        if (mirrored) cell.first = g_grid.columns - 1 - cell.first;
        if (std::find(taken.begin(), taken.end(), cell) != taken.end()) continue;
        taken.push_back(cell);
        g_fighters[i].column = cell.first, g_fighters[i].row = cell.second;
        break;
      }
    }
  };
  put(sides[1], true);
  put(sides[0], false);
}

// The disc has no tile of the hidden boss. A mod may bring DarkKahn_UI.xxx, else he shows the first boss's.
bool HasMod(const char *file) {
  std::error_code e;
  const std::filesystem::path root = MkvsdcModsRoot();
  return !root.empty() && (std::filesystem::exists(root / "Asset" / file, e) || std::filesystem::exists(root / file, e));
}

void ReadFighters(PPCContext &ctx, uint8_t *base) {
  g_fighters.clear();
  const uint32_t list = Load32(base, kExtraList), count = Load32(base, kExtraCount);
  for (uint32_t i = 0; i < count && i < 100; ++i) {
    Call call(ctx, base);
    const uint32_t text = call(&__imp__sub_822B52B8, call.Room(16), list + i * 8);
    const uint32_t name = Load32(base, text);
    Fighter f;
    const std::string package = Text(base, name);
    f.name = package.size() > 5 ? package.substr(5) : package;
    f.dlc = call(&sub_826DD740, name) != 0;
    f.mk = call(&__imp__sub_826DD5F8, name) != 0;
    f.dc = !f.mk;
    f.own_ui = f.dlc;
    if (_stricmp(package.c_str(), "char_darkkahn") == 0) {
      f.mk = f.dc = false;
      f.own_ui = HasMod("DarkKahn_UI.xxx");
    }
    f.id = f.dlc ? call(&__imp__sub_826DB850, name) : 0;
    f.locked = call(&sub_826343B0, text) != 0;
    call(&__imp__sub_822550D0, text);
    g_fighters.push_back(f);
  }
}

std::string TilePath(int i) {
  return std::string("ps.heads") + (g_fighters[i].column * 2 < g_grid.columns ? "1" : "2") + ".extra" + std::to_string(i);
}

void PutTile(PPCContext &ctx, uint8_t *base, const std::string &path, int side, int column, int row) {
  const Movie &m = kMovies[g_narrow];
  const double x = m.x + kOldColumns / 2 * m.step_x + (column - g_grid.columns / 2.0) * m.step_x * g_grid.scale;
  const double y = m.y + kOldRows * m.step_y + (row - g_grid.rows) * m.step_y * g_grid.scale;
  SetNumber(ctx, base, path + "._x", x - m.parent_x[side]);
  SetNumber(ctx, base, path + "._y", y - m.parent_y);
  if (g_grid.scale != 1) {
    SetNumber(ctx, base, path + "._xscale", g_grid.scale * 100);
    SetNumber(ctx, base, path + "._yscale", g_grid.scale * 100);
  }
}

void MakeTiles(PPCContext &ctx, uint8_t *base) {
  if (g_grid.scale != 1) {
    // the grey plates under the old tiles, which would show in empty places
    SetNumber(ctx, base, "ps.grayL._visible", 0);
    SetNumber(ctx, base, "ps.grayR._visible", 0);
    for (int side = 0; side < 2; ++side)
      for (int i = 0; i < kOldColumns; ++i)
        PutTile(ctx, base, "ps.heads" + std::to_string(side + 1) + ".head" + std::to_string(i + 1), side,
                g_grid.left() + side * 5 + i % 5, g_grid.top() + i / 5);
  }
  for (int i = 0; i < Extras(); ++i) {
    if (g_fighters[i].column < 0) continue;
    const std::string path = TilePath(i);
    const size_t dot = path.rfind('.');
    Invoke(ctx, base, path.substr(0, dot) + ".attachMovie", {"MK_scorpion_mc", path.substr(dot + 1), 1000 + i});
    PutTile(ctx, base, path, path[8] - '1', g_fighters[i].column, g_fighters[i].row);
  }
}

// The pictures: a pack's own "#<Name>_ui.head", the disc's "MK_HD_<name>.tga". The _UI packages are in memory by now.
void PaintTiles(PPCContext &ctx, uint8_t *base) {
  for (int i = 0; i < Extras(); ++i) {
    Fighter &f = g_fighters[i];
    if (f.column < 0) continue;
    std::string picture;
    if (f.own_ui) {
      picture = "#" + f.name + (g_narrow ? "_ui_n.head.tga" : "_ui.head.tga");
    } else {
      const bool dark_kahn = !f.mk && !f.dc;
      picture = std::string(f.dc ? "DC" : "MK") + "_HD_" + (dark_kahn ? "ShaoKahn" : f.name) + (f.locked ? "_lock" : "") +
                (g_narrow ? "_n" : "") + ".tga";
    }
    Invoke(ctx, base, TilePath(i) + ".SetImage", {picture});
    f.state = 0;
  }
  g_painted = true;
}

// Frames of a tile: 2 nobody, 3 / 4 player 1 / 2 is on it, 6 / 7 player 1 / 2 has chosen it, 5, 8, 9, 10 both.
void ShowCursors(PPCContext &ctx, uint8_t *base) {
  if (!g_painted) return;
  for (int i = 0; i < Extras(); ++i) {
    int on[2] = {};
    for (int p = 0; p < 2; ++p)
      if (g_shown[p] && int(Load32(base, kExtraIndex + p * 4)) == i) on[p] = g_shown[p] == 1 ? 1 : 2;
    int state = 2;
    if (on[0] && on[1]) state = on[0] == 1 ? (on[1] == 1 ? 5 : 9) : (on[1] == 1 ? 10 : 8);
    else if (on[0]) state = on[0] == 1 ? 3 : 6;
    else if (on[1]) state = on[1] == 1 ? 4 : 7;
    if (state == g_fighters[i].state || g_fighters[i].column < 0) continue;
    g_fighters[i].state = state;
    Invoke(ctx, base, TilePath(i) + ".SetState", {state});
  }
}

struct Cell {
  int column, row;
};
bool Filled(int column, int row) { return IsOld(column, row) || ExtraAt(column, row) >= 0; }

// One step of the cursor. Empty places are jumped over; up and down take the nearest tile of the next row.
Cell Step(const Cell from, uint32_t button) {
  Cell c = from;
  if (button == kLeft || button == kRight) {
    for (int i = 0; i < g_grid.columns; ++i) {
      c.column = (c.column + (button == kLeft ? g_grid.columns - 1 : 1)) % g_grid.columns;
      if (Filled(c.column, c.row)) return c;
    }
    return from;
  }
  for (int i = 0; i < g_grid.rows; ++i) {
    c.row = (c.row + (button == kUp ? g_grid.rows - 1 : 1)) % g_grid.rows;
    for (int d = 0; d < g_grid.columns; ++d)
      for (const int column : {from.column - d, from.column + d})
        if (column >= 0 && column < g_grid.columns && Filled(column, c.row)) return {column, c.row};
  }
  return from;
}

bool Pressed(PPCContext &ctx, uint8_t *base, uint32_t pad, uint32_t button) {
  Call call(ctx, base);
  return call(&__imp__sub_82628600, pad, button) != 0;
}

// The script's question "does this pad press this button" for a player who is choosing. Returns the answer to give.
bool Answer(PPCContext &ctx, uint8_t *base, int p, uint32_t pad, uint32_t button, bool answer) {
  const uint32_t me = g_players + p * kPlayerData, index = kExtraIndex + p * 4;
  const bool in_row = Load32(base, me + kInRow) != 0;
  if (button == kRB) {
    g_target[p] = -1;
    if (answer) return true;
    uint32_t step = 0;
    for (const uint32_t b : {kLeft, kRight, kUp, kDown})
      if (!step && Pressed(ctx, base, pad, b)) step = b;
    if (!step) return false;
    const uint32_t now = Load32(base, index);
    Cell from{int(Load32(base, me + kColumn)) + g_grid.left(), int(Load32(base, me + kRow)) + g_grid.top()};
    if (in_row) {
      if (now >= g_fighters.size()) return false;
      from = {g_fighters[now].column, g_fighters[now].row};
    }
    const Cell to = Step(from, step);
    const int extra = ExtraAt(to.column, to.row);
    if (in_row && extra >= 0) {
      if (extra != int(now)) g_target[p] = extra;
      return false;  // the script asks LEFT next, see below
    }
    if (extra >= 0) {
      Store32(base, index, uint32_t(extra));
      return true;  // into the extra row
    }
    if (!in_row) return false;  // between old tiles the script moves by itself
    Store32(base, me + kColumn, uint32_t(to.column - g_grid.left()));
    Store32(base, me + kRow, uint32_t(to.row - g_grid.top()));
    return true;  // out of the extra row
  }
  if (in_row && button == kLeft) return g_target[p] >= 0;
  if (in_row && button == kRight) return false;
  return answer;
}

// The script asked LEFT, got a yes and now wants the previous extra fighter: give it the one the cursor steps to.
bool Advance(PPCContext &ctx, uint8_t *base) {
  const uint32_t p = ctx.r3.u32;
  if (!g_active || p > 1 || g_target[p] < 0) return false;
  Store32(base, kExtraIndex + p * 4, uint32_t(g_target[p]));
  g_target[p] = -1;
  __imp__sub_82637610(ctx, base);
  return true;
}
}  // namespace

// ---- the list ----

// Development: more fighters than there are packs.
void MkvsdcSelectGrowList(PPCContext &ctx, uint8_t *base) {
  const uint32_t have = Load32(base, kExtraCount);
  for (uint32_t i = 0; have && i < 100 && int(Load32(base, kExtraCount)) < REXCVAR_GET(mkvsdc_select_grid_fake); ++i) {
    Call call(ctx, base);
    const uint32_t to = call(&__imp__sub_82575868, 8, kExtraList);
    if (!to) return;
    std::memcpy(base + to, base + Load32(base, kExtraList) + i % have * 8, 8);
  }
}

// The extra row's list is ready: called by mkvsdc_roster.cpp right after the script has set up the screen.
void MkvsdcSelectListReady(PPCContext &ctx, uint8_t *base) {
  if (g_active || !g_screen || g_fighters.empty() || !g_players) return;
  g_active = true;
  g_shown[0] = g_shown[1] = 0;
  g_target[0] = g_target[1] = -1;
  MakeTiles(ctx, base);
  std::string who;
  for (const Fighter &f : g_fighters)
    who += " " + f.name + "@" + std::to_string(f.column) + "," + std::to_string(f.row) + (f.mk ? "mk" : f.dc ? "dc" : "") + (f.locked ? "L" : "");
  REXLOG_INFO("select: {} extra tiles, grid {} x {}, size {:.2f}:{}", Extras(), g_grid.columns, g_grid.rows, g_grid.scale, who);
}

// The select screen is gone (a fight loads, or back to the menu): its movie and the script's data are not ours any more.
void MkvsdcSelectClosed() {
  if (g_active) REXLOG_INFO("select: closed");
  g_active = g_painted = g_leaving[0] = g_leaving[1] = false;
  g_screen = g_players = 0;
  std::memset(g_cleared, 0, sizeof g_cleared);
  MkvsdcCostumesScreenClosed();
}

// ---- the movie ----

// OpenMovie("ui_ps_vs"): the number of tiles decides how high the names stand, so the list is filled once before.
extern "C" REX_FUNC(sub_826DA198) {
  if (_stricmp(Text(base, ctx.r3.u32), "ui_ps_vs") == 0) {
    g_active = g_painted = g_leaving[0] = g_leaving[1] = false;
    g_fighters.clear();
    g_screen = 0;
    g_grid = Grid{};
    Call call(ctx, base);
    const bool online = call(&__imp__sub_826FB398, 0) != 0;
    MkvsdcCostumesScreenOpened(online);
    if (REXCVAR_GET(mkvsdc_select_grid)) {
      if (!online) {
        MkvsdcFillExtraList(ctx, base);
        ReadFighters(ctx, base);
        Place();
      }
    }
  }
  __imp__sub_826DA198(ctx, base);
}

// The movie's file. "vs_names" is placed at (0, 125.05): 13 bits each, in 1/20 pixel.
extern "C" REX_FUNC(sub_82786160) {
  const uint32_t data = ctx.r5.u32, size = ctx.r6.u32;
  const std::string name = Text(base, ctx.r4.u32);
  // ui_s_..: a whole screen (ui_s_mainmenu); ui_ps_.. and ui_c_.. (arenas, message boxes) belong to the select screen.
  if (name.rfind("ui_s_", 0) == 0) MkvsdcSelectClosed();
  if (REXCVAR_GET(mkvsdc_select_trace)) REXLOG_INFO("select: movie file {} at {:08X}, {} bytes", name, data, size);
  if (data > 0x10000 && size > 0x1000 && size < 0x100000 && name.find("ui_ps_vs") != std::string::npos) {
    g_narrow = name.find("ui_ps_vs_n") != std::string::npos;
    const double up = (g_grid.rows * g_grid.scale - kOldRows) * kMovies[g_narrow].step_y;
    static const uint8_t kName[] = "vs_names";
    uint8_t *const begin = base + data, *const end = begin + size;
    bool done = false;
    for (uint8_t *at = begin + 16; !done && (at = std::search(at, end, kName, kName + sizeof kName)) != end; ++at) {
      // matrix: no scale, no rotation, 13 bits a number, x = 0
      if (at[-5] != 0x1A || at[-4] != 0) continue;
      const uint32_t bits = (uint32_t(std::lround((125.05 - up) * 20)) & 0x1FFF) << 7;  // y behind x, 7 unused bits
      at[-3] = uint8_t(bits >> 16), at[-2] = uint8_t(bits >> 8), at[-1] = uint8_t(bits);
      done = true;
    }
    REXLOG_INFO("select: movie {} ({} bytes), names {:.0f} up{}", name, size, up, done ? "" : ": NOT FOUND");
  }
  __imp__sub_82786160(ctx, base);
}

extern "C" REX_FUNC(sub_826D9320) {
  const std::string method = Text(base, ctx.r4.u32);
  const uint32_t args = (ctx.r6.u32 + 7) & ~7u;
  if (REXCVAR_GET(mkvsdc_select_trace)) {
    std::string line = method;
    uint32_t a = args;
    for (const char *f = Text(base, ctx.r5.u32); *f; ++f)
      if (*f == '%') {
        line += " ";
        line += f[1] == 's' ? std::string(Text(base, Load32(base, a + 4))) : std::to_string(int(Load32(base, a + 4)));
        a += 8;
      }
    REXLOG_INFO("select: movie call {:08X} {} . {}", ctx.r3.u32, Load32(base, ctx.r3.u32 + 32) ? Text(base, Load32(base, ctx.r3.u32 + 28)) : "", line);
  }
  if (!g_active && method == "SetLanguage") g_screen = ctx.r3.u32;
  if (g_active && ctx.r3.u32 == g_screen) {
    if (method.rfind("ps.DLC_", 0) == 0) {  // the RB row's panel stays away
      const uint32_t p = Load32(base, args + 4), value = Load32(base, args + 12);
      if (p < 2 && method == "ps.DLC_SelectionEnable") g_shown[p] = value ? 1 : 0;
      if (p < 2 && method == "ps.DLC_SetState") g_shown[p] = int(value);
      ShowCursors(ctx, base);
      return;
    }
    if (!g_painted && method == "SetPlayerState") {
      PaintTiles(ctx, base);
      ShowCursors(ctx, base);
    }
  }
  __imp__sub_826D9320(ctx, base);
}

// ---- the cursor ----

// The script clears pselect_plyr_data (two blocks of 72 bytes, then one of another variable), then pselect_screen_data.
extern "C" REX_FUNC(sub_826B78D0) {
  const uint32_t args = Load32(base, Load32(base, kScriptMachine) + 64);
  const uint32_t block = Load32(base, args + 4), size = Load32(base, args + 12);
  if (size == kPlayerData) {
    g_cleared[0] = g_cleared[1], g_cleared[1] = g_cleared[2], g_cleared[2] = block;
  } else if (size == 188) {
    g_players = g_cleared[1] == g_cleared[0] + kPlayerData ? g_cleared[0] : 0;
    g_active = false;
  }
  __imp__sub_826B78D0(ctx, base);
}

// The fighters of the 2 x 10 old tiles.
constexpr const char *kOldTiles[kOldRows][kOldColumns] = {
    {"scorpion", "subzero", "sonya", "shangtsung", "kitana", "joker", "catwoman", "flash", "superman", "batman"},
    {"jax", "liukang", "raiden", "kano", "baraka", "wonderwoman", "deathstroke", "lexluthor", "shazam", "greenlantern"}};

// Costumes (mkvsdc_costumes.cpp): asked once a frame, with the fighter under the cursor of the player who is choosing.
void Costumes(PPCContext &ctx, uint8_t *base, uint32_t pad) {
  if (!g_players) return;
  for (int p = 0; p < 2; ++p) {
    const uint32_t me = g_players + p * kPlayerData;
    if (Load32(base, me + kPad) != pad || Load32(base, me + kState) != 1 || Load32(base, me + kRandom)) continue;
    std::string fighter;
    if (Load32(base, me + kInRow)) {
      Call call(ctx, base);
      const uint32_t name = call.Room(128);
      call(&__imp__sub_82637610, uint32_t(p), name, 127);
      fighter = Text(base, name);
      if (_strnicmp(fighter.c_str(), "char_", 5) == 0) fighter = fighter.substr(5);
    } else {
      const uint32_t row = Load32(base, me + kRow), column = Load32(base, me + kColumn);
      if (row < uint32_t(kOldRows) && column < uint32_t(kOldColumns)) fighter = kOldTiles[row][column];
    }
    MkvsdcCostumesTick(ctx, base, p, pad, fighter);
    return;
  }
}

extern "C" REX_FUNC(sub_826C8B78) {
  const uint32_t machine = Load32(base, kScriptMachine), args = Load32(base, machine + 64);
  const uint32_t pad = Load32(base, args + 4), button = Load32(base, args + 8);
  __imp__sub_826C8B78(ctx, base);
  if (button == kRB && pad > 0x10000) Costumes(ctx, base, pad);
  if (!g_active || !g_painted || pad < 0x10000) return;
  for (int p = 0; p < 2; ++p)
    if (g_leaving[p]) {  // the answer was no: back on the new tile
      g_leaving[p] = false;
      if (Load32(base, g_players + p * kPlayerData + kState) == 1) Store32(base, g_players + p * kPlayerData + kInRow, 1);
    }
  if (button != kRB && button != kLeft && button != kRight && button != kBack) return;
  for (int p = 0; p < 2; ++p) {
    const uint32_t me = g_players + p * kPlayerData;
    // In practice both players may have the same pad; only one of them is choosing.
    if (Load32(base, me + kPad) != pad || Load32(base, me + kState) != 1 || Load32(base, me + kRandom)) continue;
    if (button == kBack) {  // B on a new tile leaves the screen as on an old one, not just the extra row
      if (Load32(base, machine + 32) && Load32(base, me + kInRow)) Store32(base, me + kInRow, 0), g_leaving[p] = true;
      return;
    }
    Store32(base, machine + 32, Answer(ctx, base, p, pad, button, Load32(base, machine + 32) != 0) ? 1 : 0);
    return;
  }
}

// The hidden boss is no download fighter: the game does not load his pictures by itself.
extern "C" REX_FUNC(sub_82634ED0) {
  const std::string suffix = Text(base, ctx.r3.u32);
  const std::string package = "DarkKahn_" + suffix + (ctx.r4.u32 ? "_n" : "");
  if (REXCVAR_GET(mkvsdc_select_grid) && HasMod((package + ".xxx").c_str())) {
    Call call(ctx, base);
    call(&__imp__sub_82761CE8, 5, call.Put(package), uint32_t(-1));
    REXLOG_INFO("select: {} asked for", package);
  }
  __imp__sub_82634ED0(ctx, base);
}

// Random select is START while UP is held, on an old tile only: UP now leads to the new ones, so step off them first.
extern "C" REX_FUNC(sub_826C8B30) {
  const uint32_t machine = Load32(base, kScriptMachine), args = Load32(base, machine + 64);
  const uint32_t pad = Load32(base, args + 4), button = Load32(base, args + 8);
  __imp__sub_826C8B30(ctx, base);
  if (!g_active || !g_painted || pad < 0x10000 || button != kUp || !Load32(base, machine + 32)) return;
  for (int p = 0; p < 2; ++p) {
    const uint32_t me = g_players + p * kPlayerData;
    if (Load32(base, me + kPad) != pad || Load32(base, me + kState) != 1 || !Load32(base, me + kInRow)) continue;
    Store32(base, me + kInRow, 0);
    g_shown[p] = 0;
    ShowCursors(ctx, base);
    return;
  }
}

extern "C" REX_FUNC(sub_82635178) {
  if (!Advance(ctx, base)) __imp__sub_82635178(ctx, base);
}
extern "C" REX_FUNC(sub_826352A0) {
  if (!Advance(ctx, base)) __imp__sub_826352A0(ctx, base);
}

// This game: arcade endings of added fighters.
//
// The game's own endings are a picture, a text and a narration, drawn by show_ending in arcade.mko. A mod brings its
// fighter's ending as a movie: Movies/end_<fighter>.wmv in the mods folder, in the format of the disc's movies. Right
// before show_ending the script asks IsDLC("char_<fighter>") (after the ladder and in the endings menu). If there is such
// a movie, the steps of show_ending are replaced by "play it and wait", as utils.mko's mk_play_movie_and_wait does it;
// for every other fighter the original steps are put back.

#include <cstdint>
#include <cstring>
#include <filesystem>
#include <mutex>
#include <string>
#include <vector>

#include <rex/cvar.h>
#include <rex/logging.h>

#include "mkvsdc_mods.h"

REXCVAR_DEFINE_BOOL(mkvsdc_test_ladder_end, false, "mkvsdc", "The arcade ladder is over after one won match (development)");

namespace {
uint32_t Load32(const uint8_t *base, uint32_t a) {
  const uint8_t *p = base + a;
  return uint32_t(p[0]) << 24 | uint32_t(p[1]) << 16 | uint32_t(p[2]) << 8 | p[3];
}
void Store32(uint8_t *base, uint32_t a, uint32_t v) {
  const uint8_t b[4] = {uint8_t(v >> 24), uint8_t(v >> 16), uint8_t(v >> 8), uint8_t(v)};
  std::memcpy(base + a, b, 4);
}

std::mutex g_lock;
uint32_t g_show_ending = 0, g_size = 0;  // the steps of show_ending in guest memory
uint32_t g_script = 0, g_number = 0, g_data = 0;  // the script they are in, its number, its data
std::vector<uint8_t> g_original;         // as linked, once they have been replaced
bool g_replaced = false;

// Built-in functions (group << 16 | index) and the steps of the script machine.
constexpr uint32_t kStopSounds = 0x5C0600B3, kStopVoices = 0x5C0600E4, kEndLoadScreen = 0x5C0600FC, kSoundMix = 0x5C0600DF,
                   kOpenMovie = 0x5C060224, kMoviePlaying = 0x5C060227, kSleepTicks = 0xF6310001;
constexpr uint32_t kResultCell = 96;  // a cell of show_ending that only holds answers

// Before a script runs, the game replaces the number of every step and of every built-in function it calls by its address
// (sub_826AAD28 with sub_826AA6A0): group = high half, index = low half, 1-based; the steps are group 0.
constexpr uint32_t kGroups = 0x82F50FE8, kGroupCount = 0x820E048C;
uint32_t StepAddress(const uint8_t *base, uint32_t id) {
  const uint32_t groups = Load32(base, kGroupCount), index = (id & 0xFFFF) - 1;
  for (uint32_t i = 0; i < groups && i < 256; ++i) {
    const uint32_t group = Load32(base, kGroups + i * 4);
    if (Load32(base, group) >> 16 != id >> 16) continue;
    return index < Load32(base, group + 4) ? Load32(base, Load32(base, group + 8) + index * 4) : 0;
  }
  return 0;
}

// The game's list of loaded scripts (sub_826AB830 goes through it by name): first node at +4; a node: object +4, the object's
// number +8, next +12. An object that is gone has another number or none.
constexpr uint32_t kLoadedScripts = 0x83008CFC;
bool ScriptThere(const uint8_t *base) {
  uint32_t node = Load32(base, kLoadedScripts + 4);
  for (int i = 0; node > 0x10000 && i < 4096; ++i, node = Load32(base, node + 12))
    if (Load32(base, node + 4) == g_script && Load32(base, node + 8) == g_number)
      return Load32(base, g_script + 4) == g_number && Load32(base, g_script + 128) == g_data;
  return false;
}

class Steps {
 public:
  Steps(uint8_t *base, uint32_t at, uint32_t end) : base_(base), at_(at), end_(end) {}
  void Step(uint32_t table, uint32_t op, std::initializer_list<uint32_t> args) {
    Address(op), Word(table), Word(1u << 16 | uint32_t(args.size()));
    for (const uint32_t a : args) Word(a);
  }
  void Call(uint32_t function, std::initializer_list<uint32_t> args = {}) {
    Address(63), Word(21), Word(1u << 16 | uint32_t(args.size() + 1));
    Address(function);
    for (const uint32_t a : args) Word(a);
  }
  void Word(uint32_t v) {
    if (at_ + 4 <= end_) Store32(base_, at_, v);
    at_ += 4;
  }
  bool ok() const { return ok_ && at_ <= end_; }

 private:
  void Address(uint32_t id) {
    const uint32_t a = StepAddress(base_, id);
    if (!a) ok_ = false;
    Word(a);
  }
  bool ok_ = true;
  uint8_t *base_;
  uint32_t at_, end_;
};

bool WriteMovieSteps(uint8_t *base, const std::string &movie) {
  // The texts stand at the end of the function's space.
  uint32_t text = g_show_ending + g_size;
  auto put = [&](const std::string &s) {
    text = (text - uint32_t(s.size()) - 1) & ~3u;
    std::memcpy(base + text, s.c_str(), s.size() + 1);
    return text;
  };
  const uint32_t name = put(movie), quiet = put("CIN_PreRendered"), normal = put("Default");
  Steps s(base, g_show_ending, text);
  s.Call(kStopSounds);
  s.Call(kStopVoices);
  s.Call(kEndLoadScreen);
  s.Call(kSoundMix, {quiet, 0});
  s.Call(kOpenMovie, {name, 0});
  s.Call(kMoviePlaying);                 // 4 words
  s.Step(0, 5, {kResultCell});             // 4: keep the answer
  s.Step(1, 59, {9});                      // 4: no: behind the loop
  s.Call(kSleepTicks, {1});                // 5
  s.Step(1, 60, {uint32_t(-21)});          // 4: ask again
  s.Call(kSoundMix, {normal, 0x3F000000});
  s.Word(0);  // return
  return s.ok();
}
}  // namespace

// Before a script is linked: `script` is its object, `data` is the raw script (layout: see ConvertPrototypeScript in mkvsdc_roster.cpp).
void MkvsdcEndingsScriptLoaded(uint8_t *base, uint32_t script, uint32_t data, uint32_t size) {
  uint32_t h[12];
  for (uint32_t i = 0; i < 12; ++i) h[i] = Load32(base, data + i * 4);
  const uint32_t end = data + size;
  if (h[2] == 0 || h[2] > 64) return;  // arcade.mko is tiny
  uint32_t o = data + 0x30 + h[2] * 4;
  const uint32_t functions = o;
  for (uint32_t i = 0; i < h[2]; ++i) {
    if (o + 44 > end) return;
    o += 44 + Load32(base, o + 36) * 20;
  }
  const uint32_t externs = o + h[3] * 20 + h[4] * 4;
  const uint32_t strings = externs + h[4] * 24 + h[5] * 16 + h[7] * 8;
  const uint32_t code = strings + h[9] + h[10];
  if (code > end || h[9] == 0) return;
  auto text = [&](uint32_t offset) {
    return offset && offset < h[9] ? reinterpret_cast<const char *>(base + strings + offset - 1) : "";
  };
  uint32_t show = 0, show_size = 0, loop = 0, loop_size = 0;
  for (uint32_t i = 0, f = functions; i < h[2]; ++i) {
    const char *name = text(Load32(base, f));
    const uint32_t at = code + Load32(base, f + 8) * 4, bytes = Load32(base, f + 12);
    if (at < code || bytes > size || at + bytes > end) return;
    if (std::strcmp(name, "show_ending") == 0) show = at, show_size = bytes;
    if (std::strcmp(name, "p_arcade_loop") == 0) loop = at, loop_size = bytes;
    f += 44 + Load32(base, f + 36) * 20;
  }
  if (!show || !loop || show_size < 512) return;
  std::lock_guard<std::mutex> g(g_lock);
  g_show_ending = show, g_size = show_size, g_replaced = false, g_original.clear();
  g_script = script, g_number = Load32(base, script + 4), g_data = data;
  REXLOG_INFO("endings: show_ending found ({} bytes)", show_size);
  if (REXCVAR_GET(mkvsdc_test_ladder_end)) {
    // advance_ladder_position says whether the ladder is over; its "no" jump becomes a jump to the next step.
    for (uint32_t p = loop; p + 12 <= loop + loop_size;) {
      const uint32_t op = Load32(base, p);
      if (op == 0) { p += 4; continue; }
      const uint32_t args = Load32(base, p + 8) & 0xFFFF, next = p + 12 + args * 4;
      if (op == 62 && args >= 1) {
        const uint32_t row = (Load32(base, p + 12) & 0x7FFFFFFF) - 1;
        if (row < h[4] && std::strcmp(text(Load32(base, externs + row * 24)), "advance_ladder_position") == 0 &&
            Load32(base, next + 16) == 59) {
          Store32(base, next + 16 + 12, 0);
          REXLOG_INFO("endings: the ladder ends after one match (test)");
        }
      }
      p = next;
    }
  }
}

// IsDLC(package) was asked.
void MkvsdcEndingsAsked(uint8_t *base, const char *package) {
  if (_strnicmp(package, "char_", 5) != 0) return;
  std::lock_guard<std::mutex> g(g_lock);
  if (!g_show_ending) return;
  if (!ScriptThere(base)) {  // back in the main menu: its memory is no longer ours
    REXLOG_INFO("endings: arcade.mko is gone");
    g_show_ending = 0, g_replaced = false, g_original.clear();
    return;
  }
  if (Load32(base, g_show_ending) < 0x10000) return;  // not made ready to run yet: asked again later
  const std::filesystem::path root = MkvsdcModsRoot();
  std::error_code ec;
  const std::string movie = std::string("end_") + std::string(package + 5).substr(0, std::strcspn(package + 5, "~"));
  const bool there = !root.empty() && std::filesystem::is_regular_file(root / "Movies" / (movie + ".wmv"), ec);
  if (!there) {
    if (g_replaced) std::memcpy(base + g_show_ending, g_original.data(), g_original.size());
    g_replaced = false;
    return;
  }
  if (g_original.empty()) g_original.assign(base + g_show_ending, base + g_show_ending + g_size);
  g_replaced = WriteMovieSteps(base, movie);
  if (!g_replaced) std::memcpy(base + g_show_ending, g_original.data(), g_original.size());
}

// The game opens a movie by name, for the log.
void MkvsdcEndingsMovieOpened(const char *name) { REXLOG_INFO("endings: movie {}", name); }

// This game: a special move pressed while a blow is still ending counts with the directions as they were at the press.
//
// sub_82629480(record, before, directions, press tick, after) walks a player's list of directions backwards from the LATEST one. Asked
// late, once the fighter is free, the stick is back in the middle by then, that entry is no part of the move, and the move is lost:
// only its button is left and comes out as a plain blow. A later game of the series lets such an entry pass.
//
// Here: when the game's own answer is no, it is asked again as of the button press, without the entries made after it.
// Only for the added fighters: their scripts ask with after = 24 (late.longer in the converter), the original cast with 9.

#include "mkvsdc_pch.h"

namespace {
constexpr uint32_t kMark = 24;
constexpr uint32_t kLatest = 101, kList = 584, kEntries = 30, kEntry = 16, kTime = 4;
}  // namespace

REX_EXTERN(__imp__sub_82629480);
extern "C" REX_FUNC(sub_82629480) {
  const uint32_t record = ctx.r3.u32, press = ctx.r6.u32;
  const bool added = ctx.r7.u32 == kMark && record && REX_LOAD_U8(record + kLatest) < kEntries;
  const PPCContext before = ctx;
  __imp__sub_82629480(ctx, base);
  if (!added || ctx.r3.u32) return;

  const uint32_t latest = REX_LOAD_U8(record + kLatest);
  uint32_t at = latest;
  for (uint32_t n = 1; n < kEntries && REX_LOAD_U32(record + kList + at * kEntry + kTime) > press; ++n) {
    at = at ? at - 1 : kEntries - 1;
    if (REX_LOAD_U32(record + kList + at * kEntry + kTime) > press) continue;
    ctx = before;
    REX_STORE_U8(record + kLatest, uint8_t(at));
    __imp__sub_82629480(ctx, base);
    REX_STORE_U8(record + kLatest, uint8_t(latest));
  }
}

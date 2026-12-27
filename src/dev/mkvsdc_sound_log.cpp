// Development only (--mkvsdc_sound_log=true): logs the first bytes of every piece of a recording that the sound decoder is given,
// so a test can tell which recordings the game really plays, muted or not (MKvsDC-skins/sound-fix-2026-12-25/played.py names them).
#include "mkvsdc_pch.h"

#include <cstdio>
#include <string>

#include <rex/cvar.h>
#include <rex/logging.h>

REXCVAR_DEFINE_BOOL(mkvsdc_sound_log, false, "mkvsdc", "Log what the sound decoder is given (development)");

// (file, buffer, 1, bytes, ...): FMOD's read; its XMA decoder (sub_82A0D168) fills its two 2 KB buffers with it.
REX_EXTERN(__imp__sub_829F1380);
extern "C" REX_FUNC(sub_829F1380) {
  const uint32_t from = uint32_t(ctx.lr), file = ctx.r3.u32, to = ctx.r4.u32;
  __imp__sub_829F1380(ctx, base);
  if ((from != 0x82A0D254 && from != 0x82A0D350) || !REXCVAR_GET(mkvsdc_sound_log)) return;
  std::string s;
  char b[4];
  for (int i = 0; i < 32; ++i) {
    std::snprintf(b, sizeof b, "%02x", base[to + i]);
    s += b;
  }
  REXLOG_INFO("sound piece: {:08X} {}", file, s);
}

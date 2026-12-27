// This game: no fixed limit on the memory of the sound library (FMOD).
//
// The game gives FMOD a limit when it starts (sub_826192B0 -> sub_829DFF18 = FMOD::Memory_Initialize). The disc's own fighters stay
// below it; an added fighter with many recordings, together with the music of some arenas, does not. FMOD's resize (sub_829E75E0)
// has a bug there: over the limit it skips the resize, but hands back the old block as if all were well. The music stream then read
// 32 KB into its first 2 KB buffer and wrote over whatever lay behind it (2026-12-25: Aquaman on Island crashed in most tries,
// each time somewhere else). Without a limit (0, FMOD's own default) that path is never taken, and memory that is really
// used up is reported as an error, which FMOD's callers handle.

#include "mkvsdc_pch.h"

#include <rex/cvar.h>
#include <rex/logging.h>

REXCVAR_DEFINE_BOOL(mkvsdc_sound_memory_limit, false, "mkvsdc",
                    "Keep the game's fixed limit on sound memory, as on the console (tests only: added fighters can crash with it)");

// FMOD::Memory_Initialize(pool, bytes, alloc, resize, free): with callbacks and no pool, bytes is the limit, 0 = none.
REX_EXTERN(__imp__sub_829DFF18);
extern "C" REX_FUNC(sub_829DFF18) {
  if (!ctx.r3.u32 && ctx.r4.s32 > 0 && ctx.r5.u32) {
    const bool keep = REXCVAR_GET(mkvsdc_sound_memory_limit);
    REXLOG_INFO("[audio] the game's limit on sound memory: {} KB{}", ctx.r4.u32 / 1024, keep ? "" : ", not used");
    if (!keep) ctx.r4.u64 = 0;
  }
  __imp__sub_829DFF18(ctx, base);
}

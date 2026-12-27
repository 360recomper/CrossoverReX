// The game's wait for the graphics chip sleeps instead of spinning.
//
// Once a frame Swap (sub_827F81D0) waits until the previous frame is through, which is the wait for the next 60 Hz tick. The console
// had a core to spare for that: sub_827F6A30 asks sub_827E1D80 "still waiting?" in a tight loop. Here it kept one core of the PC busy
// per running game (2026-12-24: 0.95 of the 1.36 cores a fight took, more than half of it in this loop).
//
// The hook sits inside the game's loop, behind its own question, so the order of its steps, its fence test and its hang check stay
// (UFC's NR-P6d: a sleep in front of the wait hung every Swap). A wait shorter than kSpinUs is not touched.

#include "mkvsdc_pch.h"

#include <windows.h>

#include <rex/cvar.h>
#include <rex/hook.h>

REXCVAR_DEFINE_INT32(mkvsdc_fence_sleep_us, 250, "mkvsdc",
                     "The game's wait for the graphics chip sleeps this many microseconds between two looks "
                     "instead of keeping a CPU core busy; 0 = spin as on the console");

namespace {
constexpr int64_t kSpinUs = 50;
thread_local int64_t t_wait_start = 0;

int64_t NowUs() {
  static const int64_t freq = [] { LARGE_INTEGER f; QueryPerformanceFrequency(&f); return int64_t(f.QuadPart); }();
  LARGE_INTEGER now;
  QueryPerformanceCounter(&now);
  return int64_t(now.QuadPart) * 1000000 / freq;
}

void SleepUs(int32_t us) {
  thread_local HANDLE timer =
      CreateWaitableTimerExW(nullptr, nullptr, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
  LARGE_INTEGER due;
  due.QuadPart = -int64_t(us) * 10;  // relative, 100 ns units
  if (timer && SetWaitableTimer(timer, &due, 0, nullptr, nullptr, FALSE))
    WaitForSingleObject(timer, INFINITE);
  else
    Sleep(1);
}
}  // namespace

// (wait, device, reason): the start of a wait.
REX_EXTERN(__imp__sub_827E1C70);
extern "C" REX_FUNC(sub_827E1C70) {
  __imp__sub_827E1C70(ctx, base);
  t_wait_start = NowUs();
}

// (wait): one look; not 0 = keep waiting.
REX_EXTERN(__imp__sub_827E1D80);
extern "C" REX_FUNC(sub_827E1D80) {
  __imp__sub_827E1D80(ctx, base);
  const int32_t us = REXCVAR_GET(mkvsdc_fence_sleep_us);
  if (us > 0 && ctx.r3.u32 != 0 && NowUs() - t_wait_start > kSpinUs)
    SleepUs(us);
}

// This game: guard for the rare crash two to five seconds after start (read of 0 in the SDK's AudioSystem::SubmitFrame;
// shots/n1, hql8, jctw2, klst1).
//
// While it starts, the game closes its sound stream on one thread while the sound worker is still inside that stream's callback.
// The callback then hands over its finished frame for a stream that is gone. On the console the kernel turned that away; the SDK
// uses the stream's driver without looking (in all three crash dumps the client table was empty).
//
// The stream object keeps its handle at +24 (0x4155nnnn, 0 = closed). Opening and closing happen here under the SDK's global lock,
// together with the write of that handle, and a frame is handed over under the same lock, only when the handle is set. So a set
// handle always means a live stream. The SDK takes this lock for each of these calls anyway: no new lock order.
//
// The other half (2026-12-25, about 1 start in 500 froze): on the console closing also waits until a callback that still runs is
// through. The engine relies on it: its callback marks itself busy (engine+300), wakes the mixer thread and waits for it. Closing
// wakes the same thread once more, to end it, and then waits for its end. With a callback still busy the thread took that call for
// one more frame of work, or both calls became one (the event holds one), and never ended: the main thread waited for ever
// (shots/ewth3, rvb4, rviy1). So closing waits for the callback here too, and no callback starts on a closed stream.

#include "mkvsdc_pch.h"

#include <windows.h>

#include <atomic>
#include <chrono>
#include <condition_variable>
#include <mutex>

#include <rex/cvar.h>
#include <rex/logging.h>
#include <rex/thread/mutex.h>

REXCVAR_DEFINE_BOOL(mkvsdc_audio_close_waits, true, "mkvsdc",
                    "Closing the sound stream waits for a sound callback that still runs, as on the console (off: tests only)");
REXCVAR_DEFINE_INT32(mkvsdc_audio_slow_callback_ms, 0, "mkvsdc",
                     "Tests only: every sound callback takes this much longer, so that closing the stream meets one");

namespace {
constexpr uint32_t kHandle = 24;
constexpr auto kLongestWait = std::chrono::seconds(2);  // a callback takes a few ms; never hang here instead

std::mutex g_gate;  // taken before the SDK's global lock, never while holding it
std::condition_variable g_idle;
bool g_open = false;     // a stream is open
DWORD g_callback = 0;    // the thread inside the callback, 0 = none

// Closes and opens (the game's own function) with no callback under way.
template <typename Fn>
void Change(uint8_t* base, uint32_t stream, bool gone, Fn&& body) {
  std::unique_lock gate(g_gate);
  if (REXCVAR_GET(mkvsdc_audio_close_waits) && g_callback && g_callback != GetCurrentThreadId()) {
    const bool idle = g_idle.wait_for(gate, kLongestWait, [] { return g_callback == 0; });
    static std::atomic<bool> told{false};
    if (!idle || !told.exchange(true))
      REXLOG_INFO("[audio] closing the sound stream waited for its callback{}", idle ? "" : ": it did not end in 2 s");
  }
  auto lock = rex::thread::global_critical_region::AcquireDirect();
  body();
  g_open = !gone && REX_LOAD_U32(stream + kHandle) != 0;
}
}  // namespace

// What the SDK's sound worker calls for every frame: (argument), the engine's callback behind it (sub_828D8C60).
REX_EXTERN(__imp__sub_828E1C38);
extern "C" REX_FUNC(sub_828E1C38) {
  {
    std::lock_guard gate(g_gate);
    if (!g_open && REXCVAR_GET(mkvsdc_audio_close_waits)) {
      ctx.r3.u64 = 0;
      return;
    }
    g_callback = GetCurrentThreadId();
  }
  __imp__sub_828E1C38(ctx, base);
  {
    std::lock_guard gate(g_gate);
    g_callback = 0;
  }
  g_idle.notify_all();
}

void MkvsdcMixNameCall(uint8_t *base, uint32_t samples);  // src/mkvsdc_name_call.cpp
REX_EXTERN(sub_828E1808);  // finishes the frame: (work, out)
REX_EXTERN(__imp__XAudioSubmitRenderDriverFrame);

// (stream, callback): closes the open stream, then opens a new one when callback is not 0.
REX_EXTERN(__imp__sub_828DF908);
extern "C" REX_FUNC(sub_828DF908) {
  Change(base, ctx.r3.u32, false, [&] { __imp__sub_828DF908(ctx, base); });
}

// The stream's destructor.
REX_EXTERN(__imp__sub_828DFA30);
extern "C" REX_FUNC(sub_828DFA30) {
  Change(base, ctx.r3.u32, true, [&] { __imp__sub_828DFA30(ctx, base); });
}

// (stream, work): the end of the callback. The game's own steps; only the last one has a condition now.
extern "C" REX_FUNC(sub_828DFAF0) {
  const uint32_t stream = ctx.r3.u32, sp = ctx.r1.u32, frame = sp - 112 + 80;
  const uint64_t lr = ctx.lr;
  REX_STORE_U32(sp - 8, uint32_t(lr));
  REX_STORE_U32(sp - 112, sp);
  ctx.r1.u32 = sp - 112;

  ctx.r3.u64 = ctx.r4.u64;
  ctx.r4.u64 = frame;
  ctx.lr = 0x828DFB10;
  sub_828E1808(ctx, base);
  if (ctx.r3.s32 >= 0) {
    ctx.r3.u64 = stream;
    ctx.r4.u64 = frame;
    ctx.ctr.u64 = REX_LOAD_U32(REX_LOAD_U32(stream) + 32);
    ctx.lr = 0x828DFB30;
    REX_CALL_INDIRECT_FUNC(ctx.ctr.u32);
    if (const int32_t slow = REXCVAR_GET(mkvsdc_audio_slow_callback_ms); slow > 0) Sleep(slow);
    auto lock = rex::thread::global_critical_region::AcquireDirect();
    const uint32_t handle = REX_LOAD_U32(stream + kHandle);
    const bool open = (handle >> 16) == 0x4155;
    if (open) {
      MkvsdcMixNameCall(base, REX_LOAD_U32(frame + 8));
      ctx.r4.u64 = REX_LOAD_U32(frame + 8);
      ctx.r3.u64 = handle;
      ctx.lr = 0x828DFB3C;
      __imp__XAudioSubmitRenderDriverFrame(ctx, base);
    } else {
      static std::atomic<bool> told{false};
      if (!told.exchange(true)) REXLOG_INFO("[audio] a frame for a closed sound stream was skipped (would have crashed)");
      ctx.r3.u64 = 0;
    }
  }
  ctx.r1.u32 = sp;
  ctx.lr = lr;
}

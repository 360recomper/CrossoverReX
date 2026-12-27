// mkvsdc - ReXGlue recompiled project
//
// App hooks, bootstrapped from the EA Sports MMA recomp.
// This game is a single default.xex (Unreal Engine 3), so the native renderer (src/reblue, src/native) is
// compiled into this exe, as in UFC 3: the app calls the bridge functions (src/native/mkvsdc_bridge.cpp)
// directly instead of EA MMA's LoadLibrary/GetProcAddress of the game DLL.

#pragma once

#include <rex/cvar.h>
#include <rex/filesystem.h>
#include <rex/logging.h>
#include <rex/logging/api.h>
#include <rex/rex_app.h>
#include <rex/system/gpu_plugin.h>
#include <rex/system/kernel_state.h>

#include <windows.h>

#include <filesystem>
#include <string>

#include "mkvsdc_renderer_fail.h"
#if defined(MKVSDC_NATIVE_HOOKS)
#include <rex/ui/immediate_drawer.h>
#include <rex/ui/imgui_drawer.h>
#include <rex/ui/windowed_app_context.h>

#include "mkvsdc_overlay_host.h"
#include "mkvsdc_settings_menu.h"

namespace rex::ui {
class Window;
}
// src/native/mkvsdc_bridge.cpp (same exe).
extern "C" {
void MkvsdcNativeEnable(bool on);
void MkvsdcNativeInstallCrashTrace(const char* dir);
bool MkvsdcNativeCreateDevice(rex::ui::Window* window);
void MkvsdcNativeRequestResize();
rex::ui::ImmediateDrawer* MkvsdcNativeCreateOverlayDrawer();
void MkvsdcNativeSetOverlayHost(MkvsdcOverlayHost* host);
}
#endif

// Defaults applied unless the same cvar is on the command line (as EA MMA's eamma_defaults).
namespace mkvsdc_defaults {
inline bool OnCommandLine(const char* name) {
  std::wstring cmd = GetCommandLineW();
  std::wstring key = L"--";
  for (const char* c = name; *c; ++c) key += static_cast<wchar_t>(*c);
  return cmd.find(key + L"=") != std::wstring::npos || cmd.find(key + L" ") != std::wstring::npos;
}
inline void Apply() {
  static const std::pair<const char*, const char*> kDefaults[] = {
      {"gpu_backend", "d3d12"},
  };
  for (const auto& [name, value] : kDefaults) {
    if (OnCommandLine(name)) continue;
    if (!rex::cvar::SetFlagByName(name, value)) {
      REXLOG_DEBUG("mkvsdc: {} not registered yet", name);
    } else {
      REXLOG_DEBUG("mkvsdc: {} = {}", name, value);
    }
  }
}
}  // namespace mkvsdc_defaults

// gpu_backend is defined by the SDK copy (FNC Reborn's rex_app.cpp).
REXCVAR_DECLARE(std::string, gpu_backend);
REXCVAR_DEFINE_BOOL(mkvsdc_invalid_fetch, false, "mkvsdc",
                    "Set gpu_allow_invalid_fetch_constants (sample textures whose fetch constant is typed invalid)");

// Native renderer switch (EA MMA's NATIVE-PLAN.md). Read once in LatchRenderer; nothing switches later.
// Default native when compiled in (user 2026-11-30: native first); emulated stays as the reference.
#if defined(MKVSDC_NATIVE_HOOKS)
#define MKVSDC_RENDERER_DEFAULT "native"
#else
#define MKVSDC_RENDERER_DEFAULT "emulated"
#endif
REXCVAR_DEFINE_STRING(mkvsdc_renderer, MKVSDC_RENDERER_DEFAULT, "mkvsdc",
                      "Renderer: native (plume D3D12, needs shader_cache.bin) or emulated (Xenos GPU emulation)");
REXCVAR_DEFINE_BOOL(mkvsdc_native_fail_report, true, "mkvsdc",
                    "Native renderer: when it can't start (no shader cache, no Direct3D 12 device), write "
                    "native-error.txt beside the exe, tell the player and exit with code 3 (device) or 4 (shader cache)");

class MkvsdcApp : public rex::ReXApp {
 public:
  using rex::ReXApp::ReXApp;

  static std::unique_ptr<rex::ui::WindowedApp> Create(rex::ui::WindowedAppContext& ctx) {
    return std::unique_ptr<MkvsdcApp>(new MkvsdcApp(ctx, "mkvsdc", PPCImageConfig));
  }

  void OnConfigurePaths(rex::PathConfig& paths) override {
    // SDK v0.10 doesn't default the game mount: use assets\ next to the exe
    // unless --game_data_root was given.
    if (paths.game_data_root.empty()) {
      auto assets_dir = rex::filesystem::GetExecutableFolder() / "assets";
      if (std::filesystem::is_directory(assets_dir)) paths.game_data_root = assets_dir;
    }
    // Title update 1: the TU code reads its own Coalesced.* (and SystemArt.xxx) from update:\. Without
    // that mount every localized string shows the engine's "BUG ME" fallback (NOTES.md). Default:
    // update\ beside the game data root, else beside the exe, unless --update_data_root was given.
    if (paths.update_data_root.empty()) {
      if (!paths.game_data_root.empty() && !paths.game_data_root.has_filename())  // ends in a slash
        paths.game_data_root = paths.game_data_root.parent_path();
      for (const auto& dir : {paths.game_data_root.parent_path() / "update",
                              rex::filesystem::GetExecutableFolder() / "update"}) {
        std::error_code ec;
        if (!paths.game_data_root.empty() && std::filesystem::is_directory(dir, ec)) {
          paths.update_data_root = dir;
          break;
        }
      }
    }
    if (paths.update_data_root.empty()) REXLOG_WARN("mkvsdc: no update\\ folder; menu text will read BUG ME");
  }

  static bool LatchRenderer() {
    const std::string& renderer = REXCVAR_GET(mkvsdc_renderer);
    if (renderer == "native") {
#if defined(MKVSDC_NATIVE_HOOKS)
      REXLOG_INFO("native: renderer on (plume D3D12)");
      return true;
#else
      REXLOG_WARN("native: this build has no native renderer, using the emulated renderer");
#endif
    } else if (renderer != "emulated") {
      REXLOG_WARN("mkvsdc_renderer '{}' unknown, using the emulated renderer", renderer);
    }
    return false;
  }

  void OnPreSetup(rex::RuntimeConfig& config) override {
    native_ = LatchRenderer();
#if defined(MKVSDC_NATIVE_HOOKS)
    if (native_ && REXCVAR_GET(mkvsdc_native_fail_report)) {
      // No shader cache (mkvsdc_shader_cache, relative = beside the exe): native would draw nothing.
      std::filesystem::path cache = rex::to_path(rex::cvar::GetFlagByName("mkvsdc_shader_cache"));
      if (cache.empty()) cache = "shader_cache.bin";
      if (cache.is_relative()) cache = rex::filesystem::GetExecutableFolder() / cache;
      std::error_code ec;
      if (!std::filesystem::is_regular_file(cache, ec)) {
        mkvsdc_renderer_fail::Fail(mkvsdc_renderer_fail::kCacheMissing,
                                   "the shader cache is missing (" + rex::path_to_utf8(cache) + ")");
      }
    }
    if (native_) {
      MkvsdcNativeEnable(true);
      // The Xenos plugin's null backend keeps the game's D3D command stream moving (fences,
      // interrupts, vblank) without drawing; the hooks draw through plume.
      if (!config.graphics) {
        config.graphics = rex::system::LoadGpuPlugin("xenos", "null");
        config.gpu_plugin = "xenos";
        REXLOG_INFO("native: guest GPU {}", config.graphics ? "null (sync only)" : "MISSING");
      }
      return;
    }
#endif
    mkvsdc_defaults::Apply();
    // Xenos GPU emulation is a runtime-loaded plugin in v0.10; without it there is no GPU.
    if (!config.graphics) {
      config.graphics = rex::system::LoadGpuPlugin("xenos", REXCVAR_GET(gpu_backend));
      if (!config.graphics) config.gpu_plugin = "xenos";
    }
    mkvsdc_defaults::Apply();  // again: the GPU settings exist only once the plugin is loaded
    if (REXCVAR_GET(mkvsdc_invalid_fetch) &&
        !rex::cvar::SetFlagByName("gpu_allow_invalid_fetch_constants", "true")) {
      REXLOG_WARN("could not enable gpu_allow_invalid_fetch_constants");
    }
  }
#if defined(MKVSDC_NATIVE_HOOKS)
  static constexpr int kNativeDeviceFailedExitCode = mkvsdc_renderer_fail::kDeviceFailed;

  void OnPreLaunchModule() override {
    if (!native_) return;
    std::filesystem::path dir = rex::filesystem::GetExecutableFolder();
    const std::string log_file = rex::cvar::GetFlagByName("log_file");
    if (!log_file.empty() && !rex::to_path(log_file).parent_path().empty())
      dir = rex::to_path(log_file).parent_path();
    MkvsdcNativeInstallCrashTrace(rex::path_to_utf8(dir).c_str());
    REXLOG_INFO("native: crash and hang traces go to {}", rex::path_to_utf8(dir));
    if (!MkvsdcNativeCreateDevice(window())) {
      if (REXCVAR_GET(mkvsdc_native_fail_report)) {
        mkvsdc_renderer_fail::Fail(mkvsdc_renderer_fail::kDeviceFailed, "Direct3D 12 device creation failed");
      }
      REXLOG_ERROR("native: host device creation failed");
      rex::FlushLogging();
      std::_Exit(kNativeDeviceFailedExitCode);
    }
    // ImGui overlays (F3 stats, F4 settings menu) on top of the native picture.
    MkvsdcNativeSetOverlayHost(&overlay_host_);
  }

  std::unique_ptr<rex::ui::ImmediateDrawer> OnCreateImmediateDrawer() override {
    if (!native_) return nullptr;
    return std::unique_ptr<rex::ui::ImmediateDrawer>(MkvsdcNativeCreateOverlayDrawer());
  }

  // F4 / pad Back + Start: our settings menu instead of the SDK's, whose SaveConfig rewrites mkvsdc.toml
  // (src/mkvsdc_settings_menu.cpp, ported from UFC / EA MMA). Runs after the SDK set its bind and pad hook.
  void OnPostSetup() override {
    if (native_) mkvsdc_settings_menu::Install(window());
  }
  void OnConfigureFonts(ImFontAtlas* atlas) override { mkvsdc_settings_menu::ConfigureFonts(atlas); }

  void OnShutdown() override {
    if (native_) MkvsdcNativeSetOverlayHost(nullptr);
  }

  void OnWindowPixelSizeChanged(uint32_t w, uint32_t h) override {
    if (!native_) {
      rex::ReXApp::OnWindowPixelSizeChanged(w, h);
      return;
    }
    MkvsdcNativeRequestResize();
  }
#endif

 private:
  bool native_ = false;
#if defined(MKVSDC_NATIVE_HOOKS)
  struct OverlayHost final : MkvsdcOverlayHost {
    explicit OverlayHost(MkvsdcApp* a) : app(a) {}
    MkvsdcApp* app;
    bool HasDialogs() override { return app->imgui_drawer() && app->imgui_drawer()->HasDialogs(); }
    void Draw(rex::ui::UIDrawContext& ctx) override {
      if (auto* d = app->imgui_drawer()) d->Draw(ctx);
    }
    void CallInUIThreadSynchronous(std::function<void()> fn) override {
      app->app_context().CallInUIThreadSynchronous(std::move(fn));
    }
    void CallInUIThread(std::function<void()> fn) override { app->app_context().CallInUIThread(std::move(fn)); }
  };
  OverlayHost overlay_host_{this};
#endif
};

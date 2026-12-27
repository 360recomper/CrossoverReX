// The mods folder (mods_root) for our own hooks; empty when there is none or mods are switched off (mods_enabled, F4 menu).
// The SDK then leaves the folder out, but mods_root keeps its value.
#pragma once

#include <filesystem>

#include <rex/cvar.h>
#include <rex/filesystem.h>

inline std::filesystem::path MkvsdcModsRoot() {
  if (rex::cvar::GetFlagByName("mods_enabled") == "false") return {};
  return rex::to_path(rex::cvar::GetFlagByName("mods_root"));
}

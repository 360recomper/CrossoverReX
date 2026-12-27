// Native renderer switch (FINDINGS-native-renderer.md, NR-4 plan > "How the switch works").
//
// mkvsdc_renderer (emulated | native) is read once in Ufc3App::OnPreSetup and latched here. Every
// native hook starts with `if (!g_mkvsdc_native) return;`, so with the default (emulated) the game
// runs exactly as on main. Nothing switches renderers after startup.

#pragma once

inline bool g_mkvsdc_native = false;

// EA MMA (EN-5): registers the game loaded from memory since the last draw go into the device's
// constant block (native/mkvsdc_constant_loads.cpp). Called by every native draw.
void MkvsdcApplyConstantLoads(unsigned int device_guest);

// Guest address each of a stage's (0 VS, 1 PS) 256 float registers was last loaded from by
// GpuLoadShaderConstantF4Pointer (0 = another source); *generation changes when any entry does.
// The upload uses it to refresh pointer-loaded registers at frame end (mkvsdc_native_constant_late_fix).
const unsigned int *MkvsdcConstantSources(int stage, unsigned int *generation);
bool MkvsdcConstantSourceStillValid(int stage, unsigned int reg, const unsigned char *device_bytes);

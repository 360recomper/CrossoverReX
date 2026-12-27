// This game (Unreal Engine 3): material shaders are built in place, not with D3DDevice_Create*Shader.
//
// UE3's XeD3D RHI creates a vertex shader in sub_825F8440(this, container) and a pixel shader in
// sub_825F86D8(this, container): it splits the XDK shader container (header, constant table,
// microcode; what XenosRecomp reads and the shader cache is keyed by) with sub_827EBF20, builds the
// D3D shader object (sub_827EDB10 / sub_827ED9C8), copies the microcode into its own physical block,
// registers it (sub_827EC168 / sub_827EBF70) and stores the object at this+8 (FINDINGS-d3d-map.md
// section 6). The CreateShader hooks only ever see the splash and movie shaders, so pair each UE3
// object with its container here, the same way they do (SvrOnShaderCreated -> SvrLookupShader at
// SetVertexShader / SetPixelShader).

#include <rex/ppc/func.h>

#include "core/memory_helpers.h"
#include "ufc_hook.h"
#include "ufc_resources.h"

namespace {
void Ue3ShaderCreated(PPCContext &args, u32 rhi_shader, bool pixel) {
  if (!rhi_shader)
    return;
  const u32 container = args.r4.u32;
  const u32 d3d_shader = *bd::mem::at<be_u32>(rhi_shader + 8);
  bd::gpu::SvrOnShaderCreated(d3d_shader, container, pixel);
}
void Ue3VertexShaderCreated(PPCContext &args, u32 rhi_shader, u8 *) { Ue3ShaderCreated(args, rhi_shader, false); }
void Ue3PixelShaderCreated(PPCContext &args, u32 rhi_shader, u8 *) { Ue3ShaderCreated(args, rhi_shader, true); }
}  // namespace

SVR_HOOK_RESULT(sub_825F8440, Ue3VertexShaderCreated);
SVR_HOOK_RESULT(sub_825F86D8, Ue3PixelShaderCreated);

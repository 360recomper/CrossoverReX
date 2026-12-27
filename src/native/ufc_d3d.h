// This game's XDK D3DDevice layout (namespace kept as ufc3::d3d so the copied UFC
// code reads it). XDK 2.0.7645: device 0x5E00 bytes (Direct3D_CreateDevice sub_827E26D8 li r3,24064).
// Below +0x2AC0 = EA MMA/UFC; 0x2EE8..0x3480 = EA - 0xB0; 0x35A0.. = EA - 0xD4. Offsets from the game's own
// stores (FINDINGS-d3d-map.md section 3). Not checked at run time yet.

#pragma once

#include <cstdint>

namespace ufc3::d3d {

constexpr uint32_t kDeviceSize = 0x5E00;

// Dirty masks and the ring (KickOff / MakeSpace sub_8831AD40).
constexpr uint32_t kDirtyMasks = 0x000;         // be_u64[5]
constexpr uint32_t kRing = 0x030;               // write pointer; BeginCommandBuffer resets it to 4
constexpr uint32_t kRingLimit = 0x034;
constexpr uint32_t kRingGuarantee = 0x038;

// Constants block: same as SvR 2010.
constexpr uint32_t kFetchConstants = 0x480;     // SetTexture sub_88305D10: (sampler + 48) * 24
constexpr uint32_t kVsFloatConstants = 0x780;   // SetVertexShaderConstantF sub_88310AB0
constexpr uint32_t kPsFloatConstants = 0x1780;  // SetPixelShaderConstantF sub_88310B88
constexpr uint32_t kVsBoolConstants = 0x2780;   // sub_88310C60
constexpr uint32_t kPsBoolConstants = 0x2790;   // sub_88310CC0
constexpr uint32_t kRbDepthControl = 0x2934;    // register shadow (SvR RB_BLENDCONTROL0 at +0x2938)
constexpr uint32_t kPaScWindowScissor = 0x28C4; // UFC: SetScissorRect writes +0x28C4/+0x28C8 (not checked in EA)

// Past +0x2AC0: this game's offsets (EA MMA function names in the comments; this game's addresses in ufc_d3d_names.h).
constexpr uint32_t kStateFlags = 0x2ABC;        // byte (10940): SetRT, BeginCB, RunCB, BeginZPass
constexpr uint32_t kVertexDeclaration = 0x2E2C; // SetVertexDeclaration sub_88311580 (UFC +0x2F58)
constexpr uint32_t kIndexBuffer = 0x3094;       // SetIndices sub_8830C018 (UFC +0x318C)
constexpr uint32_t kRenderTarget0 = 0x3098;     // SetRenderTarget sub_8830C0E8: (idx + 3154) * 4, 4 slots
constexpr uint32_t kDepthStencil = 0x30A8;      // SetDepthStencilSurface sub_8830C438 (UFC +0x31A0)
constexpr uint32_t kStreamSource = 0x30AC;      // SetStreamSource sub_8830BE70: (3159 + s) * 4, 16 streams
constexpr uint32_t kStreamStrideDiv4 = 0x30F0;  // u8 per stream; BeginVertices writes stream 0's
constexpr uint32_t kTexture = 0x3100;           // SetTexture sub_88305D10: (3180 + s) * 4
constexpr uint32_t kViewport = 0x3168;          // SetViewport -> sub_88309718 (6 floats to +0x322C)
constexpr uint32_t kViewportFlags = 0x3180;
constexpr uint32_t kScissorRect = 0x3184;       // SetScissorRect sub_8830BC80
constexpr uint32_t kPixelShader = 0x3194;       // SetPixelShader sub_88310F48
constexpr uint32_t kVertexShader = 0x3198;      // SetVertexShader sub_88311328
constexpr uint32_t kTileCount = 0x31CC;         // BeginTiling sub_88306170: stw r5 (count), rects follow
constexpr uint32_t kZPassActive = 0x31B0;       // BeginZPass sub_883069C0: stw at 12896 (low confidence)
constexpr uint32_t kSavedRingEnd = 0x3484;      // EndVertices sub_8830E548: ring = saved end
constexpr uint32_t kRecordingCommandBuffer = 0x34CC;  // BeginCommandBuffer sub_8831CEB0: stw cb,13728
constexpr uint32_t kPresentParams = 0x3548;     // Swap sub_8831C250
// SetShaderGPRAllocation sub_88311740 emits INDIRECT_BUFFERs {size dwords, physical address}
// (UFC NR-6b; same code shape in EA MMA):
constexpr uint32_t kGprBaseIb = 0x35D8;         // GPR buffer builder sub_883103F0
constexpr uint32_t kGprTableIb = 0x35E0;        // + vs_gprs * 8 (SetShaderGPRAllocation reads 14004)
constexpr uint32_t kGprFlushIb = 0x39E0;        // 24 x DRAW_INDX_2 point list (pipe flush), built by sub_883103F0
constexpr uint32_t kFrontBuffer = 0x39EC;       // late init sub_883258F8, GetFrontBuffer sub_8830C710
constexpr uint32_t kBackBuffer = 0x39F0;        // late init store only (unproven; EA has no Present)
constexpr uint32_t kCreateFlags = 0x5DAC;

// Command buffer object (RunCommandBuffer sub_8831D9D8, same layout as UFC): flags +108, segment list +116
// (node {next, count, entries[count] {size dwords in the low 24 bits, physical address}}).
constexpr uint32_t kCbFlags = 108;
constexpr uint32_t kCbSegments = 116;

// D3DQuery (D3DQuery_Issue sub_88317408): device +0, type +4 (9 = occlusion / ZPD, 10 = event).
constexpr uint32_t kQueryDevice = 0;
constexpr uint32_t kQueryType = 4;

static_assert(kVertexShader == kPixelShader + 4);
static_assert(kStreamSource == kDepthStencil + 4);
static_assert(kRecordingCommandBuffer < kDeviceSize && kCreateFlags < kDeviceSize);

}  // namespace ufc3::d3d

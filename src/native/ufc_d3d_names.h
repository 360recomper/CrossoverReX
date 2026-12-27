// This game (default.xex TU1) addresses for the XDK D3D functions that re:Blue's
// renderer hooks by name (same #define names as EA MMA's/UFC's ufc_d3d_names.h).
//
// Force-included into the native renderer sources (cmake/native_renderer.cmake), so
// REX_HOOK(D3DDevice_Clear, ...) overrides the recompiled sub_827F21F0 in mkvsdc.exe and
// __imp__D3DDevice_Clear calls its original body. This game is one module, so the hooks are in the exe.
//
// Source: research map FINDINGS-d3d-map.md (2026-11-30): EA MMA's D3D functions matched to this game by
// code shape (difflib on mnemonic sequences), every device offset read from the game's own stores. Nothing
// here has been checked at run time. This game links XDK 2.0.7645 (older than EA's 11164 and UFC's
// 20500). Its device is 0x5E00 bytes; the IB..shaders block is EA - 0xB0, and fields from about
// +0x35A0 up are EA - 0xD4 (see MKVSDC_D3D_* below and the findings, section 3).
//
// NOT linked in this game, so deliberately left undefined (a hook naming them compiles to an unused
// function, never to a game function):
//   D3DDevice_BeginCommandBuffer / EndCommandBuffer / RunCommandBuffer   nothing writes the
//                                recording-CB field +0x34CC; no shape match (best 0.28/0.63/0.54).
//   D3DDevice_BeginZPass / EndZPass                                      no match (0.30), field unused.
//   D3DDevice_BeginTiling / EndTiling                                    tile count +0x31CC never written.
//   D3DQuery_Issue / D3DQuery_GetData                                    no shape match (0.43 / 0.19).
//   D3DDevice_GpuLoadShaderConstantF4Pointer / GpuBeginShaderConstantF4  not in XDK 7645; all shader
//                                constants go through Set{Vertex,Pixel}ShaderConstantF (UE3 wrappers
//                                sub_825F2560 / sub_825F25A0). mkvsdc_constant_loads.cpp's EA path does
//                                not apply.
// Linked here but not in EA MMA: D3DDevice_Present, D3DDevice_SetViewportF,
// D3DDevice_BeginIndexedVertices, D3DDevice_DrawIndexedVerticesUP.
//
// Present: the UE3 frame end sub_825F53B0 calls Sync thunk + Resolve + Swap itself (like EA), and the
// real Present sub_827F87E0 has a single caller (sub_8290C440, vtable, likely a movie/loading player).
// Put the present hook on Swap.
//
// Shaders: UE3 creates its material shaders in place, NOT through CreateVertexShader/CreatePixelShader
// (those see only splash/movie shaders). VS: sub_825F8440 -> header sub_827EDB10 -> register
// sub_827EC168; PS: sub_825F86D8 -> header sub_827ED9C8 -> register sub_827EBF70 (names med).

#pragma once

// Device / frame
#define D3DDevice_Present                     sub_827F87E0  // high: SetRT(0,back +0x39F0), Sync, Resolve(front +0x39EC), KickOff, SetViewportF, SetScissorRect, Swap
#define D3DDevice_Swap                        sub_827F81D0  // high: only __imp__VdSwap caller
#define D3DDevice_SynchronizeToPresentationInterval sub_827F7CE0  // high; sub_827F81C8 is the li r4,0 thunk
#define D3DDevice_Resolve                     sub_827F4EA8  // high (0.85)
#define D3DDevice_Clear                       sub_827F21F0  // high (1.00)
#define D3DDevice_ClearF                      sub_827F20C8  // high (1.00)
#define D3DDevice_SetRenderTarget             sub_827E7910  // high; body; sub_827E7F30 is a `b` alias the game calls
#define D3DDevice_SetDepthStencilSurface      sub_827E7C58  // high
#define D3DDevice_SetScissorRect              sub_827E6EC0  // high
#define D3DDevice_SetViewport                 sub_827E77E0  // high (internal float setter sub_827E7578)
#define D3DDevice_SetViewportF                sub_827E7860  // high (1.00 vs UFC); only caller Present

// Draws
#define D3DDevice_BeginVertices               sub_827F22B0  // high
#define D3DDevice_BeginIndexedVertices        sub_827F27A0  // med (0.90 vs UFC); only caller DrawIndexedVerticesUP
#define D3DDevice_EndVertices                 sub_827F2748  // high
#define D3DDevice_DrawVertices                sub_827F2D60  // high
#define D3DDevice_DrawIndexedVertices         sub_827F3150  // high
// BeginVertices + memcpy + EndVertices *inlined*, so EndVertices' hook never sees these draws.
#define D3DDevice_DrawVerticesUP              sub_827F2758  // high (1.00); UE3 DrawPrimitiveUP sub_825F2FA8
#define D3DDevice_DrawIndexedVerticesUP       sub_827F2CC0  // high; UE3 DrawIndexedPrimitiveUP sub_825F30D0; re:Blue has no hook
// Not hooked by re:Blue (leads): DrawTessellatedVertices? sub_827F35A0 (med, prim 18 = QUADPATCH from
// UE3 sub_825F2D80), DrawIndexedTessellatedVertices? sub_827F3A20 (low, from UE3 sub_825F2E30).

// Buffers: matched but NOT mapped (gpu/hooks/resource.cpp's REX_HOOKs would replace them):
// D3DDevice_CreateVertexBuffer sub_827E0DE8, D3DDevice_CreateIndexBuffer sub_827E0F10,
// D3DVertexBuffer_Lock sub_827E0EB0, D3DIndexBuffer_Lock sub_827E0FC0.
#define D3DVertexBuffer_Unlock                sub_827E0F00  // high
#define D3DIndexBuffer_Unlock                 sub_827E1008  // high

// Resource creation (VS/PS names: med, from the 872-byte VS prefix as in EA/UFC)
#define D3DDevice_CreateVertexDeclaration     sub_827EC538  // high
#define D3DDevice_CreateVertexShader          sub_827EDB50  // med
#define D3DDevice_CreatePixelShader           sub_827EDA00  // med

// State
#define D3DDevice_SetTexture                  sub_827E9FA0  // high: texture table (3136 + s) * 4 = +0x3100
#define D3DDevice_SetVertexShader             sub_827EC260  // high: +0x3198
#define D3DDevice_SetPixelShader              sub_827EBFA8  // high: +0x3194
#define D3DDevice_SetVertexDeclaration        sub_827EC430  // high: +0x2E2C
#define D3DDevice_SetStreamSource             sub_827E7008  // high: +0x30AC, stride/4 +0x30F0
#define D3DDevice_SetIndices                  sub_827E71B0  // high: +0x3094
#define D3DDevice_SetVertexShaderConstantF    sub_827EBBF0  // high: +0x780, dirty mask 0
#define D3DDevice_SetPixelShaderConstantF     sub_827EBCD0  // high: +0x1780, dirty mask 8
// D3DDevice_GpuLoadShaderConstantF4Pointer   not linked (see top)
// D3DDevice_GpuBeginShaderConstantF4         not linked (see top)

// Recorded work: D3DDevice_BeginCommandBuffer / EndCommandBuffer / RunCommandBuffer, BeginZPass /
// EndZPass, BeginTiling / EndTiling, D3DQuery_Issue / D3DQuery_GetData: not linked (see top).
#define D3DDevice_SetShaderGPRAllocation      sub_827EC5C0  // high: GPR flush buffer +0x39E0

// Device fields the census and hooks read (EA MMA's ufc_d3d.h values in brackets).
#define MKVSDC_D3D_DEVICE_SIZE                0x5E00  // [0x5F00] CreateDevice sub_827E26D8 li r3,24064
#define MKVSDC_D3D_DEVICE_VERTEX_DECLARATION  0x2E2C  // [0x2ED8]
#define MKVSDC_D3D_DEVICE_INDEX_BUFFER        0x3094  // [0x3144]
#define MKVSDC_D3D_DEVICE_RENDER_TARGET0      0x3098  // [0x3148] 4 slots
#define MKVSDC_D3D_DEVICE_DEPTH_STENCIL       0x30A8  // [0x3158]
#define MKVSDC_D3D_DEVICE_STREAM_SOURCE       0x30AC  // [0x315C] 16 streams
#define MKVSDC_D3D_DEVICE_STREAM_STRIDE_DIV4  0x30F0  // [0x31A0] u8 per stream
#define MKVSDC_D3D_DEVICE_BOUND_TEXTURES      0x3100  // [0x31B0] draw.cpp kBoundTextureTable
#define MKVSDC_D3D_DEVICE_VIEWPORT            0x3168  // [0x3218] 6 floats, flags +0x3180
#define MKVSDC_D3D_DEVICE_SCISSOR_RECT        0x3184  // [0x3234]
#define MKVSDC_D3D_DEVICE_PIXEL_SHADER        0x3194  // [0x3244]
#define MKVSDC_D3D_DEVICE_VERTEX_SHADER       0x3198  // [0x3248]
#define MKVSDC_D3D_DEVICE_SAVED_RING_END      0x3484  // [0x3554]
#define MKVSDC_D3D_DEVICE_RECORDING_CB        0x34CC  // [0x35A0] never written in this game (no BeginCommandBuffer)
#define MKVSDC_D3D_DEVICE_PRESENT_PARAMS      0x3548  // [0x361C]
#define MKVSDC_D3D_DEVICE_GPR_FLUSH_IB        0x39E0  // [0x3AB4]
#define MKVSDC_D3D_DEVICE_FRONT_BUFFER        0x39EC  // [0x3AC0]
#define MKVSDC_D3D_DEVICE_BACK_BUFFER         0x39F0  // [0x3AC4] proven by Present's SetRenderTarget
#define MKVSDC_D3D_DEVICE_FRAME_COUNTER       0x40B0  // [0x4184] Swap
#define MKVSDC_D3D_DEVICE_CREATE_FLAGS        0x5DAC  // [0x5E80]
// Unchanged from EA: dirty masks +0x0, ring +0x30/+0x38, fetch constants +0x480, VS/PS float
// constants +0x780/+0x1780, bool +0x2780/+0x2790, PA_SC scissor shadow +0x28C4, state flags +0x2ABC.

// Original bodies (__imp__ = the recompiled function, for hooks that call through).
#define __imp__D3DDevice_Present              __imp__sub_827F87E0
#define __imp__D3DDevice_Swap                 __imp__sub_827F81D0
#define __imp__D3DDevice_SynchronizeToPresentationInterval __imp__sub_827F7CE0
#define __imp__D3DDevice_Resolve              __imp__sub_827F4EA8
#define __imp__D3DDevice_Clear                __imp__sub_827F21F0
#define __imp__D3DDevice_ClearF               __imp__sub_827F20C8
#define __imp__D3DDevice_SetTexture           __imp__sub_827E9FA0
#define __imp__D3DDevice_SetRenderTarget      __imp__sub_827E7910
#define __imp__D3DDevice_SetDepthStencilSurface __imp__sub_827E7C58
#define __imp__D3DDevice_SetScissorRect       __imp__sub_827E6EC0
#define __imp__D3DDevice_SetViewport          __imp__sub_827E77E0
#define __imp__D3DDevice_SetViewportF         __imp__sub_827E7860
#define __imp__D3DDevice_BeginVertices        __imp__sub_827F22B0
#define __imp__D3DDevice_BeginIndexedVertices __imp__sub_827F27A0
#define __imp__D3DDevice_EndVertices          __imp__sub_827F2748
#define __imp__D3DDevice_DrawVertices         __imp__sub_827F2D60
#define __imp__D3DDevice_DrawIndexedVertices  __imp__sub_827F3150
#define __imp__D3DDevice_DrawVerticesUP       __imp__sub_827F2758
#define __imp__D3DDevice_DrawIndexedVerticesUP __imp__sub_827F2CC0
#define __imp__D3DDevice_CreateVertexDeclaration __imp__sub_827EC538
#define __imp__D3DDevice_CreateVertexShader   __imp__sub_827EDB50
#define __imp__D3DDevice_CreatePixelShader    __imp__sub_827EDA00
#define __imp__D3DDevice_SetVertexShader      __imp__sub_827EC260
#define __imp__D3DDevice_SetPixelShader       __imp__sub_827EBFA8
#define __imp__D3DDevice_SetVertexDeclaration __imp__sub_827EC430
#define __imp__D3DDevice_SetStreamSource      __imp__sub_827E7008
#define __imp__D3DDevice_SetIndices           __imp__sub_827E71B0
#define __imp__D3DDevice_SetVertexShaderConstantF __imp__sub_827EBBF0
#define __imp__D3DDevice_SetPixelShaderConstantF  __imp__sub_827EBCD0
#define __imp__D3DVertexBuffer_Unlock         __imp__sub_827E0F00
#define __imp__D3DIndexBuffer_Unlock          __imp__sub_827E1008
#define __imp__D3DDevice_SetShaderGPRAllocation __imp__sub_827EC5C0
// Not linked, no __imp__: GpuLoadShaderConstantF4Pointer, GpuBeginShaderConstantF4,
// Begin/End/RunCommandBuffer, Begin/EndZPass, Begin/EndTiling, D3DQuery_Issue, D3DQuery_GetData.

// Resource description getters (med/low; the re:Blue hooks only need them to link).
#define __imp__D3DSurface_GetDesc             __imp__sub_827E9E78  // med (1.00)
#define __imp__D3DTexture_GetLevelDesc        __imp__sub_827E8A50  // med (1.00); thunk sub_827E9B60
#define __imp__D3DVolumeTexture_GetLevelDesc  __imp__sub_827E8B50  // low (1.00); thunk sub_827E9B68

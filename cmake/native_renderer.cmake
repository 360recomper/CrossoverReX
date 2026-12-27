# Native renderer (from the SvR 2010 recomp by nefariousjosiah, GPL-3.0, adapted from re:Blue,
# BSD-3-Clause; see CREDITS.md and src/reblue/LICENSE.reblue).
#
# Draws through plume on Direct3D 12 by hooking the game's XDK D3D functions instead of emulating
# the Xenos GPU. Unlike SvR it's a run-time choice (mkvsdc_renderer, src/native/ufc_native.h), so one
# exe carries both renderers and the default stays emulated.
#
# NR-5 (phase 0) builds the pieces that don't depend on UFC addresses: plume, the small third-party
# libraries and the host shaders. The hook sources (src/reblue, src/native/ufc_*.cpp) are in the
# tree but not compiled yet: they need the SDK's null GPU backend (NR-8). MKVSDC_NATIVE_HOOKS turns
# them on then.
#
# Game shaders can't ship, so unlike SvR there's no generated shader_cache.cpp: the renderer reads
# shader_cache.bin + shader_cache_linked.bin beside the exe at run time (NR-7b,
# src/reblue/gpu/shaders/shader_cache.h). tools/nr_build_shader_cache.py builds both: XenosRecomp
# writes the first, mkvsdc_prelink (built here) the second. Players have no Python:
# mkvsdc_shader_cache (tools/native/shader_extract, built here) does the same on their machine.
#
# The renderer's sources go straight into the target: its REX_HOOK overrides are strong
# definitions nothing else references, so a static library would drop them at link time.
# EA MMA: the target is the game DLL (mkvsdc_MMADLLzf_xex), not the exe. The D3D library is in
# MMADLLzf.xex.dll, and an override only wins inside the module that holds the weak original
# (NATIVE-PLAN.md point 1, EN-0).

enable_language(C)  # zstd and xxHash are C

set(MKVSDC_NATIVE_ROOT "${CMAKE_CURRENT_SOURCE_DIR}")
set(MKVSDC_XENOS_DIR "${MKVSDC_NATIVE_ROOT}/third_party/XenosRecomp")
set(MKVSDC_NATIVE_GEN "${CMAKE_BINARY_DIR}/native_gen")
if(NOT EXISTS "${MKVSDC_NATIVE_ROOT}/third_party/plume/CMakeLists.txt" OR
   NOT EXISTS "${MKVSDC_XENOS_DIR}/thirdparty/dxc-bin/bin/x64/dxc.exe")
    message(FATAL_ERROR "MKVSDC_NATIVE_RENDERER: third_party/plume or XenosRecomp missing; "
                        "run python -I tools/nr_fetch_third_party.py")
endif()

# EA MMA: off until src/native/ufc_d3d_names.h holds EA MMA's addresses (EN-1). A hook compiled with
# UFC's addresses would replace unrelated EA functions (trap 13).
option(MKVSDC_NATIVE_HOOKS "Compile the native D3D hooks (off = scaffolding / census build)" OFF)
option(MKVSDC_NATIVE_CENSUS "Compile the EN-3 D3D call census (needs the EA MMA map)" OFF)

# D3D12 only: it's our default backend and the laptop tester's only one. Native Vulkan is out
# until the user asks (plume can do it, SvR builds both).
set(PLUME_D3D12_ENABLED ON CACHE BOOL "" FORCE)
add_subdirectory("${MKVSDC_NATIVE_ROOT}/third_party/plume" "${CMAKE_BINARY_DIR}/plume" EXCLUDE_FROM_ALL)

# Small third-party pieces the renderer uses.
add_library(mkvsdc_native_thirdparty STATIC
    "${MKVSDC_NATIVE_ROOT}/third_party/reblue_thirdparty/zstd/zstddeclib.c"
    "${MKVSDC_XENOS_DIR}/thirdparty/xxHash/xxhash.c"
    "${MKVSDC_XENOS_DIR}/thirdparty/smol-v/source/smolv.cpp"
    "${MKVSDC_NATIVE_ROOT}/third_party/reblue_thirdparty/miniz/miniz.cpp")
target_include_directories(mkvsdc_native_thirdparty PUBLIC
    "${MKVSDC_NATIVE_ROOT}/third_party/reblue_thirdparty/zstd"
    "${MKVSDC_XENOS_DIR}/thirdparty/xxHash"
    "${MKVSDC_XENOS_DIR}/thirdparty/smol-v/source"
    "${MKVSDC_NATIVE_ROOT}/third_party/reblue_thirdparty/miniz")

# Host shaders (copy, ImGui overlay, MSAA resolve, gamma) compiled with DXC to DXIL headers.
set(MKVSDC_DXC_DIR "${MKVSDC_XENOS_DIR}/thirdparty/dxc-bin/bin/x64")
set(MKVSDC_DXC "${MKVSDC_DXC_DIR}/dxc.exe")
set(MKVSDC_HLSL_DIR "${MKVSDC_NATIVE_ROOT}/src/reblue/gpu/shaders/hlsl")
set(MKVSDC_HOST_SHADER_HEADERS "")
function(mkvsdc_host_shader STEM PROFILE)
    file(GLOB hlsl_includes "${MKVSDC_HLSL_DIR}/*.hlsli" "${MKVSDC_NATIVE_ROOT}/third_party/fidelityfx/gpu/*.h"
        "${MKVSDC_NATIVE_ROOT}/third_party/fidelityfx/gpu/fsr1/*.h")
    set(out "${MKVSDC_NATIVE_GEN}/src/gpu/shaders/hlsl/${STEM}.hlsl.dxil.h")
    add_custom_command(
        OUTPUT "${out}"
        COMMAND "${MKVSDC_DXC}" -T ${PROFILE} -HV 2021 -all-resources-bound -Wno-ignored-attributes
                -I "${MKVSDC_NATIVE_ROOT}" -Fh "${out}" "${MKVSDC_HLSL_DIR}/${STEM}.hlsl"
                -Vn g_${STEM}_dxil
        DEPENDS "${MKVSDC_HLSL_DIR}/${STEM}.hlsl" ${hlsl_includes}
        COMMENT "Compiling ${STEM}.hlsl (${PROFILE}, dxil)"
        VERBATIM)
    set(MKVSDC_HOST_SHADER_HEADERS ${MKVSDC_HOST_SHADER_HEADERS} "${out}" PARENT_SCOPE)
endfunction()
foreach(shader IN ITEMS copy_vs imgui_vs)
    mkvsdc_host_shader(${shader} vs_6_0)
endforeach()
foreach(shader IN ITEMS copy_color_ps copy_depth_ps stencil_bit_ps gamma_correction_ps fsr_easu_ps fsr_rcas_ps pfx_occlusion_count_ps
        imgui_ps resolve_msaa_color_2x resolve_msaa_color_4x resolve_msaa_color_8x
        resolve_msaa_depth_2x resolve_msaa_depth_4x resolve_msaa_depth_8x)
    mkvsdc_host_shader(${shader} ps_6_0)
endforeach()
# Builds the host shaders with the game even before the hooks include them.
add_custom_target(mkvsdc_host_shaders DEPENDS ${MKVSDC_HOST_SHADER_HEADERS})

# DXC's import library for the run-time spec-constant linker (dxc_link.cpp).
add_library(mkvsdc_dxcompiler SHARED IMPORTED)
set_target_properties(mkvsdc_dxcompiler PROPERTIES
    IMPORTED_LOCATION "${MKVSDC_DXC_DIR}/dxcompiler.dll"
    IMPORTED_IMPLIB "${MKVSDC_XENOS_DIR}/thirdparty/dxc-bin/lib/x64/dxcompiler.lib"
    INTERFACE_INCLUDE_DIRECTORIES "${MKVSDC_XENOS_DIR}/thirdparty/dxc-bin/inc")

# D3D12: shaders that read specialization constants are DXIL libraries. mkvsdc_prelink (re:Blue's
# reblue_prelink) DXC-links every variant of a shader_cache.bin into shader_cache_linked.bin, so
# the game never links one while drawing. Built with the game, run by nr_build_shader_cache.py.
add_executable(mkvsdc_prelink
    "${MKVSDC_NATIVE_ROOT}/tools/native/prelink_shader_cache.cpp"
    "${MKVSDC_NATIVE_ROOT}/src/reblue/gpu/shaders/dxc_link.cpp"
    "${MKVSDC_NATIVE_ROOT}/src/reblue/gpu/shaders/shader_cache_file.cpp")
target_include_directories(mkvsdc_prelink PRIVATE "${MKVSDC_NATIVE_ROOT}/src/reblue")
target_link_libraries(mkvsdc_prelink PRIVATE mkvsdc_native_thirdparty mkvsdc_dxcompiler)

# Pulls every shader container out of the player's own Unreal Engine 3 packages (LZO chunks) for
# XenosRecomp, so the shader cache needs no dump run (tools/nr_build_shader_cache.py). tools/native/
# shader_extract is UFC's extractor (another shader format) and is not built.
add_executable(mkvsdc_shader_extract "${MKVSDC_NATIVE_ROOT}/tools/native/ue3_shader_extract.cpp")
target_link_libraries(mkvsdc_shader_extract PRIVATE mkvsdc_native_thirdparty)
option(MKVSDC_BUILD_XENOSRECOMP "Build XenosRecomp.exe (the shader translator) beside the game" ON)
if(MKVSDC_BUILD_XENOSRECOMP)
    include("${CMAKE_CURRENT_LIST_DIR}/xenosrecomp.cmake")
endif()

if(MKVSDC_NATIVE_HOOKS)
    file(GLOB_RECURSE MKVSDC_NATIVE_SOURCES CONFIGURE_DEPENDS
        "${MKVSDC_NATIVE_ROOT}/src/reblue/*.cpp" "${MKVSDC_NATIVE_ROOT}/src/reblue/*.h"
        "${MKVSDC_NATIVE_ROOT}/src/native/*.cpp" "${MKVSDC_NATIVE_ROOT}/src/native/*.h")
endif()

function(mkvsdc_add_native_renderer target)
    target_compile_definitions(${target} PRIVATE MKVSDC_NATIVE_RENDERER=1)
    target_include_directories(${target} PRIVATE
        "${MKVSDC_NATIVE_ROOT}/src/reblue"
        "${MKVSDC_NATIVE_ROOT}/src/native"
        "${MKVSDC_NATIVE_GEN}"
        "${MKVSDC_NATIVE_ROOT}/third_party/plume"
        "${MKVSDC_XENOS_DIR}/XenosRecomp")
    target_link_libraries(${target} PRIVATE plume mkvsdc_native_thirdparty)
    add_dependencies(${target} mkvsdc_host_shaders mkvsdc_prelink mkvsdc_shader_extract)
    if(MKVSDC_BUILD_XENOSRECOMP)
        add_dependencies(${target} mkvsdc_xenosrecomp)
    endif()
    if(NOT MKVSDC_NATIVE_HOOKS AND MKVSDC_NATIVE_CENSUS)
        # NR-6 D3D call census (--mkvsdc_d3d_census). It overrides the same D3D functions as the
        # native hooks, so it's only built without them; NR-8 moves its counters into the hooks.
        target_sources(${target} PRIVATE "${MKVSDC_NATIVE_ROOT}/src/dev/ufc_d3d_census.cpp")
    endif()
    if(MKVSDC_NATIVE_HOOKS)
        target_sources(${target} PRIVATE
            ${MKVSDC_NATIVE_SOURCES}
            ${MKVSDC_HOST_SHADER_HEADERS})
        # SVR_NATIVE_RENDERER selects SvR's observe-the-game's-D3D design in the re:Blue sources.
        target_compile_definitions(${target} PRIVATE REBLUE_D3D12=1 SVR_NATIVE_RENDERER=1 MKVSDC_NATIVE_HOOKS=1)
        target_link_libraries(${target} PRIVATE d3d12 dxgi dwmapi mkvsdc_dxcompiler rex::o1heap)
        # UFC's addresses for the D3D functions re:Blue's hooks name (D3DDevice_Clear -> sub_...),
        # then the run-time gate: on the emulated renderer every hook runs only the game's body.
        # mkvsdc_prelink compiles dxc_link.cpp and shader_cache_file.cpp too (no rexglue includes), so
        # they don't get the forced headers; neither names a D3D function.
        set(MKVSDC_HOOKED_SOURCES ${MKVSDC_NATIVE_SOURCES})
        list(REMOVE_ITEM MKVSDC_HOOKED_SOURCES
            "${MKVSDC_NATIVE_ROOT}/src/reblue/gpu/shaders/dxc_link.cpp"
            "${MKVSDC_NATIVE_ROOT}/src/reblue/gpu/shaders/shader_cache_file.cpp")
        set_source_files_properties(${MKVSDC_HOOKED_SOURCES} PROPERTIES
            COMPILE_OPTIONS "-include;${MKVSDC_NATIVE_ROOT}/src/native/ufc_d3d_names.h;-include;${MKVSDC_NATIVE_ROOT}/src/native/ufc_hook_gate.h")
        # Linker map: names recompiled functions in crash stacks.
        target_link_options(${target} PRIVATE "-Wl,/MAP:${CMAKE_BINARY_DIR}/mkvsdc.map")
    endif()
    # dxcompiler.dll + dxil.dll beside the exe (mkvsdc_prelink, and the runtime DXC linker for any
    # variant the prelink missed).
    add_custom_command(TARGET ${target} POST_BUILD
        COMMAND ${CMAKE_COMMAND} -E copy_if_different
            "${MKVSDC_DXC_DIR}/dxcompiler.dll" "${MKVSDC_DXC_DIR}/dxil.dll"
            # with XenosRecomp.exe: shaders the cache lacks (guest_shaders.cpp TranslateMissing)
            "${MKVSDC_XENOS_DIR}/XenosRecomp/shader_common.h" "$<TARGET_FILE_DIR:${target}>"
        VERBATIM)
    # Pipeline seed (NR-9h, NR-15b): read from beside the shader cache, which defaults to beside the exe.
    # Made by tools/nr_pso_seed.py from test logs; keyed by shader content hashes, no game data in it.
    # EA MMA has none yet (UFC's is keyed by UFC's shader hashes).
    set(seed_bin "${MKVSDC_NATIVE_ROOT}/config/native/pipelines_seed.bin")
    if(EXISTS "${seed_bin}")
        add_custom_command(TARGET ${target} POST_BUILD
            COMMAND ${CMAKE_COMMAND} -E copy_if_different "${seed_bin}" "$<TARGET_FILE_DIR:${target}>"
            VERBATIM)
    endif()
endfunction()

# mkvsdc - ReXGlue recompiled project
#
# SDK boilerplate lives in generated/rexglue.cmake.

cmake_minimum_required(VERSION 3.25)
project(mkvsdc LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 23)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

include(generated/rexglue.cmake)

set(MKVSDC_SOURCES
    src/main.cpp
    src/gpu_preference.cpp
    src/mkvsdc_renderer_fail.cpp
    src/mkvsdc_settings_menu.cpp
    src/mkvsdc_roster.cpp
    src/mkvsdc_select.cpp
    src/mkvsdc_movement.cpp
    src/mkvsdc_audio_guard.cpp
    src/mkvsdc_name_call.cpp
    src/mkvsdc_endings.cpp
    src/mkvsdc_fence_wait.cpp
    src/mkvsdc_sound_memory.cpp
    src/mkvsdc_special_inputs.cpp
    src/mkvsdc_costumes.cpp
    src/dev/mkvsdc_test_pads.cpp
    src/dev/mkvsdc_heap_check.cpp
    src/dev/mkvsdc_sound_log.cpp
)

if(WIN32)
    add_executable(mkvsdc WIN32 ${MKVSDC_SOURCES})
else()
    add_executable(mkvsdc ${MKVSDC_SOURCES})
endif()

rexglue_setup_target(mkvsdc GPU_PLUGINS xenos)
if(WIN32)
    # src/mkvsdc_renderer_fail.cpp names the graphics card and its Direct3D 12 feature level.
    target_link_libraries(mkvsdc PRIVATE d3d12 dxgi)
    # UTF-8 for paths, joined with the linker's own manifest.
    target_link_options(mkvsdc PRIVATE "LINKER:/MANIFEST:EMBED,/MANIFESTINPUT:${CMAKE_CURRENT_SOURCE_DIR}/src/mkvsdc.manifest")
    set_property(TARGET mkvsdc APPEND PROPERTY LINK_DEPENDS "${CMAKE_CURRENT_SOURCE_DIR}/src/mkvsdc.manifest")
endif()

# Native renderer (ported from EA MMA's branch native, itself UFC 3's / SvR 2010's / re:Blue's):
# compiled into the exe, where this game's D3D library lives (one module), and picked at run time with
# mkvsdc_renderer (default native when compiled in). build.bat native / nonative sets it.
option(MKVSDC_NATIVE_RENDERER "Compile in the native (plume D3D12) renderer" OFF)
if(MKVSDC_NATIVE_RENDERER)
    include(cmake/native_renderer.cmake)
    mkvsdc_add_native_renderer(mkvsdc)
endif()

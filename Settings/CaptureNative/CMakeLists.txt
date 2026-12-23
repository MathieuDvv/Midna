cmake_minimum_required(VERSION 3.24)
project(MidnaCapture LANGUAGES CXX)

cmake_host_system_information(RESULT kits QUERY WINDOWS_REGISTRY
    "HKLM/SOFTWARE/Microsoft/Windows Kits/Installed Roots" VALUE KitsRoot10 VIEW 32)
find_program(FXC fxc HINTS "${kits}/bin/${CMAKE_VS_WINDOWS_TARGET_PLATFORM_VERSION}/x64" REQUIRED)

function(capture_shader name profile)
    set(output "${CMAKE_CURRENT_BINARY_DIR}/${name}.h")
    add_custom_command(OUTPUT "${output}"
        COMMAND "${FXC}" /nologo /T ${profile} /E ${name} /Fh "${output}" /Vn ${name}Shader
                "${CMAKE_CURRENT_SOURCE_DIR}/Capture.hlsl"
        DEPENDS Capture.hlsl Fsr/ffx_a.h Fsr/ffx_fsr1.h
        VERBATIM)
    target_sources(MidnaCapture PRIVATE "${output}")
endfunction()

add_library(MidnaCapture SHARED Capture.cpp)
set_property(TARGET MidnaCapture PROPERTY MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
target_compile_features(MidnaCapture PRIVATE cxx_std_17)
target_compile_definitions(MidnaCapture PRIVATE WIN32_LEAN_AND_MEAN NOMINMAX)
target_compile_options(MidnaCapture PRIVATE /W4 /EHsc)
target_include_directories(MidnaCapture PRIVATE "${CMAKE_CURRENT_BINARY_DIR}")
target_link_libraries(MidnaCapture PRIVATE d3d11 dxgi)
capture_shader(Triangle vs_5_0)
capture_shader(Bilinear ps_5_0)
capture_shader(Upscale ps_5_0)
capture_shader(Sharpen ps_5_0)
capture_shader(EstimateMotion cs_5_0)
capture_shader(Interpolate ps_5_0)

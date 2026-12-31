cmake_minimum_required(VERSION 3.18)
project(SSCameraRecorder CXX)

# Unity's native plugin headers, for example .../Editor/Data/PluginAPI
set(SSCR_PLUGIN_API "" CACHE PATH "Folder with IUnityInterface.h")

add_library(SSCameraRecorder SHARED SSCRGallery.cpp SSCRMicrophone.cpp SSCRPlugin.cpp SSCRRecorder.cpp)
set_target_properties(SSCameraRecorder PROPERTIES
    PREFIX "" CXX_STANDARD 17 CXX_STANDARD_REQUIRED ON CXX_EXTENSIONS OFF CXX_VISIBILITY_PRESET hidden)
target_include_directories(SSCameraRecorder PRIVATE ../Shared)
target_include_directories(SSCameraRecorder SYSTEM PRIVATE "${SSCR_PLUGIN_API}")
target_compile_definitions(SSCameraRecorder PRIVATE
    UNICODE _UNICODE NOMINMAX WIN32_LEAN_AND_MEAN _WIN32_WINNT=0x0A00 WINVER=0x0A00 __USE_MINGW_ANSI_STDIO=1)
target_compile_options(SSCameraRecorder PRIVATE -Wall -Wextra -Werror)
# No DLL of the compiler may be needed on the player's PC.
target_link_options(SSCameraRecorder PRIVATE -static -s)
target_link_libraries(SSCameraRecorder PRIVATE d3d11 dxgi mfuuid strmiids uuid ole32 shell32 advapi32)

cmake_minimum_required(VERSION 3.22)
project(SSCameraRecorder CXX)

add_library(SSCameraRecorder SHARED SSCRJava.cpp SSCRMicrophone.cpp SSCRPlugin.cpp SSCRRecorder.cpp SSCRVulkan.cpp)
target_compile_features(SSCameraRecorder PRIVATE cxx_std_17)
target_compile_options(SSCameraRecorder PRIVATE -Wall -Wextra -Werror -fvisibility=hidden -fvisibility-inlines-hidden)
target_include_directories(SSCameraRecorder PRIVATE ${CMAKE_CURRENT_SOURCE_DIR}/../../../../../Shared)
target_include_directories(SSCameraRecorder SYSTEM PRIVATE ${SSCR_PLUGIN_API})
# Hides the static C++ library from other plugins. Android 15 needs 16 KB aligned segments.
target_link_options(SSCameraRecorder PRIVATE -Wl,--exclude-libs,ALL -Wl,-z,max-page-size=16384 -Wl,--no-undefined)
target_link_libraries(SSCameraRecorder PRIVATE aaudio android log mediandk EGL GLESv3)

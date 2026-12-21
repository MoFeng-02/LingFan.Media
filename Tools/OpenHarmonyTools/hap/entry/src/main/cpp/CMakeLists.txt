cmake_minimum_required(VERSION 3.5.0)
project(lingfan_ohos_decode_probe)

set(NATIVERENDER_ROOT_PATH ${CMAKE_CURRENT_SOURCE_DIR})
include_directories(${NATIVERENDER_ROOT_PATH})

add_library(ohosprobe SHARED napi_init.cpp probe_caps_bridge.cpp)
target_link_libraries(ohosprobe PUBLIC libace_napi.z.so libhilog_ndk.z.so libace_ndk.z.so libnative_window.so)

cmake_minimum_required(VERSION 3.24)
if(CMAKE_HOST_APPLE)
    set(CMAKE_OSX_DEPLOYMENT_TARGET "11.0" CACHE STRING "Minimum macOS version")
endif()
project(netty_boringssl LANGUAGES C CXX)

include(FetchContent)
# netty-tcnative-parent-2.0.85.Final, non-FIPS boringssl-static
set(revision 0226f30467f540a3f62ef48d453f93927da199b6)
set(BORINGSSL_ARCHIVE "https://codeload.github.com/google/boringssl/tar.gz/${revision}"
    CACHE STRING "Pinned BoringSSL tarball URL or local file")
string(REPLACE "\\" "/" archive "${BORINGSSL_ARCHIVE}")
FetchContent_Declare(boringssl URL "${archive}"
    URL_HASH SHA256=fbae9c7816aa97b13b742e1387a99f3492a8d89990cee3af7399d44b4ddd4f73)

set(BUILD_TESTING OFF CACHE BOOL "" FORCE)
set(BUILD_SHARED_LIBS OFF)
set(CMAKE_POSITION_INDEPENDENT_CODE ON)
add_compile_definitions(BORINGSSL_SHARED_LIBRARY)
if(MSVC)
    add_compile_options($<$<COMPILE_LANGUAGE:CXX>:/wd4091>)
endif()
FetchContent_MakeAvailable(boringssl)

add_library(netty_boringssl SHARED netty_boringssl.cc)
target_compile_features(netty_boringssl PRIVATE cxx_std_17)
target_compile_definitions(netty_boringssl PRIVATE BORINGSSL_IMPLEMENTATION)
target_link_libraries(netty_boringssl PRIVATE ssl)
if(MSVC)
    target_link_options(netty_boringssl PRIVATE
        "/WHOLEARCHIVE:$<TARGET_FILE:ssl>" "/WHOLEARCHIVE:$<TARGET_FILE:crypto>")
elseif(APPLE)
    # .NET resolves exports dynamically, including functions the adapter never calls.
    target_link_options(netty_boringssl PRIVATE
        "LINKER:-force_load,$<TARGET_FILE:ssl>" "LINKER:-force_load,$<TARGET_FILE:crypto>")
endif()
install(TARGETS netty_boringssl
    RUNTIME DESTINATION . COMPONENT bridge
    LIBRARY DESTINATION . COMPONENT bridge)

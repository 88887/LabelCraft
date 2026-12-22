cmake_minimum_required(VERSION 3.16)
project(AutoLabel.ShellExt LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

add_library(AutoLabel.ShellExt SHARED
    ZipPreviewExtractor.cpp
    ThumbnailProvider.cpp
    AutoLabel.ShellExt.def
)

set_target_properties(AutoLabel.ShellExt PROPERTIES
    PREFIX ""
    OUTPUT_NAME "AutoLabel.ShellExt"
)

target_compile_definitions(AutoLabel.ShellExt PRIVATE
    UNICODE
    _UNICODE
    WIN32_LEAN_AND_MEAN
    NOMINMAX
)

target_link_libraries(AutoLabel.ShellExt PRIVATE
    ole32
    gdi32
    shlwapi
    windowscodecs
    uuid
)

if (MINGW)
    target_compile_options(AutoLabel.ShellExt PRIVATE -Wall -Wextra -O2)
    target_link_options(AutoLabel.ShellExt PRIVATE
        -static
        -static-libgcc
        -static-libstdc++
        -Wl,--enable-stdcall-fixup
    )
elseif (MSVC)
    target_compile_options(AutoLabel.ShellExt PRIVATE /W4 /O2 /MT)
endif()

add_executable(AutoLabel.ShellExt.Tests
    tests/ShellExtTests.cpp
    ZipPreviewExtractor.cpp
)

target_include_directories(AutoLabel.ShellExt.Tests PRIVATE ${CMAKE_CURRENT_SOURCE_DIR})
target_compile_definitions(AutoLabel.ShellExt.Tests PRIVATE
    UNICODE
    _UNICODE
    WIN32_LEAN_AND_MEAN
    NOMINMAX
)

target_link_libraries(AutoLabel.ShellExt.Tests PRIVATE
    ole32
    gdi32
    shlwapi
    windowscodecs
    uuid
)

if (MINGW)
    target_compile_options(AutoLabel.ShellExt.Tests PRIVATE -Wall -Wextra -O2)
    target_link_options(AutoLabel.ShellExt.Tests PRIVATE
        -static-libgcc
        -static-libstdc++
    )
elseif (MSVC)
    target_compile_options(AutoLabel.ShellExt.Tests PRIVATE /W4 /O2 /MT)
endif()

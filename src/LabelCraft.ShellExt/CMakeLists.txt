cmake_minimum_required(VERSION 3.16)
project(LabelCraft.ShellExt LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

add_library(LabelCraft.ShellExt SHARED
    ZipPreviewExtractor.cpp
    ThumbnailProvider.cpp
    LabelCraft.ShellExt.def
)

set_target_properties(LabelCraft.ShellExt PROPERTIES
    PREFIX ""
    OUTPUT_NAME "LabelCraft.ShellExt"
)

target_compile_definitions(LabelCraft.ShellExt PRIVATE
    UNICODE
    _UNICODE
    WIN32_LEAN_AND_MEAN
    NOMINMAX
)

target_link_libraries(LabelCraft.ShellExt PRIVATE
    ole32
    gdi32
    shlwapi
    windowscodecs
    uuid
)

if (MINGW)
    target_compile_options(LabelCraft.ShellExt PRIVATE -Wall -Wextra -O2)
    target_link_options(LabelCraft.ShellExt PRIVATE
        -static
        -static-libgcc
        -static-libstdc++
        -Wl,--enable-stdcall-fixup
    )
elseif (MSVC)
    target_compile_options(LabelCraft.ShellExt PRIVATE /W4 /O2 /MT)
endif()

add_executable(LabelCraft.ShellExt.Tests
    tests/ShellExtTests.cpp
    ZipPreviewExtractor.cpp
)

target_include_directories(LabelCraft.ShellExt.Tests PRIVATE ${CMAKE_CURRENT_SOURCE_DIR})
target_compile_definitions(LabelCraft.ShellExt.Tests PRIVATE
    UNICODE
    _UNICODE
    WIN32_LEAN_AND_MEAN
    NOMINMAX
)

target_link_libraries(LabelCraft.ShellExt.Tests PRIVATE
    ole32
    gdi32
    shlwapi
    windowscodecs
    uuid
)

if (MINGW)
    target_compile_options(LabelCraft.ShellExt.Tests PRIVATE -Wall -Wextra -O2)
    target_link_options(LabelCraft.ShellExt.Tests PRIVATE
        -static-libgcc
        -static-libstdc++
    )
elseif (MSVC)
    target_compile_options(LabelCraft.ShellExt.Tests PRIVATE /W4 /O2 /MT)
endif()

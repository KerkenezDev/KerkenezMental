cmake_minimum_required(VERSION 3.20)
project(KerkenezMentalNative LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

set(CMAKE_RUNTIME_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}/bin")

# Unified standalone host executable: KerkenezMental.exe
#   --daemon  : native Win32 hotkey/tray loop (zero Direct2D/BCrypt/SQLite/.NET loaded, <= 2 MB)
#   --overlay : lazy-loads Direct2D/DirectWrite/DWM/BCrypt/SQLite on demand (< 150 ms)
#   (default) : starts daemon if enabled & not running, and always launches app\KerkenezMental.App.exe
add_executable(KerkenezMental WIN32
    host/main.cpp
    resources/kerkenez_mental.rc
)
target_include_directories(KerkenezMental PRIVATE "${CMAKE_CURRENT_SOURCE_DIR}")
target_link_libraries(KerkenezMental PRIVATE
    user32
    gdi32
    kernel32
    shell32
    ole32
)

if(MINGW)
    target_compile_options(KerkenezMental PRIVATE -O2 -Wall -Wextra -municode -DUNICODE -D_UNICODE)
    target_link_options(KerkenezMental PRIVATE -municode -static -s)
elseif(MSVC)
    target_compile_options(KerkenezMental PRIVATE /O2 /W4 /MT /DUNICODE /D_UNICODE /D_CRT_SECURE_NO_WARNINGS /utf-8)
    set_property(TARGET KerkenezMental PROPERTY MSVC_RUNTIME_LIBRARY "MultiThreaded")
endif()

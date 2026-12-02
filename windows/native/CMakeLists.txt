cmake_minimum_required(VERSION 3.20)
project(QobearCore LANGUAGES C CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")

if(CMAKE_CXX_COMPILER_ID MATCHES "Clang")
    add_compile_definitions(_ALLOW_COMPILER_AND_STL_VERSION_MISMATCH)
    add_compile_options(-Wno-macro-redefined -Wno-unused-command-line-argument)
endif()

set(REPO_ROOT "${CMAKE_CURRENT_LIST_DIR}/../..")
set(DEPS "${REPO_ROOT}/third_party/openvpn3")
set(ANDROID_CPP "${REPO_ROOT}/app/src/main/cpp")

if(NOT EXISTS "${DEPS}/source-lock.json")
    message(FATAL_ERROR "Missing third_party/openvpn3/source-lock.json")
endif()

file(READ "${DEPS}/source-lock.json" SOURCE_LOCK)
string(JSON CORE_COMMIT GET "${SOURCE_LOCK}" coreCommit)
set(CORE "${DEPS}/openvpn3-${CORE_COMMIT}" CACHE PATH "Pinned OpenVPN 3 core directory")

if(NOT EXISTS "${CORE}/client/ovpncli.cpp")
    message(FATAL_ERROR "OpenVPN 3 sources missing. Run: python scripts/fetch_openvpn_deps.py")
endif()

set(ENABLE_TESTING OFF CACHE BOOL "" FORCE)
set(ENABLE_PROGRAMS OFF CACHE BOOL "" FORCE)
set(GEN_FILES OFF CACHE BOOL "" FORCE)
set(MBEDTLS_FATAL_WARNINGS OFF CACHE BOOL "" FORCE)
add_subdirectory("${DEPS}/mbedtls-mbedtls-3.6.7" mbedtls EXCLUDE_FROM_ALL)

set(FMT_TEST OFF CACHE BOOL "" FORCE)
set(FMT_DOC OFF CACHE BOOL "" FORCE)
add_subdirectory("${DEPS}/fmt-11.1.4" fmt EXCLUDE_FROM_ALL)

set(OVPN_SOURCES
    "${CORE}/client/ovpncli.cpp"
    "${CORE}/openvpn/crypto/data_epoch.cpp"
    "${DEPS}/lz4-1.10.0/lib/lz4.c"
)

set(WIN_EXTRA_INCLUDES
    "${REPO_ROOT}/third_party/wintun/wintun/include"
)
if(DEFINED VCPKG_INCLUDE_DIR AND EXISTS "${VCPKG_INCLUDE_DIR}")
    list(APPEND WIN_EXTRA_INCLUDES "${VCPKG_INCLUDE_DIR}")
endif()

add_library(QobearCore SHARED qobear_core.cpp ${OVPN_SOURCES})
set_target_properties(QobearCore PROPERTIES PREFIX "" OUTPUT_NAME "QobearCore")
target_include_directories(QobearCore PRIVATE
    "${CMAKE_CURRENT_LIST_DIR}"
    "${ANDROID_CPP}"
    "${CORE}"
    "${DEPS}/asio-asio-1-30-2/asio/include"
    "${DEPS}/lz4-1.10.0/lib"
    ${WIN_EXTRA_INCLUDES}
)
target_compile_definitions(QobearCore PRIVATE
    QOBEAR_CORE_EXPORTS
    WIN32_LEAN_AND_MEAN
    NOMINMAX
    _WIN32_WINNT=0x0A00
    USE_ASIO
    ASIO_STANDALONE
    USE_MBEDTLS
    HAVE_LZ4
    _CRT_SECURE_NO_WARNINGS
)
if(CMAKE_CXX_COMPILER_ID MATCHES "Clang")
    target_compile_options(QobearCore PRIVATE /O2 /EHsc /utf-8)
elseif(MSVC)
    target_compile_options(QobearCore PRIVATE /O2 /EHsc /bigobj /utf-8)
endif()
target_link_libraries(QobearCore PRIVATE
    mbedtls
    mbedx509
    mbedcrypto
    fmt::fmt
    ws2_32
    iphlpapi
    fwpuclnt
    wininet
    setupapi
    cfgmgr32
    rpcrt4
    wtsapi32
    crypt32
    bcrypt
    ncrypt
    secur32
    shlwapi
    ole32
    advapi32
    shell32
    userenv
)

add_executable(qobear_profile_check "${ANDROID_CPP}/profile_check.cpp" ${OVPN_SOURCES})
target_include_directories(qobear_profile_check PRIVATE
    "${ANDROID_CPP}"
    "${CORE}"
    "${DEPS}/asio-asio-1-30-2/asio/include"
    "${DEPS}/lz4-1.10.0/lib"
    ${WIN_EXTRA_INCLUDES}
)
target_compile_definitions(qobear_profile_check PRIVATE
    WIN32_LEAN_AND_MEAN
    NOMINMAX
    _WIN32_WINNT=0x0A00
    USE_ASIO
    ASIO_STANDALONE
    USE_MBEDTLS
    HAVE_LZ4
    _CRT_SECURE_NO_WARNINGS
)
if(CMAKE_CXX_COMPILER_ID MATCHES "Clang")
    target_compile_options(qobear_profile_check PRIVATE /O2 /EHsc /utf-8)
elseif(MSVC)
    target_compile_options(qobear_profile_check PRIVATE /O2 /EHsc /bigobj /utf-8)
endif()
target_link_libraries(qobear_profile_check PRIVATE
    mbedtls
    mbedx509
    mbedcrypto
    fmt::fmt
    ws2_32
    iphlpapi
    fwpuclnt
    wininet
    setupapi
    cfgmgr32
    rpcrt4
    wtsapi32
    crypt32
    bcrypt
    ncrypt
    secur32
    shlwapi
    ole32
    advapi32
    shell32
    userenv
)

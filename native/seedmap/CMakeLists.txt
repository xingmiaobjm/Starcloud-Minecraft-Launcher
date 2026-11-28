cmake_minimum_required(VERSION 3.20)
project(seedmap C)

set(CUBIOMES_DIR "${CMAKE_CURRENT_SOURCE_DIR}/../../third_party/cubiomes")

add_library(seedmap SHARED
    seedmap_api.c
    ${CUBIOMES_DIR}/biomes.c
    ${CUBIOMES_DIR}/biomenoise.c
    ${CUBIOMES_DIR}/finders.c
    ${CUBIOMES_DIR}/generator.c
    ${CUBIOMES_DIR}/layers.c
    ${CUBIOMES_DIR}/noise.c
    ${CUBIOMES_DIR}/quadbase.c
    ${CUBIOMES_DIR}/util.c
)

target_include_directories(seedmap PRIVATE ${CUBIOMES_DIR})
# Cubiomes 依赖 Java 风格的补码有符号溢出语义；MSVC 不支持 -fwrapv。
if (MSVC)
    target_compile_options(seedmap PRIVATE /O2 /utf-8)
else()
    target_compile_options(seedmap PRIVATE -O2 -fwrapv -fvisibility=hidden)
endif()
set_target_properties(seedmap PROPERTIES C_STANDARD 99)

if (NOT WIN32)
    target_link_libraries(seedmap PRIVATE m)
endif()

// Seed map native ABI：把 Cubiomes 的群系生成包成稳定 C 接口。
// 只暴露纯数据（群系 id / 版本名），渲染与 PNG 编码留在托管侧。
// Cubiomes 为 MIT；见 third_party/cubiomes/LICENSE。

#include <stdint.h>
#include <stdlib.h>

#include "generator.h"
#include "finders.h"
#include "util.h"

#if defined(_WIN32)
#define SC_EXPORT __declspec(dllexport)
#else
#define SC_EXPORT __attribute__((visibility("default")))
#endif

SC_EXPORT int sc_seedmap_api_version(void)
{
    return 1;
}

SC_EXPORT int sc_seedmap_mc_count(void)
{
    return (int)MC_NEWEST + 1;
}

SC_EXPORT const char *sc_seedmap_mc_name(int mc)
{
    if (mc < 0 || mc > (int)MC_NEWEST) return NULL;
    return mc2str(mc);
}

/// 256 个群系 id 的 RGB 表（每项 3 字节），由 Cubiomes 官方配色生成。
SC_EXPORT void sc_seedmap_biome_colors(uint8_t *rgb)
{
    if (!rgb) return;
    unsigned char colors[256][3];
    initBiomeColors(colors);
    for (int i = 0; i < 256; i++)
    {
        rgb[i * 3 + 0] = colors[i][0];
        rgb[i * 3 + 1] = colors[i][1];
        rgb[i * 3 + 2] = colors[i][2];
    }
}

// 选 Cubiomes 支持的采样尺度：不超过请求的 blocksPerPixel。
static int choose_scale(int blocksPerPixel)
{
    if (blocksPerPixel >= 256) return 256;
    if (blocksPerPixel >= 64) return 64;
    if (blocksPerPixel >= 16) return 16;
    if (blocksPerPixel >= 4) return 4;
    return 1;
}

// 负数坐标按 floor 对齐，避免 C 截断向零导致视口偏移。
static int floor_div(int a, int b)
{
    return a >= 0 ? a / b : -((-a + b - 1) / b);
}

/// 生成一个区块视口的群系 id。
/// x/z 为方块坐标（按 scale 对齐由调用方保证）；w/h 为输出像素数。
/// out 长度必须 >= w*h。返回 0 成功。
SC_EXPORT int sc_seedmap_biomes(int mc, int64_t seed, int dim, int scale,
                                int x, int z, int w, int h, int16_t *out)
{
    if (!out || w <= 0 || h <= 0) return -1;
    if (mc < 0 || mc > (int)MC_NEWEST) return -1;
    if (dim != DIM_OVERWORLD && dim != DIM_NETHER && dim != DIM_END) return -1;

    int s = choose_scale(scale);
    Generator g;
    setupGenerator(&g, mc, 0);
    applySeed(&g, dim, (uint64_t)seed);

    Range r;
    r.scale = s;
    r.x = floor_div(x, s);
    r.z = floor_div(z, s);
    r.sx = w;
    r.sy = 1; // 2D 群系切片
    r.sz = h;

    int *cache = allocCache(&g, r);
    if (!cache) return -2;

    int err = genBiomes(&g, cache, r);
    if (err)
    {
        free(cache);
        return -3;
    }

    for (int i = 0; i < w * h; i++)
        out[i] = (int16_t)cache[i];

    free(cache);
    return 0;
}

/// 单点群系 id（方块坐标，scale 1）。
SC_EXPORT int sc_seedmap_biome_at(int mc, int64_t seed, int dim, int x, int z)
{
    if (mc < 0 || mc > (int)MC_NEWEST) return -1;
    Generator g;
    setupGenerator(&g, mc, 0);
    applySeed(&g, dim, (uint64_t)seed);
    return getBiomeAt(&g, 1, x, 0, z);
}

/// 出生点估算（方块坐标）。
SC_EXPORT int sc_seedmap_spawn(int mc, int64_t seed, int *x, int *z)
{
    if (!x || !z || mc < 0 || mc > (int)MC_NEWEST) return -1;
    Generator g;
    setupGenerator(&g, mc, 0);
    applySeed(&g, DIM_OVERWORLD, (uint64_t)seed);
    Pos p = getSpawn(&g);
    *x = p.x;
    *z = p.z;
    return 0;
}

typedef struct ScStructure
{
    int32_t kind;
    int32_t x;
    int32_t z;
} ScStructure;

/// 查询视口内的结构尝试点（只做群系可行性，不做方块级地表判定）。
/// kindMask 按 StructureType 位掩码；返回写入数量（达到 max 时截断）。
SC_EXPORT int sc_seedmap_structures(int mc, int64_t seed, int dim,
                                    int x0, int z0, int x1, int z1,
                                    int kindMask, ScStructure *out, int max)
{
    if (!out || max <= 0) return -1;
    if (mc < 0 || mc > (int)MC_NEWEST) return -1;
    if (x1 < x0) { int t = x0; x0 = x1; x1 = t; }
    if (z1 < z0) { int t = z0; z0 = z1; z1 = t; }

    Generator g;
    setupGenerator(&g, mc, 0);
    applySeed(&g, dim, (uint64_t)seed);

    int count = 0;
    for (int type = 0; type < FEATURE_NUM; type++)
    {
        if (type == Feature) continue;
        if (!(kindMask & (1 << type))) continue;

        StructureConfig sc;
        if (!getStructureConfig(type, mc, &sc)) continue;
        if (sc.dim != dim) continue;

        int regionBlocks = sc.regionSize * 16;
        if (regionBlocks <= 0) continue;
        int rx0 = floor_div(x0, regionBlocks);
        int rx1 = floor_div(x1, regionBlocks);
        int rz0 = floor_div(z0, regionBlocks);
        int rz1 = floor_div(z1, regionBlocks);

        for (int rx = rx0; rx <= rx1; rx++)
        {
            for (int rz = rz0; rz <= rz1; rz++)
            {
                Pos p;
                if (!getStructurePos(type, mc, (uint64_t)seed, rx, rz, &p)) continue;
                if (p.x < x0 || p.x > x1 || p.z < z0 || p.z > z1) continue;
                if (!isViableStructurePos(type, &g, p.x, p.z, 0)) continue;
                if (count >= max) return count;
                out[count].kind = type;
                out[count].x = p.x;
                out[count].z = p.z;
                count++;
            }
        }
    }
    return count;
}

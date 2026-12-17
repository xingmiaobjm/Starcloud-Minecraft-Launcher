namespace Starcloud.SeedMap;

/// <summary>史莱姆区块判定（与游戏内区块随机数公式一致，使用种子低 32 位）。</summary>
public static class SeedMapSlime
{
    public static int Seed32(long seed) => unchecked((int)seed);

    public static bool IsSlimeChunk(int chunkX, int chunkZ, int seed32)
    {
        var v = unchecked(
            chunkX * chunkX * 0x4c1906 +
            chunkX * 0x5ac0db +
            chunkZ * chunkZ * 0x4307a7 +
            chunkZ * 0x5f24f +
            0x3ad8025f);
        return unchecked((v ^ seed32) % 10) == 0;
    }
}

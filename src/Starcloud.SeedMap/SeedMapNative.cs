using System.Reflection;
using System.Runtime.InteropServices;

namespace Starcloud.SeedMap;

/// <summary>种子地图原生引擎（libseedmap.so，Cubiomes MIT）的 P/Invoke 入口。</summary>
public static class SeedMapNative
{
    private const string Lib = "seedmap";
    private static string? _libraryPath;
    private static bool _resolverSet;

    /// <summary>
    /// 指定模块里的 libseedmap.so；必须在第一次 P/Invoke 前调用。
    /// 路径为空/加载失败时回退到 APK 内置库。
    /// </summary>
    public static void Configure(string? libraryPath)
    {
        _libraryPath = libraryPath;
        if (_resolverSet) return;
        try
        {
            NativeLibrary.SetDllImportResolver(typeof(SeedMapNative).Assembly, Resolve);
            _resolverSet = true;
        }
        catch
        {
            // 已有解析器或运行时不允许，回退默认。
        }
    }

    private static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!string.Equals(name, Lib, StringComparison.Ordinal)) return IntPtr.Zero;
        var path = _libraryPath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return IntPtr.Zero;
        try
        {
            return NativeLibrary.Load(path);
        }
        catch
        {
            return IntPtr.Zero;
        }
    }

    [DllImport(Lib, EntryPoint = "sc_seedmap_api_version")]
    public static extern int ApiVersion();

    [DllImport(Lib, EntryPoint = "sc_seedmap_mc_count")]
    public static extern int VersionCount();

    [DllImport(Lib, EntryPoint = "sc_seedmap_mc_name")]
    public static extern IntPtr VersionName(int mc);

    [DllImport(Lib, EntryPoint = "sc_seedmap_biome_at")]
    public static extern int BiomeAt(int mc, long seed, int dim, int x, int z);

    [DllImport(Lib, EntryPoint = "sc_seedmap_biomes")]
    public static extern int Biomes(int mc, long seed, int dim, int scale,
        int x, int z, int w, int h, short[] output);

    /// <summary>256 个群系 id 的 RGB 表（768 字节）。</summary>
    [DllImport(Lib, EntryPoint = "sc_seedmap_biome_colors")]
    public static extern void BiomeColors(byte[] rgb);

    [StructLayout(LayoutKind.Sequential)]
    public struct NativeStructure
    {
        public int Kind;
        public int X;
        public int Z;
    }

    [DllImport(Lib, EntryPoint = "sc_seedmap_structures")]
    public static extern int Structures(int mc, long seed, int dim,
        int x0, int z0, int x1, int z1, int kindMask,
        [Out] NativeStructure[] output, int max);

    [DllImport(Lib, EntryPoint = "sc_seedmap_spawn")]
    public static extern int Spawn(int mc, long seed, out int x, out int z);
}

using System.Text.Json;
using Starcloud.Stellaria.Kernel.Contracts;
using Starcloud.Core.Services.Loaders;
using Xunit;

namespace Starcloud.Core.Tests;

public class SecondGenerationLoaderDetectorTests
{
    private static string MakeRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "sc-loader-v2-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        return root;
    }

    private static void WriteVersion(string dotMc, string id, object json)
    {
        var dir = Path.Combine(dotMc, "versions", id);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, id + ".json"), JsonSerializer.Serialize(json));
    }

    private static void WriteMmcPack(string dir, object json)
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "mmc-pack.json"), JsonSerializer.Serialize(json));
    }

    [Fact]
    public void Fabric_profile_识别出加载器与版本()
    {
        var root = MakeRoot();
        try
        {
            WriteVersion(root, "1.20.1", new
            {
                id = "1.20.1",
                mainClass = "net.minecraft.client.main.Main",
            });
            WriteVersion(root, "fabric-loader-0.15.11-1.20.1", new
            {
                id = "fabric-loader-0.15.11-1.20.1",
                inheritsFrom = "1.20.1",
                mainClass = "net.fabricmc.loader.impl.launch.knot.KnotClient",
                arguments = new
                {
                    game = Array.Empty<object>(),
                    jvm = new[] { "-DFabricMcEmu= net.minecraft.client.main.Main " },
                },
                libraries = new[]
                {
                    new { name = "net.fabricmc:fabric-loader:0.15.11" },
                    new { name = "net.fabricmc:intermediary:1.20.1" },
                },
            });

            var info = new SecondGenerationLoaderDetector().Detect(root, "fabric-loader-0.15.11-1.20.1");
            Assert.Equal(LoaderKinds.Fabric, info.Kind);
            Assert.Equal("1.20.1", info.McVersion);
            Assert.Equal("0.15.11", info.LoaderVersion);
            Assert.Contains(LoaderKinds.Fabric, info.Kinds);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void NeoForge_1_20_1_的_forge_坐标不会被判成_Forge()
    {
        var root = MakeRoot();
        try
        {
            WriteVersion(root, "1.20.1-neoforge-47.1.106", new
            {
                id = "1.20.1-neoforge-47.1.106",
                inheritsFrom = "1.20.1",
                mainClass = "cpw.mods.bootstraplauncher.BootstrapLauncher",
                arguments = new
                {
                    game = new[]
                    {
                        "--launchTarget", "forgeclient",
                        "--fml.forgeVersion", "47.1.106",
                        "--fml.mcVersion", "1.20.1",
                        "--fml.forgeGroup", "net.neoforged",
                    },
                },
                libraries = new[]
                {
                    new { name = "net.neoforged:forge:1.20.1-47.1.106" },
                    new { name = "net.neoforged:fmlloader:1.20.1-47.1.106" },
                },
            });

            var info = new SecondGenerationLoaderDetector().Detect(root, "1.20.1-neoforge-47.1.106");
            Assert.Equal(LoaderKinds.NeoForge, info.Kind);
            Assert.Equal("1.20.1", info.McVersion);
            Assert.Equal("47.1.106", info.LoaderVersion);
            Assert.DoesNotContain(LoaderKinds.Forge, info.Kinds);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void 新版NeoForge_用neoForgeVersion与fml_startup主类()
    {
        var root = MakeRoot();
        try
        {
            WriteVersion(root, "neoforge-26.2.0.88", new
            {
                id = "neoforge-26.2.0.88",
                inheritsFrom = "26.2",
                mainClass = "net.neoforged.fml.startup.Client",
                arguments = new
                {
                    game = new[]
                    {
                        "--fml.neoForgeVersion", "26.2.0.88",
                        "--fml.mcVersion", "26.2",
                    },
                },
                libraries = new[]
                {
                    new { name = "net.neoforged.fancymodloader:loader:11.0.16" },
                    new { name = "net.neoforged:bus:8.0.5" },
                },
            });

            var info = new SecondGenerationLoaderDetector().Detect(root, "neoforge-26.2.0.88");
            Assert.Equal(LoaderKinds.NeoForge, info.Kind);
            Assert.Equal("26.2", info.McVersion);
            Assert.Equal("26.2.0.88", info.LoaderVersion);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void 副本目录后缀不会被当成MC版本()
    {
        var root = MakeRoot();
        try
        {
            WriteVersion(root, "1.20.1-2", new
            {
                id = "1.20.1-2",
                mainClass = "net.minecraft.client.main.Main",
            });

            var info = new SecondGenerationLoaderDetector().Detect(root, "1.20.1-2");
            Assert.Equal(LoaderKinds.Vanilla, info.Kind);
            Assert.Equal("1.20.1", info.McVersion);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Forge_1_12_2_从_minecraftArguments_取_tweakClass()
    {
        var root = MakeRoot();
        try
        {
            WriteVersion(root, "1.12.2", new
            {
                id = "1.12.2",
                mainClass = "net.minecraft.client.main.Main",
                minecraftArguments = "--username ${auth_player_name}",
            });
            WriteVersion(root, "1.12.2-forge-14.23.5.2859", new
            {
                id = "1.12.2-forge-14.23.5.2859",
                inheritsFrom = "1.12.2",
                mainClass = "net.minecraft.launchwrapper.Launch",
                minecraftArguments = "--username ${auth_player_name} --tweakClass net.minecraftforge.fml.common.launcher.FMLTweaker",
                libraries = new[]
                {
                    new { name = "net.minecraftforge:forge:1.12.2-14.23.5.2859" },
                    new { name = "net.minecraft:launchwrapper:1.12" },
                },
            });

            var info = new SecondGenerationLoaderDetector().Detect(root, "1.12.2-forge-14.23.5.2859");
            Assert.Equal(LoaderKinds.Forge, info.Kind);
            Assert.Equal("1.12.2", info.McVersion);
            Assert.Equal("14.23.5.2859", info.LoaderVersion);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void LegacyFabric_优先于_Fabric()
    {
        var root = MakeRoot();
        try
        {
            WriteVersion(root, "fabric-loader-0.20.1-1.8.9", new
            {
                id = "fabric-loader-0.20.1-1.8.9",
                inheritsFrom = "1.8.9",
                mainClass = "net.fabricmc.loader.impl.launch.knot.KnotClient",
                libraries = new[]
                {
                    new { name = "net.legacyfabric:intermediary:1.8.9" },
                    new { name = "net.fabricmc:fabric-loader:0.20.1" },
                },
            });

            var info = new SecondGenerationLoaderDetector().Detect(root, "fabric-loader-0.20.1-1.8.9");
            Assert.Equal(LoaderKinds.LegacyFabric, info.Kind);
            Assert.Equal("1.8.9", info.McVersion);
            Assert.Equal("0.20.1", info.LoaderVersion);
            Assert.Contains(LoaderKinds.Fabric, info.Kinds);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Quilt_带_Fabric_库时仍以_Quilt_为主()
    {
        var root = MakeRoot();
        try
        {
            WriteVersion(root, "quilt-loader-0.20.0-1.20.1", new
            {
                id = "quilt-loader-0.20.0-1.20.1",
                inheritsFrom = "1.20.1",
                mainClass = "org.quiltmc.loader.impl.launch.knot.KnotClient",
                libraries = new[]
                {
                    new { name = "org.quiltmc:quilt-loader:0.20.0" },
                    new { name = "net.fabricmc:intermediary:1.20.1" },
                },
            });

            var info = new SecondGenerationLoaderDetector().Detect(root, "quilt-loader-0.20.0-1.20.1");
            Assert.Equal(LoaderKinds.Quilt, info.Kind);
            Assert.Equal("1.20.1", info.McVersion);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Forge加OptiFine_是混合实例_主加载器为Forge()
    {
        var root = MakeRoot();
        try
        {
            WriteVersion(root, "1.12.2-forge-optifine", new
            {
                id = "1.12.2-forge-optifine",
                mainClass = "net.minecraft.launchwrapper.Launch",
                minecraftArguments = "--tweakClass net.minecraftforge.fml.common.launcher.FMLTweaker --tweakClass optifine.OptiFineTweaker",
                libraries = new[]
                {
                    new { name = "net.minecraftforge:forge:1.12.2-14.23.5.2859" },
                    new { name = "optifine:OptiFine:1.12.2_HD_U_G5" },
                },
            });

            var info = new SecondGenerationLoaderDetector().Detect(root, "1.12.2-forge-optifine");
            Assert.Equal(LoaderKinds.Forge, info.Kind);
            Assert.Contains(LoaderKinds.OptiFine, info.Kinds);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void mmc_pack_在实例根目录也能识别()
    {
        var root = MakeRoot();
        try
        {
            var dotMc = Path.Combine(root, ".minecraft");
            Directory.CreateDirectory(dotMc);
            WriteMmcPack(root, new
            {
                components = new[]
                {
                    new { uid = "net.minecraft", version = "1.21.1" },
                    new { uid = "net.neoforged", version = "21.1.100" },
                },
            });

            var info = new SecondGenerationLoaderDetector().Detect(dotMc, "Prism 导入实例");
            Assert.Equal(LoaderKinds.NeoForge, info.Kind);
            Assert.Equal("1.21.1", info.McVersion);
            Assert.Equal("21.1.100", info.LoaderVersion);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void 无文件时按_id_回退_并映射_NeoForge版本()
    {
        var root = MakeRoot();
        try
        {
            var info = new SecondGenerationLoaderDetector().ResolveFromId("neoforge-20.4.237");
            Assert.Equal(LoaderKinds.NeoForge, info.Kind);
            Assert.Equal("1.20.4", info.McVersion);
            Assert.Equal("20.4.237", info.LoaderVersion);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void 旧版Forge_id_能取到MC版本()
    {
        var info = new SecondGenerationLoaderDetector().ResolveFromId("1.7.10-Forge10.13.4.1614-1.7.10");
        Assert.Equal(LoaderKinds.Forge, info.Kind);
        Assert.Equal("1.7.10", info.McVersion);
    }
}

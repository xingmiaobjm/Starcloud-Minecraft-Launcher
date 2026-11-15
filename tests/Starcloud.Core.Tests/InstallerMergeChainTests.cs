using System.Text.Json;
using Starcloud.Core.Models;
using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.Core.Tests;

public class InstallerMergeChainTests
{
    [Fact]
    public async Task LoadVersion_多层继承保留父链资源参数与jar回退()
    {
        var root = Path.Combine(Path.GetTempPath(), "sc-merge-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Write(root, "1.20.1", new
            {
                id = "1.20.1",
                mainClass = "net.minecraft.client.main.Main",
                assets = "5",
                assetIndex = new { id = "5", url = "https://example/5.json" },
                downloads = new { client = new { url = "https://example/client.jar", sha1 = "x", size = 1 } },
                arguments = new
                {
                    game = new[] { "--username", "${auth_player_name}" },
                    jvm = new[] { "-Dparent=true" },
                },
                libraries = new[] { new { name = "net.minecraft:client:1.20.1" } },
            });
            Write(root, "1.20.1-forge", new
            {
                id = "1.20.1-forge",
                inheritsFrom = "1.20.1",
                mainClass = "cpw.mods.bootstraplauncher.BootstrapLauncher",
                arguments = new
                {
                    game = new[] { "--launchTarget", "forgeclient" },
                    jvm = new[] { "-Dchild=true" },
                },
                libraries = new[] { new { name = "net.minecraftforge:fmlloader:1.20.1-47.4.28" } },
            });

            var settings = new LauncherSettings { DotMinecraft = root };
            var installer = new InstallerService(new DownloadService(() => settings));
            var merged = await installer.LoadVersionAsync(root, "1.20.1-forge");

            Assert.Equal("cpw.mods.bootstraplauncher.BootstrapLauncher", merged.MainClass);
            Assert.Equal("5", merged.Assets);
            Assert.Equal("1.20.1", merged.Jar);
            Assert.Contains(merged.Libraries, l => l.Name == "net.minecraftforge:fmlloader:1.20.1-47.4.28");
            Assert.Contains(merged.Libraries, l => l.Name == "net.minecraft:client:1.20.1");
            Assert.Contains("--launchTarget", merged.Arguments!.Game.Select(a => a.Value.GetString()));
            Assert.Contains("--username", merged.Arguments!.Game.Select(a => a.Value.GetString()));
            Assert.Contains("-Dchild=true", merged.Arguments.Jvm.Select(a => a.Value.GetString()));
            Assert.Contains("-Dparent=true", merged.Arguments.Jvm.Select(a => a.Value.GetString()));
        }
        finally { Directory.Delete(root, true); }
    }

    private static void Write(string root, string id, object json)
    {
        var dir = Path.Combine(root, "versions", id);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, id + ".json"), JsonSerializer.Serialize(json));
    }
}

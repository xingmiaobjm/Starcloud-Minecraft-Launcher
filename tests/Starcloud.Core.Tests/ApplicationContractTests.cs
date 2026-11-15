using System.Text.Json;
using Starcloud.Core.Application.Services;
using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.Core.Tests;

public class ApplicationContractTests
{
    private static (string Root, LauncherSettings Settings) MakeRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "sc-contract-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        return (root, new LauncherSettings { DotMinecraft = root });
    }

    [Fact]
    public void VersionInstallCoordinator_委托实例检查与副本命名()
    {
        var (root, settings) = MakeRoot();
        try
        {
            var dir = Path.Combine(root, "versions", "1.20.1");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "1.20.1.json"), "{}");
            var download = new DownloadService(() => settings);
            var installer = new InstallerService(download);
            var coordinator = new VersionInstallCoordinator(() => settings, installer,
                new ForgeInstallerService(download, new JavaService(download)));

            Assert.True(coordinator.IsInstalled(root, "1.20.1"));
            Assert.Equal(1, coordinator.CountInstalledCopies(root, "1.20.1"));
            Assert.Equal("1.20.1-2", coordinator.NextInstanceId(root, "1.20.1"));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void LoaderOptionCatalog_缓存读取不联网()
    {
        var (root, settings) = MakeRoot();
        try
        {
            var path = Path.Combine(root, "cache", "loaders", "forge-1.20.1.json");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(new[]
            {
                new LoaderBuild("47.4.28", "推荐", true),
            }));
            var catalog = new LoaderOptionCatalog(() => settings,
                new ForgeInstallerService(new DownloadService(() => settings),
                    new JavaService(new DownloadService(() => settings))),
                new FabricService(new DownloadService(() => settings)));

            var options = catalog.ReadCached("1.20.1");
            var forge = Assert.Single(options, o => o.Kind == "forge");
            Assert.Equal("47.4.28", Assert.Single(forge.Builds!).Version);
            Assert.Null(options.Single(o => o.Kind == "fabric").Builds);
        }
        finally { Directory.Delete(root, true); }
    }
}

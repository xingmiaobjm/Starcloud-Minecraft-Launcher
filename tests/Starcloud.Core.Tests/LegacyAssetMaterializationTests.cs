using Starcloud.Core.Models;
using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.Core.Tests;

public class LegacyAssetMaterializationTests
{
    [Fact]
    public void virtual_资源按原名复制并跳过已存在文件()
    {
        var root = Path.Combine(Path.GetTempPath(), "sc-legacy-assets-" + Guid.NewGuid().ToString("N")[..8]);
        var objects = Path.Combine(root, "objects");
        var dest = Path.Combine(root, "virtual", "legacy");
        Directory.CreateDirectory(Path.Combine(objects, "aa"));
        try
        {
            File.WriteAllText(Path.Combine(objects, "aa", "aabb"), "sound");
            var index = new Dictionary<string, AssetObject>
            {
                ["minecraft/sounds/note.ogg"] = new() { Hash = "aabb", Size = 5 },
            };

            InstallerService.MaterializeLegacyAssets(index, objects, dest);

            var target = Path.Combine(dest, "minecraft", "sounds", "note.ogg");
            Assert.True(File.Exists(target));
            Assert.Equal("sound", File.ReadAllText(target));

            // 第二次调用不应破坏/重写文件
            InstallerService.MaterializeLegacyAssets(index, objects, dest);
            Assert.Equal("sound", File.ReadAllText(target));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void 资源名越界不会写出目标目录()
    {
        var root = Path.Combine(Path.GetTempPath(), "sc-legacy-assets-" + Guid.NewGuid().ToString("N")[..8]);
        var objects = Path.Combine(root, "objects");
        var dest = Path.Combine(root, "resources");
        Directory.CreateDirectory(Path.Combine(objects, "bb"));
        try
        {
            File.WriteAllText(Path.Combine(objects, "bb", "bbcc"), "x");
            var index = new Dictionary<string, AssetObject>
            {
                ["../outside.txt"] = new() { Hash = "bbcc", Size = 1 },
            };

            InstallerService.MaterializeLegacyAssets(index, objects, dest);

            Assert.False(File.Exists(Path.Combine(root, "outside.txt")));
        }
        finally { Directory.Delete(root, true); }
    }
}

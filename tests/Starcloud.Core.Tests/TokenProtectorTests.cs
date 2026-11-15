using System.Text;
using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.Core.Tests;

public sealed class TokenProtectorTests
{
    [Fact]
    public void Portable_encryption_roundtrips_without_exposing_the_token()
    {
        var root = Path.Combine(Path.GetTempPath(), "starcloud-token-" + Guid.NewGuid().ToString("N"));
        var previous = TokenProtector.KeyFileOverride;
        TokenProtector.KeyFileOverride = Path.Combine(root, "token.key");
        try
        {
            var token = "refresh-token-中文-" + Guid.NewGuid().ToString("N");
            var stored = TokenProtector.ProtectPortable(token);

            Assert.StartsWith("aesgcm:", stored);
            Assert.DoesNotContain(token, stored);
            Assert.Equal(token, TokenProtector.Unprotect(stored));
            Assert.True(File.Exists(Path.Combine(root, "token.key")));
        }
        finally
        {
            TokenProtector.KeyFileOverride = previous;
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Legacy_plain_entries_remain_readable_for_migration()
    {
        var token = "legacy-token-" + Guid.NewGuid().ToString("N");
        var legacy = "plain:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(token));

        Assert.Equal(token, TokenProtector.Unprotect(legacy));
    }
}

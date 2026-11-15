using System.Security.Cryptography;
using System.Text;

namespace Starcloud.Core.Services;

/// <summary>
/// 登录令牌的本地保护。
/// <para>Windows 用 DPAPI（CurrentUser）；其它平台用 AES-GCM，密钥文件仅当前用户可读
/// （Unix 0600）。旧版本写入的 <c>plain:</c> 仍可读取，下一次保存会自动迁移。</para>
/// </summary>
internal static class TokenProtector
{
    private const string DpapiPrefix = "dpapi:";
    private const string AesPrefix = "aesgcm:";
    private const string PlainPrefix = "plain:";
    private const int KeySize = 32;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private static readonly object KeyGate = new();
    private static string _keyFile = Path.Combine(LauncherPaths.DataDir, "token.key");

    /// <summary>测试或宿主可替换密钥位置；生产默认在数据目录。</summary>
    internal static string KeyFileOverride { get => _keyFile; set => _keyFile = value; }

    public static string Protect(string plain)
    {
        var bytes = Encoding.UTF8.GetBytes(plain);
        if (OperatingSystem.IsWindows())
        {
            try
            {
                var encrypted = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
                return DpapiPrefix + Convert.ToBase64String(encrypted);
            }
            catch (CryptographicException)
            {
                // 用户配置损坏或 DPAPI 不可用时退回可移植加密，而不是明文。
            }
        }
        return ProtectPortable(plain);
    }

    internal static string ProtectPortable(string plain) =>
        AesPrefix + Convert.ToBase64String(Encrypt(Encoding.UTF8.GetBytes(plain)));

    public static string? Unprotect(string stored)
    {
        try
        {
            if (stored.StartsWith(DpapiPrefix, StringComparison.Ordinal))
            {
                if (!OperatingSystem.IsWindows()) return null;
                var bytes = ProtectedData.Unprotect(
                    Convert.FromBase64String(stored[DpapiPrefix.Length..]), null, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(bytes);
            }
            if (stored.StartsWith(AesPrefix, StringComparison.Ordinal))
                return Encoding.UTF8.GetString(Decrypt(Convert.FromBase64String(stored[AesPrefix.Length..])));
            if (stored.StartsWith(PlainPrefix, StringComparison.Ordinal))
                return Encoding.UTF8.GetString(Convert.FromBase64String(stored[PlainPrefix.Length..]));
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or IOException)
        {
            // 损坏或缺少密钥时按“无凭据”处理，由上层重新登录。
        }
        return null;
    }

    private static byte[] Encrypt(byte[] plain)
    {
        var key = GetKey();
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var cipher = new byte[plain.Length];
        var tag = new byte[TagSize];
        using (var aes = new AesGcm(key, TagSize)) aes.Encrypt(nonce, plain, cipher, tag);
        var payload = new byte[NonceSize + TagSize + cipher.Length];
        nonce.CopyTo(payload, 0);
        tag.CopyTo(payload, NonceSize);
        cipher.CopyTo(payload, NonceSize + TagSize);
        return payload;
    }

    private static byte[] Decrypt(byte[] payload)
    {
        if (payload.Length < NonceSize + TagSize) throw new CryptographicException("令牌数据不完整。");
        var key = GetKey();
        var plain = new byte[payload.Length - NonceSize - TagSize];
        using (var aes = new AesGcm(key, TagSize))
            aes.Decrypt(payload.AsSpan(0, NonceSize), payload.AsSpan(NonceSize + TagSize),
                payload.AsSpan(NonceSize, TagSize), plain);
        return plain;
    }

    private static byte[] GetKey()
    {
        if (TryReadKey(out var existing)) return existing;
        lock (KeyGate)
        {
            if (TryReadKey(out existing)) return existing;
            Directory.CreateDirectory(Path.GetDirectoryName(_keyFile)!);
            var key = RandomNumberGenerator.GetBytes(KeySize);
            try
            {
                using var stream = OpenKeyFile();
                stream.Write(key);
            }
            catch (IOException) when (TryReadKey(out existing))
            {
                // 另一个进程刚刚创建了密钥。
                return existing;
            }
            return key;
        }
    }

    private static bool TryReadKey(out byte[] key)
    {
        key = [];
        try
        {
            if (!File.Exists(_keyFile)) return false;
            var bytes = File.ReadAllBytes(_keyFile);
            if (bytes.Length != KeySize) return false;
            key = bytes;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static FileStream OpenKeyFile()
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
        };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(_keyFile, options);
    }
}

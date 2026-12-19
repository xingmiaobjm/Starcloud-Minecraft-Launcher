namespace Starcloud.Core.Services;

/// <summary>令牌存储共用的读取语义：超期或解密失败即清除条目并返回 false。</summary>
internal static class TokenStoreRead
{
    public static bool TryUnprotectOrRemove<T>(IDictionary<string, T> all, string uuid, T entry,
        Func<T, string> encryptedToken, Func<T, DateTime> savedAt, DateTime now, TimeSpan lifetime,
        Action save, out string token)
    {
        token = "";
        if (now - savedAt(entry) > lifetime)
        {
            all.Remove(uuid);
            save();
            return false;
        }
        var plain = TokenProtector.Unprotect(encryptedToken(entry));
        if (string.IsNullOrEmpty(plain))
        {
            all.Remove(uuid);
            save();
            return false;
        }
        token = plain;
        return true;
    }
}

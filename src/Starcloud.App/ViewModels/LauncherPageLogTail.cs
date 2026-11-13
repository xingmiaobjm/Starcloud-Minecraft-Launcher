using System.Text;

namespace Starcloud.App.ViewModels;

/// <summary>Bounded UTF-8 tail reads; never scans a live log from the beginning.</summary>
public static class LauncherPageLogTail
{
    public const int MaxReadBytes = 256 * 1024;
    public sealed record Result(IReadOnlyList<string> Lines, string Stamp, bool Truncated);

    public static Result Read(string path, int lineCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(lineCount);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var length = stream.Length;
        var start = Math.Max(0, length - MaxReadBytes);
        stream.Position = start;
        var bytes = new byte[(int)(length - start)];
        var read = 0;
        while (read < bytes.Length)
        {
            var count = stream.Read(bytes, read, bytes.Length - read);
            if (count == 0) break;
            read += count;
        }
        // Drop the partial first line, including any split UTF-8 code point.
        var offset = 0;
        if (start > 0)
        {
            var newline = Array.IndexOf(bytes, (byte)'\n', 0, read);
            if (newline < 0)
                return new([], $"{path}|{length}|{File.GetLastWriteTimeUtc(path).Ticks}", true);
            offset = newline + 1;
        }
        var text = Encoding.UTF8.GetString(bytes, offset, read - offset).TrimStart('\uFEFF');
        using var reader = new StringReader(text);
        var lines = new Queue<string>(Math.Min(lineCount, 400));
        while (reader.ReadLine() is { } line)
        {
            if (lines.Count == lineCount) lines.Dequeue();
            lines.Enqueue(line);
        }
        return new(lines.ToArray(), $"{path}|{length}|{File.GetLastWriteTimeUtc(path).Ticks}", start > 0);
    }
}

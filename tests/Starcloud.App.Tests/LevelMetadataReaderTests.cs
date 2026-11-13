using System.Buffers.Binary;
using System.Text;
using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.App.Tests;

public sealed class LevelMetadataReaderTests
{
    [Fact]
    public void Named_root_and_metadata_survive_fragmented_stream_reads()
    {
        using var bytes = new MemoryStream();
        using (var writer = new BinaryWriter(bytes, Encoding.UTF8, true))
        {
            Tag(writer, 10, "root");
            Tag(writer, 10, "Data");
            Tag(writer, 8, "LevelName");
            Text(writer, "真实世界");
            Tag(writer, 4, "LastPlayed");
            Span<byte> timestamp = stackalloc byte[8];
            BinaryPrimitives.WriteInt64BigEndian(timestamp, 1700000000123);
            writer.Write(timestamp);
            writer.Write((byte)0); writer.Write((byte)0);
        }
        using var stream = new FragmentedStream(bytes.ToArray());
        var root = Assert.IsType<LevelNbtCompound>(LevelNbtReader.Read(stream));
        Assert.Equal("root", root.Name);
        var data = Assert.IsType<LevelNbtCompound>(root.Get("Data"));
        Assert.Equal("真实世界", Assert.IsType<LevelNbtString>(data.Get("LevelName")).Value);
        Assert.Equal(1700000000123, Assert.IsType<LevelNbtLong>(data.Get("LastPlayed")).Value);
    }
    [Fact]
    public void Truncated_root_name_is_rejected()
    {
        using var stream = new MemoryStream([10, 0, 4, 114]);
        Assert.Throws<EndOfStreamException>(() => LevelNbtReader.Read(stream));
    }
    [Fact]
    public void Negative_array_length_is_rejected()
    {
        using var stream = new MemoryStream([10, 0, 0, 7, 0, 1, 65, 255, 255, 255, 255]);
        Assert.Throws<InvalidDataException>(() => LevelNbtReader.Read(stream));
    }
    private static void Tag(BinaryWriter writer, byte type, string name) { writer.Write(type); Text(writer, name); }
    private static void Text(BinaryWriter writer, string text)
    {
        var utf8 = Encoding.UTF8.GetBytes(text);
        Span<byte> length = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(length, checked((ushort)utf8.Length));
        writer.Write(length); writer.Write(utf8);
    }
    private sealed class FragmentedStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, 1));
        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(buffer.Length, 1)]);
    }
}

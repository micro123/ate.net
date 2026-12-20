using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ate.DataFiles;

internal sealed record Part(string Name, int Bytes, string Sha256);

internal static class DataContainer
{
    internal const long MaxFile = 8L << 30;
    internal const int MaxBlock = 4 << 20;
    internal const int MaxManifest = 8 << 20;
    internal static readonly JsonSerializerOptions Json = new()
    {
        AllowDuplicateProperties = false, MaxDepth = 64, RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(allowIntegerValues:false) }
    };

    internal static T Decode<T>(byte[] bytes) =>
        JsonSerializer.Deserialize<T>(bytes, Json) ?? throw new InvalidDataException("缺少数据");

    internal static void Require(bool valid, string problem = "测试数据索引或区间无效")
    {
        if (!valid) throw new InvalidDataException(problem);
    }

    internal static Part Write(ZipArchive zip, string name, byte[] data)
    {
        Require(data.Length > 0 && data.Length <= (name == "manifest.json" ? MaxManifest : MaxBlock), "数据块过大");
        var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
        using var stream = entry.Open();
        stream.Write(data);
        return new(name, data.Length, Convert.ToHexString(SHA256.HashData(data)));
    }

    // The writer emits one contiguous, seekable, store-only ZIP. Inspect the bounded
    // directory before asking ZipArchive to allocate an entry for each member.
    internal static void CheckDirectory(Stream file)
    {
        Require(file.Length is >= 22 and <= MaxFile, "文件长度不受支持");
        using var reader = new BinaryReader(file, Encoding.ASCII, true);
        long end = file.Length - 22;
        file.Position = end;
        Require(reader.ReadUInt32() == 0x06054b50 && reader.ReadUInt32() == 0, "需要独立测试数据文件");
        long count = reader.ReadUInt16();
        Require(count == reader.ReadUInt16());
        long size = reader.ReadUInt32(), offset = reader.ReadUInt32();
        Require(reader.ReadUInt16() == 0);
        if (count == ushort.MaxValue || offset == uint.MaxValue)
        {
            Require(end >= 76);
            file.Position = end - 20;
            Require(reader.ReadUInt32() == 0x07064b50 && reader.ReadUInt32() == 0 &&
                reader.ReadInt64() == end - 76 && reader.ReadUInt32() == 1);
            end -= 76;
            file.Position = end;
            Require(reader.ReadUInt32() == 0x06064b50 && reader.ReadInt64() == 44);
            reader.ReadUInt32();
            Require(reader.ReadInt64() == 0);
            count = reader.ReadInt64();
            Require(count == reader.ReadInt64());
            size = reader.ReadInt64();
            offset = reader.ReadInt64();
        }
        Require(count is > 0 and <= 131072 && size is > 0 and <= (32 << 20) &&
            offset > 0 && offset == end - size);
        long next = 0;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        file.Position = offset;
        for (int i = 0; i < count; i++)
        {
            Require(reader.ReadUInt32() == 0x02014b50);
            reader.ReadUInt32();
            Require(reader.ReadUInt32() == 0, "不支持加密、压缩或数据描述符");
            reader.ReadUInt32();
            uint crc = reader.ReadUInt32(), length = reader.ReadUInt32();
            Require(length is > 0 and <= MaxManifest && length == reader.ReadUInt32());
            int n = reader.ReadUInt16(), extra = reader.ReadUInt16();
            Require(n is > 0 and <= 128 && reader.ReadUInt32() == 0);
            reader.ReadUInt16();
            uint attributes = reader.ReadUInt32();
            Require(((attributes >> 16) & 0xf000) is 0 or 0x8000 && (attributes & 0x410) == 0);
            long local = reader.ReadUInt32();
            byte[] raw = reader.ReadBytes(n);
            string name = Encoding.ASCII.GetString(raw);
            Require(raw.Length == n && names.Add(name) && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '/') &&
                name.Split('/').All(p => p is not ("" or "." or "..")));
            if (local == uint.MaxValue)
            {
                Require(extra == 12 && reader.ReadUInt16() == 1 && reader.ReadUInt16() == 8);
                local = reader.ReadInt64();
            }
            else Require(extra == 0);
            long resume = file.Position;
            Require(local == next && local < offset);
            file.Position = local;
            Require(reader.ReadUInt32() == 0x04034b50);
            reader.ReadUInt16();
            Require(reader.ReadUInt32() == 0);
            reader.ReadUInt32();
            Require(reader.ReadUInt32() == crc && reader.ReadUInt32() == length && reader.ReadUInt32() == length &&
                reader.ReadUInt16() == n && reader.ReadUInt16() == 0 && raw.AsSpan().SequenceEqual(reader.ReadBytes(n)));
            next = file.Position + length;
            file.Position = resume;
        }
        Require(next == offset && file.Position == end);
    }
}

using SimpleSharp.Core.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ate.Remote;

internal static class Protocol
{
    internal const int FrameLimit = 256 * 1024;
    private static readonly LengthPrefixedFrames Frames = new(FrameLimit, bigEndian: true);
    internal static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false, MaxDepth = 12,
        RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true
    };

    internal static JsonElement Json(object data) => JsonSerializer.SerializeToElement(data, Options);
    internal static T As<T>(this JsonElement element) where T : class =>
        element.Deserialize<T>(Options) ?? throw new JsonException("Empty message");

    internal static async ValueTask<T> Receive<T>(Stream stream, CancellationToken token) where T : class
    {
        byte[] bytes;
        try { bytes = await Frames.ReadAsync(stream, token).ConfigureAwait(false); }
        catch (InvalidDataException) { throw new RemoteError("FrameSize"); }
        return JsonSerializer.Deserialize<T>(bytes, Options) ?? throw new JsonException("Empty message");
    }

    internal static byte[] Encode(object message)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(message, Options);
        if (body.Length > FrameLimit) throw new RemoteError("FrameSize");
        return Frames.Encode(body);
    }

    internal static ValueTask Send(Stream stream, object message, CancellationToken token) =>
        stream.WriteAsync(Encode(message), token);

    internal static bool IsDigest(string? text) =>
        text is { Length:64 } && text.All(c => char.IsAsciiDigit(c) || c is >= 'A' and <= 'F');

    internal static void Require(bool valid, string error)
    {
        if (!valid) throw new RemoteError(error);
    }
}

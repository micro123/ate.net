using SimpleSharp.Core.IO;
using System.Text.Json;

namespace Ate.Collaboration;

// Shared wire contract only. The adapter has no project, filesystem or engine API.
internal sealed record Request(string Name, JsonElement Arguments);
internal sealed record Reply(string[] Tools, JsonElement Result, string? Error);
// Studio passes the bootstrap frame to its HTTP child on private stdin only.
// The child must identify itself before the pipe can carry tool requests.
internal sealed record HttpBootstrap(Guid Instance,Guid Proof,int Port,byte[]? TokenHash,DateTimeOffset? Expiry,
    bool Development=false);
internal sealed record HttpReady(Guid Proof,int Port);
internal static class StudioLink
{
    internal const int DefaultHttpPort = 7463;
    internal static string DevelopmentUrl => HttpOrigin(DefaultHttpPort)+"/mcp";
    internal static bool ValidPort(int port) => port is 0 or >= 1024 and <= 65535;
    internal static string HttpOrigin(int port) => $"http://127.0.0.1:{port}";
    internal sealed class MessageTooLargeException : IOException;
    private const int Limit = 256 << 10;
    private static readonly LengthPrefixedFrames Frames = new(Limit);
    internal static string PipeName(Guid instance) => "ate-studio-" + instance.ToString("N");
    internal static async Task Send<T>(Stream stream, T message, CancellationToken token)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(message);
        if (bytes.Length > Limit) throw new MessageTooLargeException();
        await Frames.WriteAsync(stream, bytes, token, flush: true);
    }

    internal static async Task<T> Receive<T>(Stream stream, CancellationToken token)
    {
        var data = await Frames.ReadAsync(stream, token);
        return JsonSerializer.Deserialize<T>(data,new JsonSerializerOptions
        {
            AllowDuplicateProperties=false, MaxDepth=16, RespectNullableAnnotations=true,
            RespectRequiredConstructorParameters=true, UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
        }) ?? throw new InvalidDataException();
    }
}

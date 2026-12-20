using System.Buffers.Binary;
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
    internal static string PipeName(Guid instance) => "ate-studio-" + instance.ToString("N");
    internal static async Task Send<T>(Stream stream, T message, CancellationToken token)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(message);
        if (bytes.Length > Limit) throw new MessageTooLargeException();
        byte[] prefix = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(prefix, bytes.Length);
        await stream.WriteAsync(prefix,token);
        await stream.WriteAsync(bytes,token);
        await stream.FlushAsync(token);
    }

    internal static async Task<T> Receive<T>(Stream stream, CancellationToken token)
    {
        var prefix = new byte[4];
        await stream.ReadExactlyAsync(prefix,token);
        int size = BinaryPrimitives.ReadInt32LittleEndian(prefix);
        if (size is < 1 or > Limit) throw new InvalidDataException();
        var data = new byte[size];
        await stream.ReadExactlyAsync(data,token);
        return JsonSerializer.Deserialize<T>(data,new JsonSerializerOptions
        {
            AllowDuplicateProperties=false, MaxDepth=16, RespectNullableAnnotations=true,
            RespectRequiredConstructorParameters=true, UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
        }) ?? throw new InvalidDataException();
    }
}

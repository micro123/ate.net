using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

// One outstanding request per worker. This is a local fixture, not a transport for other peers.
internal sealed record Frame(string Kind, double? Value = null, double? Amps = null, double? Power = null, string? Query = null)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false
    };
    internal string Encode() => JsonSerializer.Serialize(this);
    internal static Frame Read(string? line) =>
        line is { Length: > 0 and <= 2048 } && JsonSerializer.Deserialize<Frame>(line, Options) is { Kind.Length: > 0 } frame
            ? frame : throw new InvalidDataException("Expected a simulation message.");

    internal double Number(string kind) =>
        Kind == kind && Value is double n && double.IsFinite(n) ? n :
        throw new InvalidDataException($"Expected numeric {kind}.");
}

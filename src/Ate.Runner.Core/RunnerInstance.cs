using System.Text.Json;

namespace Ate.Runner;

internal sealed class RunnerInstance : IDisposable
{
    private readonly FileStream _lock;
    internal string Storage { get; }
    internal string State { get; }
    internal Guid Id { get; }
    internal Guid BootId { get; } = Guid.NewGuid();
    internal string Pipe => "ate-runner-" + Id.ToString("N");

    internal RunnerInstance(string storage)
    {
        Storage = RunnerPaths.Canonical(storage);
        State = RunnerPaths.State(Storage);
        try { _lock = RunnerPaths.Exclusive(Path.Combine(State, "owner.lock")); }
        catch (IOException e) { throw new IOException("Runner 数据目录已占用或无法独占。", e); }
        try
        {
            string file = Path.Combine(State, "runner.json");
            if (!File.Exists(file)) Durable.Write(file, Guid.NewGuid());
            Id = Durable.Read<Guid>(file);
            if (Id == Guid.Empty) throw new InvalidDataException("实例标识无效。");
        }
        catch { Dispose(); throw; }
    }

    public void Dispose() => _lock.Dispose();
}

internal static class Durable
{
    internal static void Write<T>(string file, T value, bool replace = false)
        => Bytes(file, JsonSerializer.SerializeToUtf8Bytes(value), replace);

    internal static void Bytes(string file, byte[] bytes, bool replace = false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(true);
            }
            File.Move(temporary, file, replace);
        }
        finally { File.Delete(temporary); }
    }

    internal static T Read<T>(string path) => JsonSerializer.Deserialize<T>(
        File.ReadAllBytes(path), RunPackage.Strict) ?? throw new InvalidDataException("实例记录为空。");
}

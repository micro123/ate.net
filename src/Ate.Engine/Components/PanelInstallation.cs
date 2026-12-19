using System.Security.Cryptography;
using System.Text.Json;
using Ate.Visual;
using SimpleSharp.TestEngine;

namespace Ate.Components;

// Shared contracts contain neither a client nor a GUI dependency. These factories must be side-effect free.
internal interface IPanelRuntime
{
    IPanelSession Prepare(PanelInstallation install);
}

internal interface IPanelEditor
{
    Task<PanelControl[]> PreviewAsync(PanelInstallation install, PanelOperation operation, bool pick,
        Action ready, CancellationToken token);
}

internal interface IPanelSession : IAsyncDisposable, ITestScreenshotProvider
{
    const string Provider = "ate.panel";
    string Digest { get; }
    void Bind(Guid run);
    Task<double> ExecuteAsync(TestStepContext context, PanelAction action, double input,
        Dictionary<string,TestValue> evidence, CancellationToken token);
}

// A trusted local installer pins the complete panel distribution independently of all projects and packages.
internal sealed class PanelInstallation
{
    private const string FileName = "panel-simulator.install.json";
    private const string Entry = "Ate.PanelSimulator.exe";
    private sealed record Manifest(string Format, string Host, string GuiDigest, Dictionary<string, InstalledComponentFile> Files);
    private readonly Manifest _manifest;
    internal string DirectoryPath { get; }
    internal string Program => Path.Combine(DirectoryPath, Entry);
    internal string Digest { get; }

    private PanelInstallation(string root, Manifest manifest, string digest) =>
        (DirectoryPath, _manifest, Digest) = (Path.Combine(root, "dc-panel"), manifest, digest);

    internal static PanelInstallation Open(string root, string host, string guiDigest)
    {
        if (!OperatingSystem.IsWindows() || !Environment.UserInteractive)
            throw new InvalidOperationException("直流监视器需要本机 Windows 交互式桌面。");
        var record = Path.Combine(root, FileName);
        if (!File.Exists(record)) throw new InvalidOperationException("请在本机显式安装并启用直流模拟面板。");
        try
        {
            var bytes = InstalledComponentLoader.ReadFile(record, 64 * 1024);
            var pin = JsonSerializer.Deserialize<Manifest>(bytes, RunPackage.Strict);
            if (pin is not { Format: "ATE.NET/DcPanel/1", Files.Count: > 0 and <= 64 } || pin.Host != host ||
                pin.GuiDigest != guiDigest || !pin.Files.ContainsKey(Entry) || !pin.Files.ContainsKey("Ate.PanelSimulator.dll"))
                throw new InvalidDataException();
            var install = new PanelInstallation(root, pin, InstalledComponentLoader.Digest(bytes));
            using var verified = install.LockFiles();
            return install;
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        { throw new InvalidOperationException("直流监视器安装文件或本机启用记录不匹配，请重新安装。"); }
    }

    internal IDisposable LockFiles()
    {
        InstalledComponentLoader.CheckAttributes(DirectoryPath, FileAttributes.Directory);
        var actual = Directory.EnumerateFileSystemEntries(DirectoryPath).Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal);
        if (!actual.SetEquals(_manifest.Files.Keys)) throw new InvalidDataException();
        var locks = new Files();
        try
        {
            foreach (var (name, entry) in _manifest.Files)
            {
                var path = Path.Combine(DirectoryPath, name);
                InstalledComponentLoader.CheckAttributes(path, 0);
                var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                locks.Items.Add(stream);
                if (entry == null || stream.Length is <= 0 or > 64 * 1024 * 1024 || stream.Length != entry.Length ||
                    Convert.ToHexString(SHA256.HashData(stream)) != entry.Digest)
                    throw new InvalidDataException();
            }
            return locks;
        }
        catch { locks.Dispose(); throw; }
    }

    private sealed class Files : IDisposable
    {
        internal readonly List<FileStream> Items = [];
        public void Dispose() { foreach (var stream in Items) stream.Dispose(); }
    }
}

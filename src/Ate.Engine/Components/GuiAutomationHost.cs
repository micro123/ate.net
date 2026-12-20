using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Ate.Visual;
using SimpleSharp.TestEngine;

namespace Ate.Components;

public sealed record GuiRunRequest(ReadOnlyMemory<byte> Package, string TargetId, string Serial)
{
    public bool PreviewFirst { get; init; }
}

public sealed record GuiRunDelivery(Guid BatchId, TestRunState State, TestVerdict Verdict, bool EvidenceComplete)
{
    public int ExitCode => State != TestRunState.Completed || !EvidenceComplete ? 3 : Verdict switch
    {
        TestVerdict.Pass => 0,
        TestVerdict.Fail => 1,
        _ => 3
    };
}

public interface IGuiAutomationRuntime
{
    Task<GuiRunDelivery> RunAsync(GuiRunRequest request, CancellationToken cancellationToken);
    Task<int> PreviewAsync(string targetId, CancellationToken cancellationToken);
    Task<string> InspectRecoveryAsync(string targetId, CancellationToken cancellationToken);
    Task<string> InitializeTargetAsync(string targetId, CancellationToken cancellationToken);
    string Pack(ReadOnlyMemory<byte> plan, string projectId, string targetId, string destination);
}

public sealed record GuiComponentIdentity(IReadOnlyDictionary<string, string> ImplementationDigests);

internal interface IPanelHost
{
    IPanelSession? PreparePanel(VisualProject project, StationPlan plan, StationInput[] stations);
    Task<PanelControl[]> PreviewAsync(PanelOperation operation, bool pick, Action ready, CancellationToken token);
}

internal sealed class GuiAutomationHost : IPanelHost
{
    private const string RuntimeAssembly = "Ate.GuiAutomation.Runtime";
    private const string EditorAssembly = "Ate.GuiAutomation.Studio";
    private const string ManifestName = "component.json";
    private const string InstallRecord = "gui-automation.install.json";
    private const int ManifestLimit = 64 * 1024;
    private static readonly string[] RuntimeFiles =
    [
        RuntimeAssembly + ".dll", "SimpleSharp.Gui.Automation.Protocol.dll",
        "SimpleSharp.Gui.Automation.Client.dll", "SimpleSharp.TestEngine.Gui.dll", "LICENSE.txt"
    ];

    private sealed record Installed(string Host, string ManifestDigest);
    private sealed record ComponentManifest(string Format, string Version, int Contract, string Role,
        Dictionary<string, InstalledComponentFile> Files, Dictionary<string, string> Shared);

    internal static readonly GuiAutomationHost Current = new(AppContext.BaseDirectory,
        Assembly.GetEntryAssembly()?.GetName().Name ?? "");

    private readonly string _root;
    private readonly string _host;
    // A collectible load context can finalize while its types are still live. Keep it for the
    // host lifetime so late protocol dependencies are resolvable even after a full collection.
    private sealed record Loaded(IGuiAutomationRuntime Runtime, string ManifestDigest, IPanelEditor? Editor,
        AssemblyLoadContext Context);
    private readonly Lazy<Loaded> _runtime;

    internal GuiAutomationHost(string root, string host)
    {
        _root = root;
        _host = host;
        _runtime = new(LoadRuntime);
    }

    internal bool IsInstalled => File.Exists(Path.Combine(_root, InstallRecord));
    internal IGuiAutomationRuntime Runtime => _runtime.Value.Runtime;

    public IPanelSession? PreparePanel(VisualProject project, StationPlan plan, StationInput[] stations)
    {
        if (!project.HasPanel) return null;
        if (stations is not [{ Id: "A" }] || plan.Ids is not ["A"] || plan.Independent || plan.MaxParallel != 1)
            throw new InvalidDataException("联合仿真只支持本机 A 工位。");
        var loaded = _runtime.Value;
        if (loaded.Runtime is not IPanelRuntime panels)
            throw new InvalidOperationException("请更新本机 GUI 自动化运行组件以支持联合仿真。");
        return panels.Prepare(PanelInstallation.Open(_root, _host, loaded.ManifestDigest));
    }

    public Task<PanelControl[]> PreviewAsync(PanelOperation operation, bool pick, Action ready, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var loaded = _runtime.Value;
        if (loaded.Editor == null) throw new InvalidOperationException("请安装 Studio 的 GUI 自动化编辑组件。");
        return loaded.Editor.PreviewAsync(PanelInstallation.Open(_root, _host, loaded.ManifestDigest), operation, pick, ready, token);
    }

    private Loaded LoadRuntime()
    {
        if (!IsInstalled) throw new InvalidOperationException("请为当前宿主安装 GUI 自动化组件。");
        try
        {
            var installed = Decode<Installed>(InstalledComponentLoader.ReadFile(Path.Combine(_root, InstallRecord), ManifestLimit));
            if (installed.Host != _host) throw new InvalidDataException();
            var components = Path.Combine(_root, "components");
            var folder = Path.Combine(components, "gui-automation");
            InstalledComponentLoader.CheckAttributes(components, FileAttributes.Directory);
            InstalledComponentLoader.CheckAttributes(folder, FileAttributes.Directory);
            var manifestBytes = InstalledComponentLoader.ReadFile(Path.Combine(folder, ManifestName), ManifestLimit);
            if (InstalledComponentLoader.Digest(manifestBytes) != installed.ManifestDigest) throw new InvalidDataException();
            var manifest = Decode<ComponentManifest>(manifestBytes);
            bool editor = _host == "Ate.Studio";
            if ((!editor && _host is not ("Ate.Runner" or "Ate.Runner.Headless")) ||
                manifest.Format != "ATE.NET/GuiComponent/1" || manifest.Contract != 1 ||
                !Version.TryParse(manifest.Version, out _) || manifest.Role != (editor ? "editor" : "runtime"))
                throw new InvalidDataException();

            var expected = editor ? RuntimeFiles.Append(EditorAssembly + ".dll") : RuntimeFiles;
            if (manifest.Files == null || !expected.ToHashSet(StringComparer.Ordinal).SetEquals(manifest.Files.Keys))
                throw new InvalidDataException();

            var assemblies = new List<Assembly> { typeof(IGuiAutomationRuntime).Assembly, typeof(TestEngineHost).Assembly };
            if (editor) assemblies.Add(AssemblyLoadContext.Default.LoadFromAssemblyName(new("Ate.Controls")));
            var context = InstalledComponentLoader.Open(_root, folder, ManifestName, manifest.Files, manifest.Shared, assemblies);
            try
            {
                var type = context.LoadFromAssemblyName(new(RuntimeAssembly)).GetType(RuntimeAssembly + ".EntryPoint", true)!;
                if (!typeof(IGuiAutomationRuntime).IsAssignableFrom(type) || type.Assembly.GetName().Name != RuntimeAssembly)
                    throw new InvalidDataException();
                var implementation = manifest.Files.Where(pair => pair.Key.EndsWith(".dll", StringComparison.Ordinal) &&
                    pair.Key != EditorAssembly + ".dll").ToDictionary(pair => pair.Key, pair => pair.Value.Digest, StringComparer.Ordinal);
                implementation.Add("SimpleSharp.TestEngine.dll", manifest.Shared["SimpleSharp.TestEngine"]);
                var identity = new GuiComponentIdentity(new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(implementation));
                var runtime = (IGuiAutomationRuntime)Activator.CreateInstance(type, identity)!;
                IPanelEditor? preview = null;
                if (editor)
                {
                    var editorType = context.LoadFromAssemblyName(new(EditorAssembly)).GetType(EditorAssembly + ".EntryPoint", true)!;
                    if (!typeof(IPanelEditor).IsAssignableFrom(editorType) || editorType.Assembly.GetName().Name != EditorAssembly)
                        throw new InvalidDataException();
                    preview = (IPanelEditor)Activator.CreateInstance(editorType)!;
                }
                return new(runtime, installed.ManifestDigest, preview, context);
            }
            catch
            {
                context.Unload();
                throw;
            }
        }
        catch (Exception error) when (error is not (OutOfMemoryException or StackOverflowException))
        {
            throw new InvalidOperationException("GUI 自动化组件无法加载，请核对或重新安装与当前宿主匹配的组件。");
        }
    }

    private static T Decode<T>(byte[] bytes) => JsonSerializer.Deserialize<T>(bytes, RunPackage.Strict) ?? throw new InvalidDataException();
}

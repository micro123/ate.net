using System.Runtime.Loader;
using Ate.Components;
using Ate.Outputs;
using SimpleSharp.Gui.Controls;
using SimpleSharp.TestEngine;

namespace Ate.Controls;

/// <summary>One optional presentation of a public component output. Return null for unsupported selections.</summary>
public interface IDomainViewer
{
    DomainView? Create(string node, string output, string field, OutputType type, string[]? columns);
}

/// <summary>The view is created per widget and updated on the GUI thread with projected data only.</summary>
public sealed record DomainView(string Name, Control Content, Action<ViewContent> Show);

/// <summary>Studio-only fixed parameter editor. Notify changes after construction, then supply a draft on request.</summary>
public interface IDomainDesigner
{
    DomainEditor? Create(string node, string input, TestValue current, Action changed);

    // Optional Studio page. The extension only sees fixed parameters of its own editable calls.
    DomainWorkspace? Workspace(IReadOnlyList<DomainSetting> settings) => null;
}

public sealed record DomainSetting(string Path,string Node,string Input,TestValue Value);
public sealed record DomainWorkspace(Control Content,Func<IReadOnlyList<DomainSetting>> Read);

public sealed record DomainEditor(Control Content, Func<TestValue> Read);

/// <summary>Only installed modules of the exact locked library can augment its widgets and fixed parameters.</summary>
internal sealed class DesktopDomains
{
    internal static DesktopDomains Current { get; } = new(DomainCatalog.Current);
    internal DomainCatalog Catalog { get; }
    internal DesktopDomains(DomainCatalog catalog) => Catalog = catalog;
    // Keep the context alive for late dependency resolution throughout the host lifetime.
    private sealed record Loaded(object Factory, AssemblyLoadContext Context);
    private readonly Dictionary<(string Digest,Type Contract),Lazy<Loaded>> _factories = [];

    private T Factory<T>(string digest)
    {
        var key = (digest, typeof(T));
        if (!_factories.TryGetValue(key, out var entry))
            _factories[key] = entry = new(() =>
            {
                var image = Catalog.ReadDesktop(digest, typeof(T).Name);
                var context = InstalledComponentLoader.ModuleContext(typeof(DesktopDomains).Assembly,
                    typeof(ComponentLibrary).Assembly, typeof(Control).Assembly, typeof(TestValue).Assembly,
                    typeof(SimpleSharp.Core.CoreApplication).Assembly);
                try
                {
                    using var stream = new MemoryStream(image,false);
                    var types = context.LoadFromStream(stream).GetExportedTypes().Where(t =>
                        !t.IsAbstract && typeof(T).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) != null).ToArray();
                    if (types.Length != 1) throw new InvalidDataException("桌面模块需要一个匹配的公开入口");
                    return new Loaded(Activator.CreateInstance(types[0])!, context);
                }
                catch { context.Unload(); throw; }
            });
        return (T)entry.Value.Factory;
    }

    internal DomainView? CreateView(OutputPort port, PageView view)
    {
        if (port.Library is not { } pin || port.Component is not { } node ||
            Catalog.Find(pin)?.Viewer is not { } digest) return null;
        var binding = view.Binding;
        return Factory<IDomainViewer>(digest).Create(node,port.Output,binding.Field,
            binding.Check(port).PublicType(),binding.Columns?.Select(c => c.Key).ToArray());
    }

    internal DomainWorkspace? OpenWorkspace(LibraryPin library,IReadOnlyList<DomainSetting> settings) =>
        Catalog.Find(library)?.Designer is {} digest ? Factory<IDomainDesigner>(digest).Workspace(settings) : null;

    internal DomainEditor? CreateEditor(LibraryPin library, string node, string input, TestValue current, Action changed) =>
        Catalog.Find(library)?.Designer is { } digest ?
            Factory<IDomainDesigner>(digest).Create(node,input,current,changed) : null;
}

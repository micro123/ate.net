using Ate.Controls;
using Ate.Scripts;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Properties;
using static Ate.StudioUi;

namespace Ate;

// The graph can share many targets. Keep one node per source file and show
// its direct imports, so a shared subtree is never recursively duplicated.
public sealed class ModuleMap
{
    internal sealed record FileLinks(string Path, ModuleGraph.Import[] Links);
    internal ScriptProject Source { get; }
    internal ConsoleViewModel Model { get; }
    internal FileLinks[] Files { get; }

    internal ModuleMap(ScriptProject project, ConsoleViewModel model)
    {
        Source = project;
        Model = model;
        var graph = new ModuleGraph(project);
        Files = graph.Files.Where(ConsoleViewModel.IsScript)
            .Select(name => new FileLinks(name, graph.Dependencies(name).OrderBy(e => e.Line).ToArray())).ToArray();
    }

    // Plain diagnostic representation for non-graphical consumers.
    internal string Describe() => string.Join('\n', Files.SelectMany(file =>
        file.Links.Select(link => $"    L{link.Line} → {link.Resolved}").Prepend(file.Path)));
}

public sealed class ModuleNavigator : Panel
{
    public static readonly StyledProperty<ModuleMap?> SourceProperty =
        GuiProperty.Register<ModuleNavigator,ModuleMap?>(nameof(Source),new(null));
    public ModuleMap? Source { get => GetValue(SourceProperty); set => SetValue(SourceProperty,value); }
    private readonly Border _body = new();

    public ModuleNavigator()
    {
        Add(_body);
        Observe(SourceProperty, e => _body.Child = e.NewValue == null ? null : Build(e.NewValue));
    }

    private static Control Build(ModuleMap map)
    {
        var model = map.Model;
        var list = Stack(5, Rule(), Heading("gui-tree", "工程依赖", 15));
        Control FileLink(string path, int line, Control face)
        {
            // Plug-in sources may appear in the graph without editable project tabs.
            if (model.FileIndex(path) < 0) return face;
            string label = line == 0 ? "打开 " + path : $"定位 {path} 第 {line} 行";
            var key = Link(label, () => model.OpenModule(map, path, line), face);
            key.ToolTipText = label;
            key.Padding = new(4,5);
            if (line > 0) key.NormalColor = Tint;
            return key;
        }
        foreach (var file in map.Files.OrderByDescending(f => f.Links.Length > 0))
        {
            var label = StudioUi.Columns("18,*,auto", DesktopIcons.Create("scripts",16),
                StudioUi.Text(file.Path,14,Ink),Tag(file.Links.Length.ToString(),Muted,StudioUi.Canvas));
            label.RowSpec = "auto";
            list.Add(FileLink(file.Path, 0, label));
            if (file.Links.Length > 0)
            {
                var links = new Border { Margin = new(8,0,0,4) };
                void Page(int start)
                {
                    const int pageSize = 12;
                    var rows = Stack(4);
                    foreach (var reference in file.Links.Skip(start).Take(pageSize))
                    {
                        var line = FileLink(file.Path, reference.Line, StudioUi.Text("L" + reference.Line,13,Accent));
                        var target = FileLink(reference.Resolved, 0, StudioUi.Text(reference.Resolved,14,Body));
                        var row = StudioUi.Columns("52,22,*", line, new Wire(), target);
                        row.ColumnSpacing = 4;
                        row.RowSpec = "auto";
                        rows.Add(row);
                    }
                    if (file.Links.Length > pageSize)
                    {
                        var back = Command("上一页", () => Page(start - pageSize));
                        var next = Command("下一页", () => Page(start + pageSize));
                        back.IsEnabled = start > 0;
                        next.IsEnabled = start + pageSize < file.Links.Length;
                        rows.Add(StudioUi.Columns("*,*",back,next));
                    }
                    links.Child = rows;
                }
                Page(0);
                list.Add(links);
            }
            list.Add(Rule());
        }
        return list;
    }
}

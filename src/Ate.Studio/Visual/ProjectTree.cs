using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;

namespace Ate;

public sealed partial class VisualDesk
{
    private sealed record Document(string Digest, string Page, string Selected, VisualProject[] Undo, VisualProject[] Redo);
    private sealed record Entry(int Key, string File, string? Page = null);
    private readonly HashSet<string> _openFiles = [];
    private readonly Dictionary<string, Document> _documents = [];
    private string _lastEditor = "测试序列";
    internal Func<string[]>? ChooseProjects;

    private void RememberDocument()
    {
        if (_path == null || !_openFiles.Contains(_path)) return;
        _documents[_path] = new(ProjectDigest, Page == "工程文件" ? _lastEditor : Page, Selected,
            _undo.Reverse().ToArray(), _redo.Reverse().ToArray());
    }

    private void RestoreDocument()
    {
        _lastEditor = "测试序列";
        if (_path == null || !_documents.Remove(_path, out var saved) || saved.Digest != _saved) return;
        Page = saved.Page;
        Selected = saved.Selected;
        foreach (var snapshot in saved.Undo) _undo.Push(snapshot);
        foreach (var snapshot in saved.Redo) _redo.Push(snapshot);
    }

    private void ProjectTree(Panel tools, ScrollViewer board, Panel props)
    {
        board.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        var tree = new TreeView<int> { ItemHeight = 32 };
        board.Content = tree;
        int next = 0;
        var roots = _openFiles.Order().Select(file => new Entry(++next, file)).ToArray();
        var children = roots.ToDictionary(root => root.Key, root => Pages.Keys
            .Where(page => page is not ("工程文件" or "产品模板" or "使用引导") &&
                !(root.File == _path && Project.Program != null && page == "积木"))
            .Select(page => new Entry(++next, root.File, page)).ToArray());
        var items = roots.Concat(children.Values.SelectMany(x => x)).ToDictionary(e => e.Key);
        void Display(Control view, Entry e)
        {
            var label = (TextBlock)view;
            label.Text = e.Page ?? ((e.File == _path ? "●   " : "") + Path.GetFileName(e.File));
            label.ToolTipText = e.File;
        }
        _treeBinding = tree.Connect(roots, e => e.Key, e => children.GetValueOrDefault(e.Key),
            e =>
            {
                var label = new TextBlock { VerticalAlignment = Alignment.Center, Wrap = false, ScrollOnOverflow = true };
                Display(label, e);
                return label;
            }, Display);
        Entry Current() => items.GetValueOrDefault(tree.SelectedKey) ?? throw new InvalidDataException("请选择一个工程");
        void Open() => Guard(() =>
        {
            var entry = Current();
            if (entry.File != _path) OpenProject(entry.File);
            else Page = _lastEditor;
            Page = entry.Page ?? Page;
            Refresh();
        });
        tree.ItemActivated += (_, _) => Open();
        var info = new TextBlock { Wrap = true };
        tree.SelectionChanged += (_, _) =>
        {
            if (items.TryGetValue(tree.SelectedKey, out var item))
                info.Text = Path.GetFileName(item.File) + Environment.NewLine + Path.GetDirectoryName(item.File);
        };
        if (roots.FirstOrDefault(e => e.File == _path) is { } active)
        {
            tree.SetExpanded(active.Key, true);
            tree.SelectedKey = active.Key;
        }
        tools.Add(Key("添加多个工程", () => Guard(() =>
        {
            if (ChooseProjects?.Invoke() is not { Length: > 0 } paths) return;
            foreach (var file in paths) _openFiles.Add(Path.GetFullPath(file));
            Refresh();
        })), Row("打开所选", Open), Row("从工程树移除", () => Guard(() =>
        {
            var file = Current().File;
            if (file == _path) { CloseProject(); return; }
            _openFiles.Remove(file);
            _documents.Remove(file);
            Refresh();
        })));
        props.Add(Section("所选工程"), info);
        Status = "展开工程可进入指定编辑页。双击或回车打开，切换工程前自动保存。";
        if (roots.Length == 0) board.Content = Section("从工具箱添加工程，保存当前工程后也会自动加入。");
    }
}

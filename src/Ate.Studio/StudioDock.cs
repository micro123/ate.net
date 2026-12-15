using System.ComponentModel;
using Ate.Scripts;
using Ate.Views;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;

namespace Ate;

// Keep one editor instance per document even when it moves between native windows.
internal sealed class StudioDock : IDisposable
{
    private readonly ConsoleViewModel _model;
    private readonly GuiWindow _window;
    private readonly DockWorkspace _workspace;
    private readonly TextBox[] _editors;
    private readonly TreeView<int> _tree;
    private readonly List<IDisposable> _subscriptions = [];
    private HashSet<string> _visible;
    private bool _syncing, _changing, _disposed;

    public StudioDock(StudioShell shell, GuiWindow window)
    {
        _model = shell.ViewModel;
        _window = window;
        _workspace = shell.Find<DockLayout>("Workspace").Workspace;
        _visible = ActiveDocuments(_workspace.Snapshot);
        _editors = Enumerable.Range(0, ScriptProject.Names.Count).Select(i => shell.Find<TextBox>("Source" + i)).ToArray();
        for (int i = 0; i < _editors.Length; i++)
        {
            int index = i;
            var editor = _editors[i];
            editor.GotFocus += Focused;
            _subscriptions.Add(editor.Observe(TextBox.TextProperty, _ =>
            {
                if (_syncing || _model.Busy || _model.SequenceOpen) return;
                _syncing = true;
                try
                {
                    _model.SelectDocument(index);
                    _model.ScriptSource = editor.Text;
                }
                finally { _syncing = false; }
                Refresh();
            }));
        }
        _tree = shell.Find<TreeView<int>>("Explorer");
        foreach (var root in _model.Entries) _tree.SetExpanded(root.Id, true);
        _tree.SelectionChanged += SelectFile;
        _model.DocumentsChanged += Refresh;
        _model.DockRequested += Request;
        _model.LocateSource += Locate;
        _workspace.Changed += Changed;
        _window.Closing += Closing;
        Refresh();
    }

    private void SelectFile(object? sender, EventArgs e)
    {
        if (!_syncing && !_changing && !_model.Busy && _tree.SelectedKey is >= 1 and <= 4)
            _model.OpenDocument(_tree.SelectedKey - 1);
    }

    private void Focused(object? sender, FocusEventArgs e)
    {
        if (!_changing && sender is TextBox editor) _model.SelectDocument(Array.IndexOf(_editors, editor));
    }

    private void Locate(int line) => ConsoleBindings.SelectSourceLine(_window, _editors[_model.ActiveFile], line);

    private void Refresh()
    {
        if (_syncing) return;
        _syncing = true;
        try
        {
            _tree.SelectedKey = _model.ActiveFile + 1;
            for (int i = 0; i < _editors.Length; i++)
                if (_editors[i].Text != _model.DocumentSource(i)) _editors[i].Text = _model.DocumentSource(i);
        }
        finally { _syncing = false; }
    }

    private static HashSet<string> ActiveDocuments(DockSnapshot snapshot)
    {
        var active = new HashSet<string>();
        void Visit(DockNode? node)
        {
            if (node is DockSplit split) { Visit(split.First); Visit(split.Second); }
            if (node is DockGroup group && ScriptProject.Names.Contains(group.ActiveItemId)) active.Add(group.ActiveItemId);
        }
        Visit(snapshot.MainRoot);
        foreach (var floating in snapshot.FloatingWindows) Visit(floating.Root);
        return active;
    }

    private void Changed(DockSnapshot snapshot)
    {
        var active = ActiveDocuments(snapshot);
        var selected = active.Except(_visible).FirstOrDefault();
        _visible = active;
        if (_changing || _disposed) return;
        if (selected == null && !active.Contains(ScriptProject.Names[_model.ActiveFile])) selected = active.FirstOrDefault();
        if (selected != null) _model.SelectDocument(Array.IndexOf(ScriptProject.Names.ToArray(), selected));
    }

    private void Closing(object? sender, CancelEventArgs args) => Save(false);

    internal void Save(bool notify)
    {
        if (_workspace.IsDisposed || _disposed) return;
        try
        {
            var result = _workspace.TrySaveLayout(out var json);
            if (!result.Succeeded || json == null) throw new InvalidOperationException(result.Detail ?? result.Outcome.ToString());
            string path = _model.LayoutPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.WriteAllText(temp, json); File.Move(temp, path, true); }
            finally { File.Delete(temp); }
            if (notify) _model.ScriptStatus = "已保存停靠布局。";
        }
        catch (Exception e) { _model.ScriptStatus = "布局保存失败    " + e.Message; }
    }

    internal void Restore()
    {
        if (File.Exists(_model.LayoutPath)) Request("restore");
    }

    private async void Request(string id)
    {
        if (_disposed || _workspace.IsDisposed || _changing || _workspace.IsBusy) return;
        if (id == "save") { Save(true); return; }
        _changing = true;
        try
        {
            if (id is "restore" or "reset")
            {
                if (id == "restore" && new FileInfo(_model.LayoutPath).Length > 262144)
                    throw new InvalidDataException("布局文件过大。");
                var result = id == "reset" ? await _workspace.ResetAsync() :
                    await _workspace.RestoreLayoutAsync(File.ReadAllText(_model.LayoutPath));
                if (!result.Succeeded) throw new InvalidDataException(result.Outcome.ToString());
                if (_disposed || _workspace.IsDisposed) return;
                if (id == "reset") Save(false);
                var active = ScriptProject.Names[_model.ActiveFile];
                if (!_visible.Contains(active) && _visible.FirstOrDefault() is { } selected)
                    _model.SelectDocument(Array.IndexOf(ScriptProject.Names.ToArray(), selected));
                return;
            }
            var show = _workspace.Show(id);
            if (!show.Succeeded) throw new InvalidOperationException(show.Detail ?? show.Outcome.ToString());
            var activate = _workspace.Activate(id);
            if (!activate.Succeeded) throw new InvalidOperationException(activate.Detail ?? activate.Outcome.ToString());
        }
        catch (Exception e) { _model.ScriptStatus = "停靠布局    " + e.Message; }
        finally { _changing = false; }
    }

    public void Dispose()
    {
        _disposed = true;
        _window.Closing -= Closing;
        _workspace.Changed -= Changed;
        _tree.SelectionChanged -= SelectFile;
        _model.DocumentsChanged -= Refresh;
        _model.DockRequested -= Request;
        _model.LocateSource -= Locate;
        foreach (var editor in _editors) editor.GotFocus -= Focused;
        foreach (var subscription in _subscriptions) subscription.Dispose();
    }
}

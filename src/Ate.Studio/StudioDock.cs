using System.ComponentModel;
using Ate.Controls;
using Ate.Scripts;
using Ate.Views;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Charts;
using SimpleSharp.Gui.Dsl;

namespace Ate;

// Keep one editor instance per document even when it moves between native windows.
internal sealed partial class StudioDock : IDisposable
{
    private readonly ConsoleViewModel _model;
    private readonly GuiWindow _window;
    private readonly DockWorkspace _workspace;
    private bool? _layoutManaged;
    private readonly HashSet<string> _hiddenByLanguage = [];
    private ScriptEditor[] _editors;
    private readonly DockLayout _layout;
    private readonly TreeView<int> _tree;
    private readonly RecipeTable _recipe;
    private readonly NodeGraph _diagram;
    private readonly WaveformView _reviewPlot;
    private readonly IDisposable _portSelection;
    private readonly List<IDisposable> _viewSizes = [];
    private DockItem[] _documents;
    private string? _lastLayout, _designerTab;
    private bool _confirming;
    internal ContentDialog? ClosePrompt { get; private set; }
    private readonly List<IDisposable> _subscriptions = [];
    private HashSet<string> _visible;
    private bool _syncing, _changing, _disposed;

    public StudioDock(StudioShell shell, GuiWindow window)
    {
        StudioUi.BindTitleBar(shell);
        DesktopIcons.Command(shell, "NewTool", "new", true);
        DesktopIcons.Command(shell, "SaveKey", "save", true);
        DesktopIcons.Command(shell, "UndoKey", "undo", true);
        DesktopIcons.Command(shell, "DiffKey", "compare");
        DesktopIcons.Command(shell, "CheckKey", "check");
        DesktopIcons.Command(shell, "TargetKey", "station");
        DesktopIcons.Command(shell, "RunKey", "play");
        DesktopIcons.Command(shell, "StepKey", "into");
        DesktopIcons.Command(shell, "OverKey", "over");
        DesktopIcons.Command(shell, "OutKey", "out");
        DesktopIcons.Command(shell, "GoKey", "play");
        DesktopIcons.Command(shell, "StopKey", "stop");
        DesktopIcons.Command(shell, "PublishKey", "publish");
        DesktopIcons.Command(shell, "ExportKey", "export");
        foreach (var (name,icon) in new[]{("ProjectIcon","files"),("PropertiesIcon","scripts"),
            ("ToolsIcon","blocks"),("OutputIcon","note"),("VersionIcon","history")})
            shell.Find<Border>(name).Child = DesktopIcons.Create(icon,18);
        DesktopIcons.Command(shell,"FolderKey","open",true,16);
        DesktopIcons.Command(shell,"ExpandKey","gui-tree",true,16);
        DesktopIcons.Command(shell,"FocusKey","gui-find",true,16);
        DesktopIcons.Command(shell,"TreeKey","sequence",size:16);
        DesktopIcons.Command(shell,"DebugTableKey","inspection",size:16);
        DesktopIcons.Command(shell,"LocateKey","gui-find",size:15);
        DesktopIcons.Command(shell,"PrimaryToolKey","new",size:16);
        DesktopIcons.Command(shell,"SecondaryToolKey","blocks",size:16);
        var explorer = shell.Find<Grid>("ExplorerBody");
        _viewSizes.Add(explorer.Observe(Control.BoundsProperty,e =>
        {
            if (e.NewValue.Height <= 0) return;
            if (e.NewValue.Width != e.OldValue.Width && e.NewValue.Width > 0)
                shell.Find<DockItem>("ExplorerPane").Title = e.NewValue.Width < 206 ? "解决方案" : "解决方案资源管理器";
            if (e.NewValue.Height == e.OldValue.Height) return;
            var compact = e.NewValue.Height < 430;
            shell.Find<Grid>("ProjectTemplates").Visible = !compact;
            shell.Find<Grid>("ExplorerHeading").Visible = e.NewValue.Height >= 350;
            shell.Find<TreeView<int>>("Explorer").ItemHeight = compact ? 27 : 32;
            explorer.Padding = new(compact ? 5 : 8);
            explorer.RowSpacing = compact ? 3 : 5;
        }));
        _viewSizes.Add(shell.Root.Observe(Control.BoundsProperty,e =>
        {
            if (e.NewValue.Width <= 0 || e.NewValue.Width == e.OldValue.Width) return;
            bool compact = e.NewValue.Width < 970;
            shell.Find<TextBlock>("FileStatus").Visible = !compact;
            shell.Find<Grid>("StatusLayout").ColumnSpec = compact ? "*,0" : "*,280";
            foreach (var name in new[]{"NewTool","SaveKey","UndoKey"}) shell.Find<Button>(name).Width=compact?34:44;
            foreach (var name in new[]{"DiffKey","CheckKey","StepKey","OverKey","OutKey","GoKey","StopKey","PublishKey"})
                shell.Find<Button>(name).Width=compact?54:62;
        }));
        _model = shell.ViewModel;
        _generatedSdk = shell.Find<ScriptEditor>("GeneratedSdk");
        _generatedSdk.CSharp = true;
        BindOutput(shell.Find<ComponentHost>("ResultPanel").MountedComponent!, shell.Find<DataGrid<int>>("ErrorList"));
        BindInspection(shell.Find<ComponentHost>("Inspection").MountedComponent!);
        var recipe = shell.Find<ComponentHost>("RecipeView").MountedComponent!;
        recipe.Find<Border>("HeadingIcon").Child = DesktopIcons.Create("sequence",22);
        foreach(var (name,icon) in new[]{("RunRecipe","play"),("StopRecipe","stop"),("SaveRecipe","save"),("UndoKey","undo"),
            ("ProductKey","templates"),("InstallKey","library")})
            DesktopIcons.Command(recipe,name,icon,size:16);
        var recipeBody = recipe.Find<Grid>("RecipeBody");
        _viewSizes.Add(recipeBody.Observe(Control.BoundsProperty, e =>
        {
            if (e.NewValue.Width > 0 && e.NewValue.Width != e.OldValue.Width)
                recipeBody.ColumnSpec = e.NewValue.Width < 935 ? "*,264" : "*,308";
        }));
        _recipe = new(_model,recipe.Find<TreeDataGrid<int>>("RecipeGrid"));
        _window = window;
        var review = shell.Find<ComponentHost>("ReviewView").MountedComponent!;
        review.Find<Border>("HistoryIcon").Child = DesktopIcons.Create("history",28);
        DesktopIcons.Command(review,"QueryKey","gui-find",size:16);
        DesktopIcons.Command(review,"ReadKey","open",size:16);
        DesktopIcons.Command(review,"SignalsKey","scope",size:16);
        _reviewPlot = review.Find<WaveformView>("Plot");
        _model.FitSignal += FitReview;
        void SizeView(string name, float width, float height)
        {
            var area = shell.Find<Grid>(name+"Area");
            area.Padding = new(9,8);
            _viewSizes.Add(FitDesigner(shell.Find<ScrollViewer>(name+"Viewport"),area,width,height));
        }
        SizeView("Plugin",690,340);
        SizeView("Operator",666,350);
        SizeView("Review",708,358);
        SizeView("Setup",626,366);
        SizeView("Network",610,338);
        SizeView("Instruments",602,344);
        SizeView("Specifications",660,394);
        SizeView("Variables",610,340);
        var setup = shell.Find<ComponentHost>("SetupView").MountedComponent!;
        var designer = shell.Find<ComponentHost>("OperatorView").MountedComponent!;
        designer.Find<Border>("DesignIcon").Child = DesktopIcons.Create("designer",20);
        foreach (var prefix in new[]{"Row","Tile"})
            foreach (var name in new[]{"First","Second","Third","Fourth"})
                DesktopIcons.Command(designer,prefix+name,"station");
        _operator = designer;
        _model.PropertyChanged += MarkSlot;
        setup.Find<Border>("Logo").Child = DesktopIcons.Create("bench",22);
        var network = shell.Find<ComponentHost>("NetworkView").MountedComponent!;
        var instruments = shell.Find<ComponentHost>("InstrumentsView").MountedComponent!;
        shell.Find<ComponentHost>("VariablesView").MountedComponent!.Find<Border>("EmptyIcon").Child = DesktopIcons.Create("blocks",26);
        instruments.Find<Border>("DevicesIcon").Child = DesktopIcons.Create("instrument",22);
        DesktopIcons.Command(instruments,"PanelKey","monitor",size:16);
        DesktopIcons.Command(instruments,"SetupKey","bench",size:16);
        network.Find<Border>("NetworkIcon").Child = DesktopIcons.Create("bench",20);
        network.Find<Border>("Link").Child = new StudioUi.Wire();
        DesktopIcons.Command(network,"FitKey","gui-find",size:16);
        DesktopIcons.Command(network,"DevicesKey","instrument",size:16);
        _diagram = network.Find<NodeGraph>("Diagram");
        _diagram.ValidateConnection = _model.ValidateWire;
        _diagram.ConnectionRequested += (_, connection) => _model.ConnectPort(connection);
        _diagram.ConnectionRejected += (_, reason) => _model.ScriptStatus = reason;
        _diagram.MoveRequested += (_, move) => _model.MoveNodes(move.Data,
            new Dictionary<string, Point> { [move.NodeId] = move.Position });
        _diagram.MoveBatchRequested += (_, move) => _model.MoveNodes(move.Data, move.Positions);
        _model.FitNetwork += _diagram.FitOnNextLayout;
        _diagram.FitOnNextLayout();
        _viewSizes.Add(_diagram.Observe(Control.BoundsProperty, e =>
        {
            if (e.OldValue.Size != e.NewValue.Size && e.NewValue.Width > 0) _diagram.FitOnNextLayout();
        }));
        _portSelection = _diagram.Observe(NodeGraph.SelectedPortProperty, change => _model.SelectTerminal(change.NewValue));
        _layout = shell.Find<DockLayout>("Workspace");
        _workspace = _layout.Workspace;
        _visible = ActiveDocuments(_workspace.Snapshot);
        _editors = Enumerable.Range(0, ScriptProject.Names.Count).Select(i => shell.Find<ScriptEditor>("Source" + i)).ToArray();
        _documents = ScriptProject.Names.Select(id => _workspace.FindItem(id)!).ToArray();
        for (int i = 0; i < _editors.Length; i++) BindDocument(i);
        _finder = shell.Find<TextBox>("Query");
        _replacement = shell.Find<TextBox>("ReplaceText");
        _finder.KeyDown += SearchKey;
        _replacement.KeyDown += SearchKey;
        _model.EditorRequested += HandleEditor;
        _model.SelectRange += SelectRange;
        _model.PropertyChanged += UpdateBreakpoint;
        DisplayBreakpoint();
        _tree = shell.Find<TreeView<int>>("Explorer");
        foreach (var root in _model.Entries) _tree.SetExpanded(root.Id, true);
        _tree.SelectionChanged += SelectFile;
        _tree.ItemActivated += SelectFile;
        _model.PanelRequested += OpenInstrument;
        _model.InsertRequested += Insert;
        _model.FocusRequested += FocusDocument;
        _model.ExpandRequested += ToggleTree;
        _model.CloseDocumentRequested += CloseActive;
        _model.DocumentsChanged += Refresh;
        _model.DockRequested += Request;
        _model.LocateSource += Locate;
        _workspace.Changed += Changed;
        _window.Closing += Closing;
        Refresh();
    }

    // The dock can be split below the working area needed by the two-column tools.
    // Give the grids finite constraints so scrolling the designer never expands all data rows.
    private static IDisposable FitDesigner(ScrollViewer viewport, Grid area, float width, float height)
    {
        void Resize()
        {
            area.Width = Math.Max(width, viewport.Bounds.Width);
            area.Height = Math.Max(height, viewport.Bounds.Height);
        }
        Resize();
        return viewport.Observe(Control.BoundsProperty, _ => Resize());
    }

    private void FitReview() => _window.Application.Dispatcher.TryPost(() =>
    {
        if (_disposed || !_reviewPlot.IsEffectivelyVisible || _model.SignalChart.Series.Count == 0) return;
        _reviewPlot.Fit();
        foreach (var group in _model.SignalChart.Series.GroupBy(s => s.Unit))
        {
            var ranges = group.Select(series => _reviewPlot.GetChannelRange(series.Id)).ToArray();
            double minimum = ranges.Min(r => r.Minimum), maximum = ranges.Max(r => r.Maximum);
            double margin = (maximum - minimum) * 0.08;
            if (!double.IsFinite(margin) || !double.IsFinite(minimum - margin) || !double.IsFinite(maximum + margin)) continue;
            foreach (var series in group) _reviewPlot.SetChannelRange(series.Id, new(minimum - margin, maximum + margin));
        }
    });

    private void Message(string text) => _model.ScriptStatus = text;

    private readonly DslComponent _operator;
    private void MarkSlot(object? sender,PropertyChangedEventArgs change)
    {
        if (change.PropertyName != nameof(ConsoleViewModel.SelectedSlot)) return;
        string[] names = ["First","Second","Third","Fourth"];
        for (int index=0; index<names.Length; index++)
        {
            bool selected = index == _model.SelectedSlot;
            foreach (var prefix in new[]{"Row","Tile"})
            {
                var key = _operator.Find<Button>(prefix+names[index]);
                key.NormalColor = selected ? StudioUi.Tint : StudioUi.Soft;
                key.BorderColor = selected ? StudioUi.Accent : StudioUi.Line;
                key.BorderThickness = selected ? 2 : 1;
            }
        }
    }

    private void BindDocument(int index)
    {
        _documents[index].CloseRequested += ApproveDocument;
        var editor = _editors[index];
        editor.Json = !ConsoleViewModel.IsScript(_documents[index].ItemId);
        editor.Foreground = Color.Transparent;
        editor.Padding = new Thickness(76, 8, 14, 12);
        editor.BreakpointRequested += ToggleLine;
        editor.CompletionRequested += Complete;
        editor.SymbolRequested += HandleEditor;
        editor.EditorMessage += Message;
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

    private void UnbindDocument(int index)
    {
        _subscriptions[index].Dispose();
        _documents[index].CloseRequested -= ApproveDocument;
        var editor = _editors[index];
        editor.EditorMessage -= Message;
        editor.GotFocus -= Focused;
        editor.BreakpointRequested -= ToggleLine;
        editor.CompletionRequested -= Complete;
        editor.SymbolRequested -= HandleEditor;
    }

    private void SyncExtraFiles()
    {
        if (_model.FileNames.Skip(4).SequenceEqual(_documents.Skip(4).Select(item => item.ItemId))) return;
        // Keep existing editors (including their native selections) for an unchanged prefix.
        int keep = 4;
        while (keep < _model.FileCount && keep < _documents.Length && _documents[keep].ItemId == _model.FileNames[keep]) keep++;
        for (int i = _documents.Length - 1; i >= keep; i--)
        {
            UnbindDocument(i);
            _subscriptions.RemoveAt(i);
            var removed = _workspace.RemoveAsync(_documents[i].ItemId).GetAwaiter().GetResult();
            if (!removed.Succeeded) throw new InvalidOperationException(removed.Outcome.ToString());
        }
        Array.Resize(ref _documents, _model.FileCount);
        Array.Resize(ref _editors, _model.FileCount);
        for (int i = keep; i < _model.FileCount; i++)
        {
            string name = _model.FileNames[i];
            var editor = _editors[i] = new ScriptEditor();
            var tab = _documents[i] = new DockItem
            {
                ItemId = name, Title = name, Kind = DockItemKind.Document, CanAutoHide = false,
                Content = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Content = editor }
            };
            _layout.Add(tab);
            if (!_workspace.HideAsync(name).GetAwaiter().GetResult().Succeeded) throw new InvalidOperationException("无法加入工程文档。");
            BindDocument(i);
        }
        _visible = ActiveDocuments(_workspace.Snapshot);
        void Expand(ProjectEntry entry)
        {
            if (entry.Children.Length == 0) return;
            _tree.SetExpanded(entry.Id, true);
            foreach (var child in entry.Children) Expand(child);
        }
        foreach (var root in _model.Entries) Expand(root);
    }

    private void SelectFile(object? sender, EventArgs e)
    {
        if (!_syncing && !_changing && !_model.Busy && _tree.SelectedKey >= 1 && _tree.SelectedKey <= _model.FileCount)
            _model.OpenDocument(_tree.SelectedKey - 1);
    }

    private void ToggleTree()
    {
        bool expand = _model.Entries.Any(root => !_tree.IsExpanded(root.Id));
        foreach (var root in _model.Entries) _tree.SetExpanded(root.Id, expand);
    }

    private void FocusDocument()
    {
        var editor = _editors[_model.ActiveFile];
        editor.Context?.TryFocus(editor);
    }

    private void Insert(string text)
    {
        var editor = _editors[_model.ActiveFile];
        if (editor.InsertText(text)) { FocusDocument(); editor.Reveal(); }
        else _model.ScriptStatus = "请打开目标文件再插入代码。";
    }

    private void Focused(object? sender, FocusEventArgs e)
    {
        if (!_changing && sender is TextBox editor)
        {
            _designerTab = null;
            _model.SelectDocument(Array.IndexOf(_editors, editor));
        }
    }

    private void Locate(int line)
    {
        var editor = _editors[_model.ActiveFile];
        _window.Application.Dispatcher.TryPost(() =>
        {
            if (!_disposed && !editor.SelectLine(line)) _model.ScriptStatus = "行号超出文件范围。";
        });
    }

    private void Refresh()
    {
        if (_syncing) return;
        _syncing = true;
        try
        {
            SyncLanguageTools();
            SyncExtraFiles();
            if (_workspace.FindItem("@plugins") is { } plugins)
            {
                string caption = "仿真插件" + (_model.PluginsDirty ? " *" : "");
                if (plugins.Title != caption) plugins.Title = caption;
            }
            DisplayBreakpoint();
            _tree.SelectedKey = _model.ActiveFile + 1;
            for (int i = 0; i < _editors.Length; i++)
            {
                var item = _documents[i];
                string title = _model.FileNames[i] + (_model.DocumentDirty(i) ? " *" : "");
                _editors[i].CSharp = _model.ManagedProject && i != 3;
                if (item.Title != title)
                {
                    item.Title = title;
                    item.InvalidateCloseApproval();
                }
                var source = _model.DocumentSource(i);
                if (_editors[i].Text != source)
                {
                    _editors[i].Text = source;
                    DisplayDiagnostics(i);
                }
            }
        }
        finally { _syncing = false; }
    }

    // Only reopen tabs we hid ourselves. Preserve the user's own closed tabs, splits
    // and floating windows when switching to a project in the other language.
    private void SyncLanguageTools(bool restored = false)
    {
        if (!restored && _layoutManaged == _model.ManagedProject) return;
        _layoutManaged = _model.ManagedProject;
        foreach (var id in new[] { "@network", "@plugins", "@sdk", "errors" })
        {
            bool available = _model.ManagedProject == (id is "@sdk" or "errors");
            bool closed = _workspace.Snapshot.ClosedItemIds.Contains(id);
            if (!available && !closed)
            {
                if (_workspace.HideAsync(id).GetAwaiter().GetResult().Succeeded) _hiddenByLanguage.Add(id);
            }
            else if (available && _hiddenByLanguage.Remove(id) && closed && !restored)
            {
                var group = id == "errors" ? "diagnostics" : "documents";
                if (!_workspace.Show(id, new("main", group)).Succeeded) _workspace.Show(id);
            }
        }
        _visible = ActiveDocuments(_workspace.Snapshot);
    }

    // Keep the original four dock IDs for layout compatibility. Captions, tree nodes,
    // diagnostics and breakpoints always use the current project's actual names.
    private string DocumentPath(string id)
    {
        if (_model.ManagedProject)
            for (int index = 0; index < ScriptProject.Names.Count; index++)
                if (ScriptProject.Names[index] == id) return ScriptProject.ManagedNames[index];
        return id;
    }

    private HashSet<string> ActiveDocuments(DockSnapshot snapshot)
    {
        var active = new HashSet<string>();
        void Visit(DockNode? node)
        {
            if (node is DockSplit split) { Visit(split.First); Visit(split.Second); }
            if (node is DockGroup { ActiveItemId: { } id } && (id.StartsWith('@') || _model.FileNames.Contains(DocumentPath(id))))
                active.Add(DocumentPath(id));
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
        if (_disposed || _syncing) return;
        _window.Application.Dispatcher.TryPost(CacheLayout);
        if (selected == null && !active.Contains(_designerTab ?? _model.FileNames[_model.ActiveFile])) selected = active.FirstOrDefault();
        if (selected != null) _designerTab = selected.StartsWith('@') ? selected : null;
        if (_designerTab != null && !active.Contains(_designerTab)) _designerTab = null;
        if (!_changing && selected != null && _designerTab == null) _model.SelectDocument(_model.FileIndex(selected));
    }

    private void CacheLayout()
    {
        if (!_disposed && !_workspace.IsDisposed && _workspace.TrySaveLayout(out var json).Succeeded) _lastLayout = json;
    }

    private void CloseActive() => _ = _workspace.HideAsync(_designerTab ?? _documents[_model.ActiveFile].ItemId);

    private ValueTask<CloseDecision> ApproveDocument(DockCloseRequest request)
    {
        bool exit = request.Reason == DockCloseReason.Exit;
        if (exit ? _model.ScriptDirty : _model.DocumentDirty(Array.IndexOf(_documents, request.Item)))
        {
            ConfirmSave(exit ? null : request.Item.ItemId);
            return ValueTask.FromResult(CloseDecision.Cancel("未保存的修改"));
        }
        return ValueTask.FromResult(CloseDecision.Allow());
    }

    private void Closing(object? sender, CancelEventArgs args)
    {
        if (args.Cancel) return;
        if (_model.ScriptDirty)
        {
            args.Cancel = true;
            ConfirmSave(null);
            return;
        }
        Save(false);
    }

    // The window coordinator blocks modal UI during a close transaction.
    // Reject this attempt first, then retry only after an explicit successful save.
    private void ConfirmSave(string? document)
    {
        if (_confirming || _disposed) return;
        if (_model.Busy)
        {
            _model.ScriptStatus = "请先结束本次运行，再保存并关闭。";
            return;
        }
        _confirming = true;
        var plugins = _model.CurrentPlugins;
        var snapshot = Enumerable.Range(0, _documents.Length).Select(_model.DocumentSource).ToArray();
        _window.Application.Dispatcher.TryPost(() =>
        {
            if (_disposed || _window.IsClosed) return;
            try
            {
                string names = string.Join("、", _documents.Where((_, i) => _model.DocumentDirty(i)).Select(d => DocumentPath(d.ItemId)));
                if (_model.PluginsDirty) names += (names == "" ? "" : "、") + PluginLock.FileName;
                var prompt=new SavePrompt(document==null?"退出前保存工程更改？":$"关闭 {DocumentPath(document)} 前保存更改？",names,"保存全部并关闭");
                ClosePrompt=prompt.Dialog;
                var task=prompt.Show(_window);
                _ = task.ContinueWith(done => _window.Application.Dispatcher.TryPost(() =>
                {
                    ClosePrompt = null;
                    _confirming = false;
                    if (_disposed || _window.IsClosed || !done.IsCompletedSuccessfully || done.Result != SaveDecision.Save) return;
                    if (!Equals(plugins, _model.CurrentPlugins) || snapshot.Where((text, i) => text != _model.DocumentSource(i)).Any())
                    {
                        _model.ScriptStatus = "确认期间内容有变化，请重新检查并保存。";
                        return;
                    }
                    if (!_model.SaveForClose()) return;
                    if (document == null) _window.RequestClose();
                    else _ = _workspace.HideAsync(document);
                }), TaskScheduler.Default);
            }
            catch (Exception e) { _confirming = false; ClosePrompt = null; _model.ScriptStatus = "已取消关闭    " + e.Message; }
        });
    }

    internal void Save(bool notify)
    {
        if (_workspace.IsDisposed || _disposed) return;
        try
        {
            var result = _workspace.TrySaveLayout(out var json);
            if (!notify && result.Outcome == DockOutcome.Busy) json = _lastLayout;
            if (json == null) throw new InvalidOperationException(result.Detail ?? result.Outcome.ToString());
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
                DockRestoreResult result;
                string? warning = null;
                if (id == "reset") result = await _workspace.ResetAsync();
                else
                {
                    try
                    {
                        if (new FileInfo(_model.LayoutPath).Length > 262144) throw new InvalidDataException("布局文件过大。");
                        result = await _workspace.RestoreLayoutAsync(File.ReadAllText(_model.LayoutPath), DockRestoreMode.AvailableItems);
                        if (!result.Succeeded && result.Outcome != DockRestoreOutcome.Cancelled)
                            throw new InvalidDataException(result.Outcome.ToString());
                    }
                    catch (Exception e)
                    {
                        warning = "布局无法读取，已恢复默认布局。 " + e.Message;
                        result = await _workspace.ResetAsync();
                    }
                }
                if (!result.Succeeded) throw new InvalidDataException(result.Outcome.ToString());
                if (_disposed || _workspace.IsDisposed) return;
                SyncLanguageTools(restored: true);
                if (id == "reset") { _model.ScriptStatus = "已恢复脚本工作区的默认布局。"; Save(false); }
                var active = _model.FileNames[_model.ActiveFile];
                if (!_visible.Contains(active) && _visible.FirstOrDefault() is { } selected)
                    _model.SelectDocument(_model.FileIndex(selected));
                if (warning != null) _model.ScriptStatus = warning;
                return;
            }
            string group = id switch
            {
                "output" or "toolbox" or "points" or "inspection" or "errors" => "diagnostics", "properties" or "lab" => "bench",
                "modules" => "bench", "versions" or "debug" => "debugger", "explorer" => "project", _ => "documents"
            };
            if (_model.FileIndex(id) is var file && file >= 0) id = _documents[file].ItemId;
            var show = _workspace.Snapshot.ClosedItemIds.Contains(id) ? _workspace.Show(id, new("main", group)) : _workspace.Show(id);
            if (show.Outcome == DockOutcome.InvalidTarget) show = _workspace.Show(id);
            if (!show.Succeeded) throw new InvalidOperationException(show.Detail ?? show.Outcome.ToString());
            var activate = _workspace.Activate(id);
            if (activate.Succeeded && (id.StartsWith('@') || _model.FileIndex(DocumentPath(id)) >= 0))
                _designerTab = id.StartsWith('@') ? id : null;
            if (!activate.Succeeded) throw new InvalidOperationException(activate.Detail ?? activate.Outcome.ToString());
        }
        catch (Exception e) { _model.ScriptStatus = "停靠布局    " + e.Message; }
        finally { _changing = false; }
    }

    public void Dispose()
    {
        _disposed = true;
        _model.CancelManagedCheck();
        _recipe.Dispose();
        _model.FitSignal -= FitReview;
        foreach (var size in _viewSizes) size.Dispose();
        _model.FitNetwork -= _diagram.FitOnNextLayout;
        _portSelection.Dispose();
        _window.Closing -= Closing;
        _workspace.Changed -= Changed;
        _tree.SelectionChanged -= SelectFile;
        _tree.ItemActivated -= SelectFile;

        _model.PanelRequested -= OpenInstrument;
        DisposeInstruments();
        _model.InsertRequested -= Insert;
        _model.FocusRequested -= FocusDocument;
        _model.ExpandRequested -= ToggleTree;
        _model.CloseDocumentRequested -= CloseActive;
        _model.DocumentsChanged -= Refresh;
        _model.DockRequested -= Request;
        _model.LocateSource -= Locate;
        foreach (var editor in _editors) editor.DismissCompletion();
        _finder.KeyDown -= SearchKey;
        _replacement.KeyDown -= SearchKey;
        _model.PropertyChanged -= UpdateBreakpoint;
        _model.PropertyChanged -= MarkSlot;
        _model.EditorRequested -= HandleEditor;
        _model.SelectRange -= SelectRange;
        for (int i = 0; i < _editors.Length; i++) UnbindDocument(i);
    }
}

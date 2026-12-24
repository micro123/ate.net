using Ate.Visual;
using Ate.Components;
using Ate.Devices;
using Ate.Extensions;
using Ate.Simulation;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;
using SimpleSharp.Gui.Rendering;

namespace Ate;

public sealed partial class VisualDesk
{
    private readonly HashSet<string> _folded = [];
    private readonly HashSet<BlockKind> _favorites = [];
    private string _toolQuery = "";
    private string FavoritesPath => Path.Combine(Folder, "favorites.txt");

    private void LoadFavorites()
    {
        try
        {
            if (!File.Exists(FavoritesPath)) return;
            foreach (string line in File.ReadLines(FavoritesPath))
                if (Enum.TryParse<BlockKind>(line, out var kind) && Enum.IsDefined(kind) && kind is not (BlockKind.Probe or BlockKind.Component or BlockKind.Device or BlockKind.Panel))
                    _favorites.Add(kind);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write("错误", e.Message); }
    }


    private readonly record struct PaletteEntry(BlockKind Kind, string Package = "", string Key = "");
    private Block NewTool(PaletteEntry item)
    {
        var block = NewBlock(item.Kind);
        if (item.Kind == BlockKind.Panel)
            return PanelActions.Make(block.Id, Enum.Parse<PanelOperation>(item.Key));
        if (item.Kind == BlockKind.Device)
        {
            var role = Project.DeviceRoles!.Single(r => r.Id == item.Package);
            var domain = role.Driver.Domain;
            var method = domain.Available(role.Link).Single(m => m.Method.Name == item.Key);
            return method.Block(block.Id, role.Id);
        }
        if (item.Kind != BlockKind.Component) return block;
        var instance = ComponentAuthor.Instance(Project,item.Package,item.Key,block.Id);
        if (Project.Libraries!.Single(l => l.Pin.Id == item.Package).Content.Catalog == null) return instance;
        if (Project.Inspections?.Package != item.Package)
            throw new InvalidDataException("请先在工程引用中启用该检测方案并核对工位限制");
        return PcsTransfer.Bind(Project,instance);
    }
    private void AddTool(PaletteEntry item)
    {
        if (item.Kind is BlockKind.Component or BlockKind.Device or BlockKind.Panel) Add(NewTool(item)); else Add(item.Kind);
    }

    private Dictionary<Button, PaletteEntry> Toolbox(Panel tools)
    {
        var palette = new Dictionary<Button, PaletteEntry>();
        var groups = new List<(string Title, Button Header, List<Button> Buttons)>();
        var search = new TextBox { Height = 30, Text = _toolQuery, ToolTipText = "搜索节点或分类，Esc 清除" };
        var searchBar = new Grid { ColumnSpec = "40,*", Height = 30 };
        Grid.SetColumn(search, 1);
        searchBar.Add(new TextBlock { Text = "搜索", VerticalAlignment = Alignment.Center, Margin = new(3,0) });
        searchBar.Add(search);
        tools.Add(searchBar);
        var empty = Section("没有匹配的节点");

        void Filter()
        {
            _toolQuery = search.Text;
            string query = _toolQuery.Trim();
            bool found = false;
            foreach (var (title, header, buttons) in groups)
            {
                bool expanded = query != "" || !_folded.Contains(title);
                bool any = false;
                foreach (var button in buttons)
                {
                    bool match = title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        button.Text.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        palette[button].ToString().Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        ScalarMath.Binary(palette[button].Kind) && ScalarMath.Formula(palette[button].Kind).Contains(query, StringComparison.OrdinalIgnoreCase);
                    button.Visible = expanded && match;
                    any |= match;
                }
                found |= any;
                header.Visible = any;
                header.Text = (expanded ? "−   " : "+   ") + title;
            }
            empty.Visible = !found;
        }

        void Group(string title, string icon, IEnumerable<BlockKind> kinds)
        {
            var header = Row("", () =>
            {
                if (_toolQuery.Trim() != "") search.Text = "";
                if (!_folded.Remove(title)) _folded.Add(title);
                Filter();
            });
            header.Height = 26;
            header.NormalColor = header.BorderColor = Color.FromRgb(0xEAF0F6);
            var buttons = new List<Button>();
            groups.Add((title, header, buttons));
            tools.Add(header);
            foreach (var kind in kinds)
            {
                var button = Row(Label(kind), () => Guard(() => Add(kind)));
                Decorate(button, kind switch
                {
                    BlockKind.Sweep or BlockKind.Repeat => "loop",
                    BlockKind.IfFail or BlockKind.IfPass or BlockKind.IfInside or BlockKind.IfOutside => "branch",
                    BlockKind.Supply => "supply", BlockKind.Load => "load", BlockKind.Read => "instrument",
                    BlockKind.Wait => "wait", BlockKind.Note => "note", BlockKind.Retest => "retry",
                    BlockKind.Report => "report", BlockKind.Capture => "scope",
                    _ => icon
                });
                button.ToolTipText = Label(kind) + (ScalarMath.Binary(kind) ? "   " + ScalarMath.Formula(kind) : "") +
                    (kind == BlockKind.Report ? "   写入报告，不参与判定" : "") + "    单击添加，右键收藏";
                button.ContextMenu = new([new MenuAction(_favorites.Contains(kind) ? "取消收藏" : "添加到收藏", () => Guard(() =>
                {
                    if (!_favorites.Remove(kind)) _favorites.Add(kind);
                    Directory.CreateDirectory(Folder);
                    File.WriteAllLines(FavoritesPath, _favorites.Select(k => k.ToString()));
                    Refresh();
                }))]);
                tools.Add(button);
                buttons.Add(button);
                palette[button] = new(kind);
            }
        }
        void PanelTools()
        {
            Group("界面操作 · 直流监视器", "dc-panel", []);
            foreach (var operation in Enum.GetValues<PanelOperation>())
            {
                var item = new PaletteEntry(BlockKind.Panel, "GUI", operation.ToString());
                var button = Row(PanelActions.Title(operation), () => Guard(() => AddTool(item)));
                Decorate(button, PanelIcon(operation));
                button.Name = "PanelTool." + operation;
                button.ToolTipText = PanelActions.Title(operation) + "    本机 A 工位，拖入主序列，首次操作前须启动一次";
                groups[^1].Buttons.Add(button);
                tools.Add(button);
                palette.Add(button, item);
            }
        }
        if (Project.DeviceRoles is { } roles)
        {
            tools.Add(Row("管理设备角色…", () => Guard(() => ManageRoles())));
            if (Project.HasPanel) PanelTools();
            DeviceCatalog? catalog = null;
            try { catalog = DeviceExtensionStore.Local.Read(); }
            catch (Exception e) when (e is not OutOfMemoryException) { tools.Add(Hint(e.Message)); }
            foreach (var role in roles)
            {
                if (catalog == null) break;
                var domain = role.Driver.Domain;
                try { catalog.Authorize(role.Driver, DeviceAudience.Studio); }
                catch (InvalidDataException)
                {
                    tools.Add(Row(role.Id + " · 检查授权", () => Guard(() => ManageRoles(role.Id))));
                    continue;
                }
                Group(domain.Title + " · " + role.Id, "instrument", []);
                foreach (var primitive in domain.Available(role.Link))
                {
                    var item = new PaletteEntry(BlockKind.Device, role.Id, primitive.Method.Name);
                    var button = Row(primitive.Title, () => Guard(() => AddTool(item)));
                    Decorate(button, domain == SimulationRuntime.Source ? "supply" : domain == SimulationRuntime.Load ? "load" : "instrument");
                    button.Name = "DeviceTool." + role.Id + "." + primitive.Method.Name;
                    button.ToolTipText = role.Id + "  /  " + DriverDraft.Signature(primitive.Method) + "    单击或拖入流程";
                    groups[^1].Buttons.Add(button);
                    tools.Add(button);
                    palette.Add(button, item);
                }
            }
            if (!Project.HasPanel && !Project.HasInspectionPlan) PanelTools();
        }
        foreach (var library in Project.Libraries ?? [])
        {
            string heading = library.Pin.ToString();
            Group(heading,"templates",[]);
            var group = groups[^1];
            foreach (var node in library.Content.Nodes.Where(n => n.Public))
            {
                var item = new PaletteEntry(BlockKind.Component,library.Pin.Id,node.Key);
                var button = Row(node.Title,() => Guard(() => AddTool(item)));
                Decorate(button,"library");
                button.ToolTipText = library.Pin + " / " + node.Key + "    单击或拖入流程";
                group.Buttons.Add(button);
                tools.Add(button);
                palette[button] = item;
            }
        }
        Group("收藏", "favorite", _favorites.Order());
        Group("流程控制", "flow", [BlockKind.Group, BlockKind.Sweep, BlockKind.IfFail, BlockKind.IfPass, BlockKind.Break]);
        Group("仪器操作", "instrument", [BlockKind.Supply, BlockKind.Load, BlockKind.Read]);
        Group("测试与判定", "check", [BlockKind.Check, BlockKind.ErrorPercent, BlockKind.Wait, BlockKind.Note, BlockKind.Retest, BlockKind.Report]);
        Group("信号分析", "signal", [BlockKind.Capture, BlockKind.Filter, BlockKind.Rms, BlockKind.Span, BlockKind.Spectrum,
            BlockKind.CrossingFrequency, BlockKind.DutyCycle,
            BlockKind.Mean, BlockKind.Minimum, BlockKind.Maximum, BlockKind.StdDev, BlockKind.Gain, BlockKind.Channel, BlockKind.Window]);
        Group("公式与运算", "limits", [BlockKind.Constant, BlockKind.Add, BlockKind.Subtract, BlockKind.Multiply,
            BlockKind.Divide, BlockKind.Ratio, BlockKind.Absolute, BlockKind.Lesser, BlockKind.Greater, BlockKind.ConvertUnit]);
        Group("条件与循环", "flow", [BlockKind.Repeat, BlockKind.Continue, BlockKind.IfInside, BlockKind.IfOutside, BlockKind.Call,
            BlockKind.Parallel, BlockKind.Cleanup]);
        Group("高级扩展", "scripts", [BlockKind.Script]);
        tools.Add(empty);
        search.Observe(TextBox.TextProperty, _ => Filter());
        search.KeyDown += (_, e) =>
        {
            if (e.IsDown && e.Key == (int)SimpleSharp.Gui.Key.Escape) { search.Text = ""; e.Handled = true; }
        };
        Filter();
        return palette;
    }
}

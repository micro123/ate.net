using Ate.Components;
using Ate.Controls;
using Ate.Outputs;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Charts;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Rendering;

namespace Ate;

public sealed partial class VisualDesk
{
    internal DesktopDomains Domains { get; init; } = DesktopDomains.Current;
    internal Func<string[]?>? ChooseLibraries;
    internal Func<string,string?>? ExportLibrary;
    private string _libraryId = "", _libraryNode = "";
    private ComponentLibrary[]? _candidate;
    private Extraction? _extract;
    private string _extractedFrom = "";

    private void ResetLibraries()
    {
        _libraryId = _libraryNode = _extractedFrom = "";
        _candidate = null;
        _extract = null;
        _conditionEdit = null;
    }

    private void ShowLibrary(string id,string key = "")
    {
        ResetLibraries();
        _libraryId = id;
        _libraryNode = key;
        Page = "工程引用";
        Refresh();
    }

    private void ExtractSelected()
    {
        var selection = SelectedForest();
        if (selection.Length == 0) throw new InvalidDataException("请先在序列中选择一段计算或判定步骤");
        var block = selection[^1];
        var prefix = FreeKey("local.package",(Project.Libraries ?? []).Select(l => l.Pin.Id));
        var pending = ComponentAuthor.Extract(Project,selection.Select(b => b.Id),prefix,1,"check",block.Title);
        BeginLibraryEdit(pending);
    }

    private void BeginLibraryEdit(Extraction draft)
    {
        ResetLibraries();
        _extract = draft;
        _extractedFrom = ProjectDigest;
        Page = "工程引用";
        Refresh();
    }

    private void LoadLibraries()
    {
        if (ChooseLibraries?.Invoke() is not { Length:>0 } files) return;
        LoadLibraries(files.Select(ComponentLibrary.Read).ToArray());
    }

    private void LoadLibraries(ComponentLibrary[] items)
    {
        if (items.Select(l => l.Id).Distinct().Count() != items.Length)
            throw new InvalidDataException("每个包标识请选择一个版本");
        if (items.Any(i => Project.Libraries?.Any(l => l.Pin.Id == i.Id && l.Pin != i.Pin()) == true))
        {
            ResetLibraries();
            _candidate = items;
            Page="工程引用";
            Refresh();
            return;
        }
        if (Project.Pcs != null && items.SingleOrDefault(l => l.Id == PcsLibrary.Id) is { Catalog:not null } incoming)
        {
            if (items.Length != 1) throw new InvalidDataException("原方案升级请单独选择检测目录，其他引用可在新副本中添加");
            BeginUpgrade(() => incoming);
            return;
        }
        var next = Project.Reference(items);
        ResetLibraries();
        _libraryId = items[0].Id;
        if (next.Digest() == ProjectDigest) Refresh();
        else Edit(next);
        Status = $"已锁定 {items.Length} 个组件包，可从节点工具箱拖入";
    }

    private bool SaveLibrary(ComponentLibrary library)
    {
        string name = library.Id + "-v" + library.Version + ".atelib";
        if (ExportLibrary?.Invoke(name) is not { Length:>0 } path) return false;
        if (!path.EndsWith(".atelib",StringComparison.OrdinalIgnoreCase)) path += ".atelib";
        library.Save(path);
        Status = "已导出    " + Path.GetFileName(path);
        return true;
    }

    private void LibrariesPage(Panel tools,ScrollViewer board,Panel props)
    {
        var list = new Panel { Padding=new(16),Spacing=7 };
        board.Content = list;
        if (_conditionEdit != null) { ConditionEditor(tools,list,props,_conditionEdit); return; }
        var locks = Project.Libraries ?? [];
        tools.Add(Key("添加引用",() => Guard(LoadLibraries)),
            Row("新建工况组件",() => Guard(() => EditConditions(EfficiencyLibrary.Create().Nodes.Single(),true))),
            Row("返回测试序列",() => Guard(() => { Page="测试序列"; Refresh(); })));
        if (_extract != null || _candidate != null)
            tools.Add(Row("取消本次编辑",() => Guard(() => ShowLibrary(_libraryId))));
        var catalog = Domains.Catalog;
        if (catalog.Error != null) tools.Add(Hint(catalog.Error));
        if (catalog.Installed.Count > 0) tools.Add(Section("已安装领域包"));
        foreach (var domain in catalog.Installed)
        {
            bool locked = locks.Any(l => l.Pin == domain.Pin);
            var button = Row((locked ? "已引用  " : "＋  ") + domain.Library.Title, () => Guard(() =>
            {
                if (locked) ShowLibrary(domain.Pin.Id);
                else LoadLibraries(catalog.References(domain.Pin));
            }));
            button.AccessibleName = "领域包 " + domain.Pin.Id;
            button.ToolTipText = $"{domain.Pin}    {domain.Roles}";
            tools.Add(button);
        }
        tools.Add(Section($"已锁定    {locks.Length}"));
        var selected = locks.FirstOrDefault(l => l.Pin.Id == _libraryId) ?? locks.FirstOrDefault();
        foreach (var item in locks)
        {
            var button = Row(item.Pin.ToString(),() => Guard(() => ShowLibrary(item.Pin.Id)),
                item == selected && _candidate == null && _extract == null);
            Decorate(button,"library");
            button.ToolTipText = item.Content.Title;
            tools.Add(button);
        }
        if (_candidate != null) { ReviewLibraries(list,props,_candidate); return; }
        if (_extract != null) { EditLibrary(list,props,_extract); return; }
        if (Project.Tables is { } tables)
        {
            var owned = (Project.Inspections?.Scopes ?? []).Select(s => s.Table).ToHashSet();
            if (owned.Count != 0)
                tools.Add(Row($"检测方案 · {owned.Count} 张表",() => Guard(() => ShowPcs("准备清单"))));
            if (tables.Length > owned.Count) tools.Add(Section("工程记录表"));
            foreach (var table in tables.Where(t => !owned.Contains(t.Key)))
            {
                var button = Row(table.Title,() => Guard(() =>
                {
                    var owner = Project.Blocks.FirstOrDefault(b => b.Component?.Inputs.Any(i => i.Table == table.Key) == true);
                    if (owner != null) { LocateStep(owner.Id); return; }
                    var remaining = tables.Where(t => t.Key != table.Key).ToArray();
                    Edit(Project with { Tables=remaining.Length == 0 ? null : remaining });
                }));
                button.Text = Project.Blocks.Any(b => b.Component?.Inputs.Any(i => i.Table == table.Key) == true)
                    ? table.Title + " · " + table.Key : "移除未绑定表 · " + table.Key;
                tools.Add(button);
            }
        }
        if (selected == null)
        {
            list.Add(new TextBlock { Text="从测试步骤制作组件包",FontSize=22 },
                Hint("在测试序列选中同层的计算和判定步骤，右键选择“提取为组合节点”。输入连线将转换为公开端口。"),
                Section("已有组件包"), Hint("点“添加引用”选择 .atelib 及依赖。每个实例独立配置，工程保留锁定的完整定义。"));
            if (Project.Blocks.FirstOrDefault(b => b.Id == Selected) is { } step && ComponentRules.Supported(step.Kind))
                props.Add(Key("提取当前步骤",() => Guard(ExtractSelected)));
            props.Add(Row("打开负载扫描示例",() => Guard(() =>
            {
                Replace(VisualExamples.LoadSweep(),null);
                LocateStep("test");
            })));
            Status = "未添加组件包   ·   浏览与引用不会执行算法";
            return;
        }
        var library = selected.Content;
        _libraryId = library.Id;
        var available = library.Nodes.Where(n => n.Public).ToArray();
        if(library.Blueprint!=null)
        {
            var projectName=Field(list,"领域工程名称",Project.Name);
            list.Add(Hint("按库模板重建当前工程，使用默认操作设置。可以撤销，工位配置另行核对。"),
                Row("应用领域工程模板",()=>Guard(()=>{
                    var dependencies=locks.Where(l=>l.Pin.Id!=library.Id).Select(l=>l.Content).ToArray();
                    Edit(ProgramBlueprint.Create(projectName.Text,library,dependencies));
                    ProgramGo("测试流程");
                })));
        }
        foreach (var method in library.Methods??[])
        {
            list.Add(Section(method.Title+" · v"+method.Version),
                Hint(string.Join("，",method.Inputs.Select(i=>i.Id+" "+i.Unit))+" → "+string.Join("，",method.Outputs.Select(i=>i.Id))),
                Row("引用测试项 "+method.Id,()=>Guard(()=>{
                    var next=Project.UseMethod(library.Id,method.Id);
                    Edit(next);
                    ProgramGo("测试项库",method.Id);
                })));
        }
        var node = available.FirstOrDefault(n => n.Key == _libraryNode) ?? available.FirstOrDefault();
        tools.Add(Section("公开节点"));
        foreach (var n in available)
            tools.Add(Row(n.Title,() => Guard(() => ShowLibrary(library.Id,n.Key)),n == node));
        if (node!=null) PresentNode(list,library,node);
        var impact = Project.Affected(library.Id);
        var pin = Hint($"{selected.Pin}\nSHA-256   {selected.Pin.Digest[..16]}…");
        pin.ToolTipText = selected.Pin.Digest;
        props.Add(Section("版本与来源"),pin);
        if (catalog.Find(selected.Pin) is { } installed)
        {
            var roles = Hint("已安装    运行" + (installed.Viewer != null ? " · 查看" : "") +
                (installed.Designer != null ? " · 编辑" : ""));
            if(installed.Designer!=null)
                props.Add(Row("领域工作区",()=>Guard(()=>OpenDomainPage(selected))));
            roles.ToolTipText = installed.Roles;
            props.Add(roles);
        }
        foreach (var dependency in library.Dependencies) props.Add(Hint("依赖  " + dependency));
        if (library.Catalog != null && Project.Inspections?.Package != library.Id)
        {
            props.Add(Key(Project.Pcs == null ? "为当前序列启用方案" : "升级为组件工程",() => Guard(() => BeginUpgrade(() => library))),
                Hint($"检测目录需要 {library.Catalog.Stations} 个工位。启用前可核对影响，不会自动更改工位。"));
        }
        else if (node!=null)
        {
            props.Add(Key("添加到序列",() => Guard(() =>
            {
                var item = new PaletteEntry(BlockKind.Component,library.Id,node.Key);
                var block = NewTool(item);
                Page="测试序列";
                Add(block);
            })));
            if (library.Catalog != null) props.Add(Row("打开检测方案",() => Guard(() => ShowPcs("项目清单"))));
        }
        props.Add(Row("导出锁定版本",() => Guard(() => SaveLibrary(library))));
        if (node?.Conditions != null && library.Catalog == null)
            props.Add(Row("另存为本地组件",() => Guard(() => EditConditions(node,false))));
        if (node?.Steps.Length > 0)
            props.Add(Row("另存为本地组件",() => Guard(() =>
            {
                string name = FreeKey("local.copy",locks.Select(l => l.Pin.Id));
                BeginLibraryEdit(new(new(name,1,library.Title,[node]),[],[],""));
            })));
        props.Add(Section($"引用位置   {impact.Length}"));
        foreach (var block in Project.Blocks.Where(b => b.Component?.Package == library.Id))
            props.Add(Row(block.Title + " · " + block.Id,() => Guard(() => LocateStep(block.Id))));
        foreach (string link in impact.Where(s => !s.StartsWith("实例 "))) props.Add(Hint(link));
        props.Add(Row("移除引用",() => Guard(() => Edit(Project.RemoveLibrary(library.Id)))));
        Status = "已锁定    " + selected.Pin + "    选择其他版本可预览差异，原发布包保持不变";
    }

    private void ReviewLibraries(Panel list,Panel props,ComponentLibrary[] incoming)
    {
        var summary = new Panel { Spacing=4 };
        list.Add(new TextBlock { Text="核对组件版本",FontSize=21 },summary);
        foreach (var lib in incoming)
        {
            if (Project.Libraries?.Any(l => l.Pin.Id == lib.Id) != true)
            {
                list.Add(Section("新增  " + lib.Pin()));
                continue;
            }
            var review = Project.Review(lib);
            list.Add(Section($"{review.Before}   →   {review.After}"),
                Hint($"SHA-256   {review.Before.Digest[..16]}…   →   {review.After.Digest[..16]}…"));
            foreach (string change in review.Changes) list.Add(Hint(change));
            props.Add(Section($"引用位置   {review.Affected.Length}"));
            foreach (string location in review.Affected) props.Add(Hint(location));
        }
        try
        {
            var rebind = Project.Inspections is { } plan && incoming.Any(l => l.Id == plan.Package)
                ? Project.RebindInspections(incoming) : null;
            var next = rebind?.Project ?? Project.ReplaceLibraries(incoming);
            bool rulesChanged = rebind?.Clauses.Length > 0;
            var current = ProjectDigest;
            if (rulesChanged)
            {
                var affected = rebind!.Clauses;
                var evidence = rebind.Evidence;
                summary.Add(Hint($"判据或算法变更 {affected.Length} 项    ·    条款 {string.Join("、",affected)}"));
                summary.Add(Hint($"保留原始记录和材料。切换后需重新复核 {evidence.Length} 条检查记录。 " + string.Join("、",evidence)));
                try { ExtensionStore.Verify(next); }
                catch (InvalidDataException e) { summary.Add(Hint("发布和执行前请补齐依赖    " + e.Message)); }
            }
            list.Add(Key(rulesChanged ? "确认重绑并重新复核" : "确认切换版本",() => Guard(() =>
            {
                if (ProjectDigest != current) throw new InvalidDataException("工程已更改，请重新核对版本");
                ResetLibraries();
                _libraryId = incoming[0].Id;
                Edit(next);
                Status = rulesChanged ? $"已重绑，{rebind!.Evidence.Length} 条记录需重新复核，可撤销" : "版本已切换，可撤销";
            })));
        }
        catch (InvalidDataException error)
        {
            list.Add(new TextBlock { Text=error.Message,Wrap=true,Foreground=Color.FromRgb(0xa22f24) },
                Hint("请先在原工程调整引用或解除冲突，再重新选择。"));
        }
        Status = "当前工程尚未改变    仅通过绑定检查后可整体切换";
    }
}

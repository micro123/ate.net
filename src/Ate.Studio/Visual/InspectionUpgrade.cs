using Ate.Components;
using Ate.Visual;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

namespace Ate;

public sealed partial class VisualDesk
{
    private sealed record UpgradePreview(VisualProject Source,PcsUpgrade Change,string? DependencyError);
    private UpgradePreview? _upgrade;
    private InspectionCatalog? ActiveCatalog => Project.Inspections?.Library(Project).Content.Catalog;
    private InspectionSection? InspectionSectionFor(int item) =>
        ActiveCatalog?.Sections.Single(s => s.Node == PcsLibrary.Key(item));

    private bool HasMeasurementForms(int item) => InspectionSectionFor(item) is { } section
        ? section.Forms.Length != 0 : PcsPlan.Measures.Values.Any(s => s.Item == item);

    private void ChooseInspectionLibrary()
    {
        if (Project.Libraries?.FirstOrDefault(l => l.Pin.Id == PcsLibrary.Id) is { } locked)
        {
            BeginUpgrade(() => locked.Content);
            return;
        }
        if (ChooseLibraries?.Invoke() is not { Length:>0 } files) return;
        if (files.Length != 1) throw new InvalidDataException("请选择一份 PCS 检测目录组件包");
        BeginUpgrade(() => ComponentLibrary.Read(files[0]));
    }

    // Nothing is written during review. In particular the source document can have unsaved edits.
    private void BeginUpgrade(Func<ComponentLibrary> load)
    {
        var source = Project;
        if (source.Inspections != null) throw new InvalidDataException("当前工程已启用检测目录");
        PcsWork("正在核对检测目录与记录", token =>
        {
            var library = load();
            token.ThrowIfCancellationRequested();
            var draft = source.Pcs != null ? source : source with
            {
                Pcs=new(), Template=source.Template ?? PcsPlan.StandardReport,
                Model=source.Blocks.Length == 0 && source.Model == "DC5" ? "PCS" : source.Model
            };
            var change = draft.Upgrade(library);
            var next = change.Project;
            ComponentRules.CheckCalls(next);
            next.Display?.Check(next);
            token.ThrowIfCancellationRequested();
            string? dependency = null;
            try { ExtensionStore.Verify(next); }
            catch (InvalidDataException e) { dependency = e.Message; }
            return Task.FromResult(new UpgradePreview(source,change with { Before=source.Digest() },dependency));
        },preview =>
        {
            if (source != Project) throw new InvalidDataException("工程已更改，请重新核对");
            _upgrade = preview;
            Page = "检测方案";
            Refresh();
            foreach (string area in new[] { "Board", "Inspector", "Tools" })
                Shell.Find<ScrollViewer>(area).VerticalOffset = 0;
        });
    }

    private void ReviewUpgrade(UpgradePreview preview,Panel tools,Panel list,Panel props)
    {
        var change = preview.Change;
        var next = change.Project;
        var set = next.Inspections!;
        var reference = set.Library(next);
        var catalog = reference.Content.Catalog!;
        bool create = preview.Source.Pcs == null && _path == null;
        var pin = reference.Pin;
        void Cancel() => Guard(() => ShowPcs("项目清单"));
        tools.Add(Section("核对检测方案"),Row("取消转换",Cancel));
        list.Add(PcsTitle(preview.Source.Pcs == null ? "启用组件检测方案" : "升级为组件工程"),
            Hint($"{pin}    /    {catalog.Calculation}    ·    {catalog.Sections.Length} 个项目    ·    {catalog.Panels.Length} 个页面"),
            Hint(change.Summary),Section("执行范围"),
            Hint($"工位   {preview.Source.Operation.Order}  →  {next.Operation.Order}    ·    " +
                (next.RequiredSerial == "" ? "运行时录入序列号" : "保留方案指定的序列号")),
            Hint("仅使用仿真或导入记录。工况、专项读数和签收证据随工程保存。原计算版的运行记录单独保留。"));
        string[] fields = ["项目","原步骤","公开节点","记录"];
        const string columns = "2.1*,1.2*,1.4*,*";
        list.Add(Section("受影响的步骤"),PcsBand(SpecLine(columns,fields)));
        foreach (var b in next.Blocks.Where(b => b.IsPcsItem()))
        {
            var table = next.Tables!.Single(t => t.Key == b.Component!.Inputs.Single(i => i.Key == "records").Table);
            list.Add(PcsLine(columns,PcsCell(b.Title),PcsCell(b.Id),PcsCell(b.Component!.Node),
                PcsCell($"{table.Records.Length} / {table.Rows.Items.Count}")));
        }
        if (change.Items == 0) list.Add(Hint("保留当前序列。启用后可从项目清单或节点工具箱添加检测步骤。"));
        static TextBlock Digest(string label,string value)
        {
            var text = Hint($"{label}    {value[..16]}…");
            text.ToolTipText = value;
            return text;
        }
        props.Add(Section("SHA-256"),Digest("当前",change.Before),Digest("转换预览",next.Digest()),
            Digest("组件包",pin.Digest),Section("发布与执行"));
        var disabled = next.DisabledSteps();
        var modules = next.Blocks.Where(b => b.Component != null && !disabled.Contains(b.Id))
            .Select(b => next.ResolveComponent(b.Component!).Managed?.Module).OfType<LibraryPin>().Distinct().ToArray();
        if (modules.Length == 0) props.Add(Hint("已选步骤不需要安装托管扩展。"));
        foreach (var module in modules) props.Add(Digest(module.ToString(),module.Digest));
        if (preview.DependencyError != null)
            props.Add(Hint(preview.DependencyError),Hint("可先保存工程。发布和复算前需要补齐所用扩展。"));
        else if (modules.Length != 0) props.Add(Hint("本机登记与摘要相符，未执行算法。"));
        props.Add(Key(create ? "确认启用方案" : "另存升级工程",() => Guard(() => AcceptUpgrade(preview,create))),
            Row("取消并返回",Cancel),
            Hint(create ? "增加单台工位限制，应用后可撤销。" : "未保存的编辑随新副本保留。另存时按文件名更新工程名称与摘要，不会覆盖原文件。"));
        Status = "当前工程尚未改变    ·    请先核对工位、记录和执行依赖";
    }

    private void AcceptUpgrade(UpgradePreview preview,bool create)
    {
        if (_upgrade != preview || ProjectDigest != preview.Change.Before)
            throw new InvalidDataException("工程已变更，请重新核对");
        var next = preview.Change.Project;
        if (create)
        {
            Edit(next);
            ShowPcs("项目清单");
            Status = "已启用检测目录    ·    单台 A 工位    ·    可撤销";
            return;
        }
        string name = Name.Text.Trim();
        if (ChooseSavePath?.Invoke(name[..Math.Min(name.Length,40)] + "-components.atevis") is not { Length:>0 } file) return;
        if (!file.EndsWith(".atevis",StringComparison.OrdinalIgnoreCase)) file += ".atevis";
        string path = Path.GetFullPath(file);
        if (StringComparer.OrdinalIgnoreCase.Equals(path,_path) || File.Exists(path))
            throw new IOException("为保留原工程，请另存到新文件");
        var copy = next with { Name=Path.GetFileNameWithoutExtension(path) };
        WriteSnapshot(copy,path,false,null,default);
        Replace(copy,path,saveCurrent:false);
        RecentProjects(path);
        Checkpoint();
        ShowPcs("准备清单");
        Status = $"已另存组件工程    {Path.GetFileName(path)}    ·    原文件未改动";
    }
}

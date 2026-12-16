using Ate.Visual;
using ClosedXML.Excel;
using SimpleSharp.Gui.Controls;

namespace Ate;

internal static class SpecWorkbook
{
    internal static readonly string[] Columns = ["测试项", "型号", "单位", "下限", "上限"];

    internal static void Export(string path, Spec[] specs)
    {
        using var book = new XLWorkbook();
        var sheet = book.AddWorksheet("规格");
        for (int i = 0; i < Columns.Length; i++) sheet.Cell(1, i + 1).Value = Columns[i];
        var header = sheet.Range(1, 1, 1, Columns.Length);
        header.Style.Font.Bold = true;
        header.Style.Font.FontColor = XLColor.White;
        header.Style.Fill.BackgroundColor = XLColor.FromHtml("#075FAB");
        sheet.SheetView.FreezeRows(1);
        sheet.Column(1).Width = 32;
        sheet.Columns(2, 5).Width = 18;
        int row = 1;
        foreach (var spec in specs)
        {
            ++row;
            sheet.Cell(row, 1).Value = spec.Name;
            sheet.Cell(row, 2).Value = spec.Model;
            sheet.Cell(row, 3).Value = spec.Unit;
            sheet.Cell(row, 4).Value = spec.Low;
            sheet.Cell(row, 5).Value = spec.High;
        }
        using var stream = new MemoryStream();
        book.SaveAs(stream);
        ReportTemplate.WriteNew(path, stream.ToArray());
    }

    internal static Spec[] Import(string path)
    {
        using var book = new XLWorkbook(path);
        if (!book.TryGetWorksheet("规格", out var sheet)) throw new InvalidDataException("工作簿缺少“规格”表");
        var specs = new List<Spec>();
        foreach (var row in sheet.RowsUsed())
        {
            int n = row.RowNumber();
            if (row.CellsUsed().Any(c => c.HasFormula || c.Address.ColumnNumber > Columns.Length))
                throw new InvalidDataException($"第 {n} 行含公式或额外列，请粘贴为值并保留五列");
            if (n == 1)
            {
                if (!Columns.Select((s, i) => row.Cell(i + 1).GetString() == s).All(x => x))
                    throw new InvalidDataException("表头应为 " + string.Join("、", Columns));
                continue;
            }
            double Read(int i) => row.Cell(i).DataType == XLDataType.Number ? row.Cell(i).GetDouble()
                : throw new InvalidDataException($"第 {n} 行{Columns[i - 1]}应为数值");
            specs.Add(new(row.Cell(1).GetString().Trim(), row.Cell(3).GetString().Trim(),
                Read(4), Read(5), row.Cell(2).GetString().Trim()));
        }
        if (sheet.FirstRowUsed()?.RowNumber() != 1 || specs.Count == 0)
            throw new InvalidDataException("请保留标题和至少一行规格");
        return [..specs];
    }
}

public sealed partial class VisualDesk
{
    internal Func<bool, string?>? ChooseSpecFile;

    private void WorkbookTools(Panel tools, ScrollViewer board)
    {
        tools.Add(Row("导出 Excel", () => Guard(() =>
        {
            if (ChooseSpecFile?.Invoke(true) is not { } path) return;
            if (!path.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)) path += ".xlsx";
            SpecWorkbook.Export(path, Project.Specs);
            Status = $"已导出 {Project.Specs.Length} 条规格    " + path;
        })), Row("导入并比较 Excel", () => Guard(() =>
        {
            if (ChooseSpecFile?.Invoke(false) is not { } path) return;
            var next = Project with { Specs = SpecWorkbook.Import(path) };
            next.Validate();
            var old = Project.Specs.ToDictionary(s => (s.Name, s.Model));
            var incoming = next.Specs.ToDictionary(s => (s.Name, s.Model));
            var preview = new Panel { Padding = new(12), Spacing = 6 };
            preview.Add(Section("规格比较    当前工程 → 工作簿"));
            int count = 0;
            string Limits(Spec? s) => s == null ? "—" : $"{N(s.Low)} … {N(s.High)} {s.Unit}";
            foreach (var id in old.Keys.Union(incoming.Keys))
            {
                var before = old.GetValueOrDefault(id);
                var after = incoming.GetValueOrDefault(id);
                if (before == after) continue;
                string change = before == null ? "新增" : after == null ? "删除" : "修改";
                preview.Add(Section($"{change}    {id.Name}    {(id.Model == "" ? "通用" : id.Model)}    {Limits(before)} → {Limits(after)}"));
                count++;
            }
            if (count != 0)
                preview.Add(Key($"应用 {count} 项变更", () => Guard(() => { _spec = null; Edit(next); })));
            else preview.Add(Section("规格相同"));
            preview.Add(Row("返回规格库", Refresh));
            board.Content = preview;
            Status = "正在预览，应用后整表替换，未列出的原规格会删除。";
        })));
    }
}

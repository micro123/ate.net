using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Rendering;

namespace Ate;

public sealed partial class VisualDesk
{
    private Panel StackEditor(Dictionary<Button, BlockKind> palette, ScrollViewer board)
    {
        board.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        var stack = new Panel { Padding = new(12), Spacing = 4 };
        var disabled = Project.DisabledSteps();
        var rows = new Dictionary<Button, Block>();
        var levels = new Dictionary<string, int> { [""] = -1 };
        Status = "拖到积木上半部插在之前，下半部插在之后。拖到容器中间放入内部。";
        void EnableDrop(Button source, Block? existing, BlockKind kind)
        {
            void Drag(Point point, bool commit)
            {
                if (!source.IsPressed || Busy) return;
                if (source.WindowBounds.Contains(point) || !board.WindowBounds.Contains(point))
                {
                    if (!commit) Status = "拖到目标积木，松开以放置";
                    return;
                }
                var (row, target) = rows.FirstOrDefault(pair => pair.Key.WindowBounds.Contains(point));
                if (row != null) DropAt(existing?.Id, kind, target, row.WindowBounds, point, commit);
                else if (existing == null && rows.Count == 0)
                {
                    if (commit) Guard(() => Add(kind));
                    else Status = "松开以添加第一步";
                }
                else Status = "请拖到目标积木上";
            }
            source.PointerMove += (_, e) => Drag(e.WindowPosition, false);
            source.PointerUp += (_, e) => Drag(e.WindowPosition, true);
        }
        foreach (var (button, kind) in palette) EnableDrop(button, null, kind);
        foreach (var b in Project.Blocks)
        {
            int level = levels[b.Id] = levels[b.Parent] + 1;
            var row = Row("", () => Guard(() => Select(b.Id)), Selected == b.Id);
            rows[row] = b;
            row.Height = 44;
            row.Margin = new(level * 22, 0, 0, 0);
            row.HorizontalContentAlignment = Alignment.Stretch;
            row.BorderColor = Color.FromRgb(b.Container ? 0x7553A6u : b.Judge ? 0x087B62u : 0x6294C2u);
            var grid = new Grid { ColumnSpec = "128,*,*" };
            string[] cells = [Label(b.Kind), (disabled.Contains(b.Id) ? "[停用] " : "") + b.Title, Summary(Project.Resolve(b))];
            for (int i = 0; i < cells.Length; i++)
            {
                var text = new TextBlock { Text = cells[i], Wrap = false, ScrollOnOverflow = true,
                    Foreground = i == 0 ? row.BorderColor : Color.FromRgb(0x193450),
                    VerticalAlignment = Alignment.Center, Margin = new(6,0) };
                Grid.SetColumn(text, i);
                grid.Add(text);
            }
            row.Content = grid;
            EnableDrop(row, b, b.Kind);
            stack.Add(row);
        }
        if (rows.Count == 0) stack.Add(Section("从左侧拖入第一块积木"));
        return stack;
    }
}

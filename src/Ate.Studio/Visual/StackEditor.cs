using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Rendering;

namespace Ate;

public sealed partial class VisualDesk
{
    private sealed class Brick(Button header) : Panel
    {
        internal void SetFields(Grid? fields)
        {
            if (Children.Count > 1) RemoveChild(Children[1]);
            if (fields != null) Add(fields);
            header.NormalColor = fields == null ? Color.White : Color.FromRgb(0xDCECFB);
        }
    }

    private sealed class BrickStack() : EditorList("积木")
    {
        internal readonly List<(int First, int Last)> Groups = [];
        internal readonly Dictionary<string, Brick> Bricks = [];
        private Brick? _active;

        internal void EditRow(string id, Grid fields)
        {
            _active?.SetFields(null);
            _active = Bricks[id];
            _active.SetFields(fields);
        }

        internal float HeaderOffset(string id, float top)
        {
            // Closing an editor above the clicked header moves it up by the field height.
            if (_active != null && _active.Bounds.Y < Bricks[id].Bounds.Y)
            {
                var old = _active.Children[1];
                return Math.Max(0, top - old.Bounds.Height - old.Margin.Vertical);
            }
            return top;
        }

        protected override void OnRender(RenderContext draw)
        {
            var rail = Color.FromRgb(0x9376B8);
            foreach (var (first, last) in Groups)
            {
                var start = Children[first].Bounds;
                var end = Children[last].Bounds;
                float x = start.X + 9;
                draw.FillRect(new(x, start.Bottom, 2, end.Bottom - start.Bottom), rail);
                draw.FillRect(new(x, end.Bottom - 2, 12, 2), rail);
            }
        }
    }

    private Grid BrickFields(params (string Name, TextBox Source)[] fields)
    {
        var grid = new Grid { ColumnSpec = string.Join(",", fields.Select(_ => "68,*")), Height = 36, Margin = new(12, 2) };
        for (int i = 0; i < fields.Length; i++)
        {
            var (name, source) = fields[i];
            var label = new TextBlock { Text = name, VerticalAlignment = Alignment.Center, Margin = new(6, 0),
                Wrap = false, ScrollOnOverflow = true };
            var input = new TextBox { Text = source.Text, ToolTipText = name + "，回车应用" };
            input.Observe(TextBox.TextProperty, e => { if (source.Text != e.NewValue) source.Text = e.NewValue; });
            source.Observe(TextBox.TextProperty, e => { if (input.Text != e.NewValue) input.Text = e.NewValue; });
            input.KeyDown += (_, e) =>
            {
                if (!e.IsDown || e.Key != (int)SimpleSharp.Gui.Key.Enter) return;
                e.Handled = true;
                Guard();
            };
            Grid.SetColumn(label, 2 * i);
            Grid.SetColumn(input, 2 * i + 1);
            grid.Add(label, input);
        }
        return grid;
    }

    private BrickStack StackEditor(Dictionary<Button, PaletteEntry> palette, ScrollViewer board, Grid? fields)
    {
        board.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        var stack = new BrickStack { Padding = new(12), Spacing = 4 };
        var disabled = Project.DisabledSteps();
        var rows = new Dictionary<Control, Block>();
        var levels = new Dictionary<string, int> { [""] = -1 };
        Status = "拖到积木上半部插在之前，下半部插在之后。拖到容器中间放入内部。";
        void EnableDrop(Button source, Block? existing, PaletteEntry kind)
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
                    if (commit) Guard(() => AddTool(kind));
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
            int index = rows.Count;
            var row = Row("", () =>
            {
                if (Selected == b.Id) return;
                float top = stack.HeaderOffset(b.Id, board.VerticalOffset);
                Guard(() =>
                {
                    Inspect(b);
                    board.SetValue(ScrollViewer.VerticalOffsetProperty, top);
                });
            });
            row.Height = 44;
            if (b.Container)
            {
                int last = SubtreeEnd(Project.Blocks, index) - 1;
                if (last > index) stack.Groups.Add((index, last));
            }
            row.HorizontalContentAlignment = Alignment.Stretch;
            row.BorderColor = Color.FromRgb(b.Container ? 0x7553A6u : b.Judge ? 0x087B62u : 0x22659Eu);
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
            EnableDrop(row, b, new(b.Kind));
            var brick = new Brick(row);
            brick.Add(row);
            stack.Bricks.Add(b.Id, brick);
            brick.Margin = new(level * 22, 0, 0, 0);
            rows[brick] = b;
            stack.Add(brick);
        }
        if (fields != null) stack.EditRow(Selected, fields);
        if (rows.Count == 0) stack.Add(Section("从左侧拖入第一块积木"));
        return stack;
    }
}

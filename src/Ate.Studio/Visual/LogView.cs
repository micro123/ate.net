using System.Collections.ObjectModel;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Rendering;

namespace Ate;

internal sealed class LogView : ListView<long>
{
    internal sealed record Line(long Id, string Time, string Station, string Level, string Message);
    private readonly ObservableCollection<Line> _lines = [];
    private long _id;
    private bool _follow = true;
    internal IReadOnlyList<Line> Lines => _lines;

    public LogView()
    {
        ItemHeight = 26;
        AlternatingRowBackground = Color.FromRgb(0xF5F8FB);
        Connect(_lines, line => line.Id, line =>
        {
            var row = new Grid { ColumnSpec = "119,66,60,*", Margin = new(10, 0) };
            for (int i = 0; i < 4; i++)
            {
                var text = new TextBlock { Wrap = false, ScrollOnOverflow = true, VerticalAlignment = Alignment.Center };
                Grid.SetColumn(text, i);
                row.Add(text);
            }
            Display(row, line);
            return row;
        }, Display);
        ContextMenu = new([
            new MenuAction("暂停滚动", () => _follow = false),
            new MenuAction("跟随最新", () => { _follow = true; Follow(); }),
            new MenuSeparator(),
            new MenuAction("清空输出", ClearLog)
        ]);
    }

    protected override void OnArrange(Size finalSize)
    {
        bool resized = Math.Abs(finalSize.Height - ViewportHeight) > 0.1f;
        if (resized && finalSize.Height >= 22)
        {
            // Fit whole lines when following the tail, including after resizing the dock.
            float rows = Math.Max(1, MathF.Round(finalSize.Height / 26));
            ItemHeight = Math.Max(22, finalSize.Height / rows);
        }
        base.OnArrange(finalSize);
        if (resized) Follow();
    }

    private static void Display(Control view, Line line)
    {
        var cells = ((Grid)view).Children;
        void Cell(int column, string text, uint color)
        {
            var label = (TextBlock)cells[column];
            label.Text = text;
            label.Foreground = Color.FromRgb(color);
            label.ToolTipText = text;
        }
        Cell(0, line.Time, 0x52667A);
        Cell(1, line.Station == "" ? "工程" : "工位 " + line.Station, 0x354D63);
        Cell(2, line.Level, line.Level switch
        {
            "错误" or "超限" or "失败" => 0xB3271C, "合格" => 0x006D51, _ => 0x075FAB
        });
        Cell(3, line.Message, 0x152B3E);
    }

    internal void ClearLog() => _lines.Clear();
    internal void Write(string level, string message, string station = "")
    {
        if (_lines.Count == 2000) _lines.RemoveAt(0);
        _lines.Add(new(++_id, DateTime.Now.ToString("HH:mm:ss.fff"), station, level, message.ReplaceLineEndings("  ")));
        Follow();
    }
    private void Follow()
    {
        if (_follow && ItemCount > 0) ScrollIntoView(ItemCount - 1);
    }
}

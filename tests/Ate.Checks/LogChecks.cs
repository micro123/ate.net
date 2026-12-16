using Ate;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

internal static partial class VisualChecks
{
    private static void LogFilters(TestSession ui, VisualDesk desk, string root, Action<Control> click, bool capture)
    {
        var search = desk.Shell.Find<TextBox>("LogSearch");
        var station = desk.Shell.Find<ComboBox>("LogStation");
        var level = desk.Shell.Find<ComboBox>("LogLevel");
        var count = desk.Shell.Find<TextBlock>("LogCount");
        var reset = desk.Shell.Find<Button>("LogReset");
        var log = desk.Log;
        int total = log.Lines.Count;
        void Choose(ComboBox box, int index)
        {
            click(box);
            for (int i = 0; i < index; i++) ui.PressKey(Key.Down);
            ui.PressKey(Key.Enter);
            ui.WaitForIdle();
            Check(box.SelectedIndex == index, $"filter index {box.SelectedIndex} expected {index}");
        }
        Choose(station, 4);
        Choose(level, 1);
        Check(log.ItemCount == 3 && count.Text == $"3 / {total}", "only problems " + count.Text);
        click(search);
        ui.CommitText("超限");
        ui.WaitForIdle();
        Check(log.ItemCount == 2 && log.Lines.Count == total, "combine keyword and source and type");
        ui.PressKey(Key.Enter);
        Check(log.SelectedIndex == 0, "first match");
        ui.PressKey(Key.Enter, KeyModifiers.Shift);
        Check(log.SelectedIndex == 1, "wrap backwards");
        ui.PressKey(Key.Escape);
        Check(search.Text == "" && log.ItemCount == 3, "keep filters on escape");
        ui.CommitText("loadsweep");
        Check(log.ItemCount == 1, "case insensitive");
        ui.PressKey(Key.Escape);
        ui.CommitText("4.92 V");
        ui.WaitForIdle();
        Check(log.ItemCount == 1 && ((TextBlock)((Grid)log.GetRealizedItem(0)!).Children[3]).Text.Contains("4.92 V"),
            "filtered text");
        if (capture)
        {
            using var file = File.Create("build/validation/log-filter.png");
            PngImage.Write(file, 1440, 900, ui.Screenshot());
        }
        var detail = log.Lines.Single(l => l.Problem && l.Station == "D" && l.Message.Contains("4.92 V")).Detail;
        string path = Path.Combine(root, "filtered.txt");
        log.ChooseExportPath = () => path;
        click(log.GetRealizedItem(0)!);
        ui.PressKey(Key.E, KeyModifiers.Ctrl);
        Check(File.Exists(path) && File.ReadAllText(path) == detail && detail.Contains("[test]"), "export match " + desk.Status);
        File.WriteAllText(path, "keep");
        ui.PressKey(Key.E, KeyModifiers.Ctrl);
        Check(File.ReadAllText(path) == "keep" && desk.Status.StartsWith("日志导出失败"), "log export collision");
        ui.PressKey(Key.C, KeyModifiers.Ctrl);
        ui.PressKey(Key.Enter);
        ui.WaitForIdle();
        Check(desk.Selected == "test" && desk.Status == detail, "locate " + desk.Status);
        click(search);
        search.Select(0, search.Text.Length);
        ui.PressKey(Key.V, KeyModifiers.Ctrl);
        Check(search.Text == detail, "copy filtered row");
        search.Text = "4.92 V";
        search.Select(4, 0);
        ui.CommitText("0");
        Check(log.ItemCount == 0, "no matches");
        log.Write("错误", "4.920 V", "A");
        log.Write("执行", "4.920 V", "D");
        Check(log.ItemCount == 0, "live filters exclude");
        log.Write("错误", "4.920 V", "D");
        Check(log.ItemCount == 1 && count.Text == $"1 / {total + 3}", "live filters include");
        click(reset);
        Check(log.ItemCount == total + 3 && !reset.IsEnabled && search.Text == "" &&
            station.SelectedIndex == 0 && level.SelectedIndex == 0, "restore original log");
        click(log.GetRealizedItem(log.ItemCount - 1)!);
        ui.PressKey(Key.F, KeyModifiers.Ctrl);
        ui.CommitText("D");
        Check(search.Text == "D", "Ctrl+F in log");
        click(reset);

        log.ClearLog();
        station.SelectedIndex = 5;
        log.Write("发布", "old");
        for (int i = 0; i < 1999; i++) log.Write("执行", "hidden", "B");
        Check(log.ItemCount == 1 && count.Text == "1 / 2000", "retained match");
        log.Write("发布", "new");
        ui.WaitForIdle();
        Check(log.ItemCount == 1 && ((TextBlock)((Grid)log.GetRealizedItem(0)!).Children[3]).Text == "new",
            "evict oldest match");
        log.ClearLog();
        Check(log.ItemCount == 0 && count.Text == "0 / 0", "clear filtered output");
        click(reset);
    }
}

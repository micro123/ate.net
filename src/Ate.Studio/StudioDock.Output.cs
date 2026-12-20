using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

namespace Ate;

internal sealed partial class StudioDock
{
    private Action _fitOutput = null!, _focusOutput = null!, _resetOutput = null!;

    private void BindOutput(DslComponent panel, DataGrid<int> errors)
    {
        var body = (Grid)panel.Root;
        var results = panel.Find<DataGrid<int>>("Results");
        var transcript = panel.Find<TextBox>("Transcript");
        var summary = panel.Find<TextBlock>("ResultSummary");
        var time = panel.Find<TextBlock>("ResultTime");
        var footer = panel.Find<Grid>("ResultFooter");

        _fitOutput = () =>
        {
            if (body.Bounds.Width <= 0) return;
            float width = body.Bounds.Width;
            bool run = _model.OutputIsRun;
            summary.Visible = width >= (run ? 425 : 355);
            time.Visible = width >= (run ? 550 : 454);
            footer.Visible = body.Bounds.Height >= 195;
            results.ItemHeight = body.Bounds.Height < 160 ? 25 : 31;
            float available = Math.Max(455, width - 16);
            float first = Math.Clamp(MathF.Round(available * .18f), 98, 166);
            float second = MathF.Round((available - first) * (run ? .34f : .31f));
            float third = MathF.Round((available - first) * (run ? .25f : .36f));
            results.ColumnDefinitions = [
                new("module", run ? "扫描点" : "模块", first),
                new("file", run ? "测量项" : "程序集", second),
                new("entry", run ? "实测值" : "入口类型", third),
                new("result", run ? "判定及规格" : "调试符号", available - first - second - third)];
        };
        _viewSizes.Add(body.Observe(Control.BoundsProperty, change =>
        {
            if (change.NewValue.Size != change.OldValue.Size) _fitOutput();
        }));
        _viewSizes.Add(errors.Observe(Control.BoundsProperty, change =>
        {
            if (change.NewValue.Width <= 0 || change.NewValue.Width == change.OldValue.Width) return;
            float available = Math.Max(475, change.NewValue.Width - 16);
            float path = Math.Clamp(MathF.Round(available * .31f), 148, 245);
            errors.ColumnDefinitions = [
                new("code", "编号", 84), new("location", "文件与位置", path),
                new("message", "说明", available - path - 84)];
        }));
        _resetOutput = () =>
        {
            results.HorizontalOffset = results.VerticalOffset = 0;
            _fitOutput();
        };
        _focusOutput = () => _window.Application.Dispatcher.TryPost(() =>
        {
            if (_disposed || !body.IsEffectivelyVisible) return;
            if (_model.ShowOutputLog)
            {
                transcript.Context?.TryFocus(transcript);
                transcript.Select(0, 0);
            }
            else results.Context?.TryFocus(results);
        });
        transcript.KeyDown += (_, e) =>
        {
            if (!e.IsDown || e.Handled || e.Key != (int)Key.Escape) return;
            e.Handled = true;
            _model.SwitchLog(false);
        };
        results.ItemActivated += (_, _) => _model.OpenOutputSource();
        errors.ItemActivated += (_, _) => _model.LocateDiagnostic();
    }
}

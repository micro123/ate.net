using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

namespace Ate;

internal sealed partial class StudioDock
{
    private Action _resetInspection = null!;

    private void BindInspection(DslComponent panel)
    {
        var body = panel.Find<Grid>("InspectionBody");
        var columns = panel.Find<Grid>("Columns");
        var compact = panel.Find<Grid>("CompactBar");
        var toggle = panel.Find<Button>("SwitchPane");
        var stack = panel.Find<Grid>("StackPane");
        var right = panel.Find<Grid>("ValuePane");
        var frames = panel.Find<ListView<int>>("Frames");
        var values = panel.Find<DataGrid<int>>("Values");
        var detail = panel.Find<Grid>("Detail");
        var text = panel.Find<TextBox>("DetailText");
        bool showStack = false;

        void Fit()
        {
            float width = body.Bounds.Width;
            if (width <= 0) return;
            bool narrow = width < 570;
            compact.Visible = narrow;
            stack.Visible = !narrow || showStack;
            right.Visible = !narrow || !showStack;
            columns.ColumnSpec = narrow ? (showStack ? "*,0" : "0,*") : "*,2.6*";
            toggle.Text = showStack ? "查看变量" : "查看调用栈";
            panel.Find<Grid>("Scope").Visible = !narrow && body.Bounds.Height >= 132;
        }

        _viewSizes.Add(body.Observe(Control.BoundsProperty, change =>
        {
            if (change.NewValue.Size != change.OldValue.Size) Fit();
        }));
        _viewSizes.Add(values.Observe(Control.BoundsProperty, change =>
        {
            float width = change.NewValue.Width;
            if (width <= 0 || width == change.OldValue.Width) return;
            float available = Math.Max(196, width - 56 - 84 - 16);
            float name = MathF.Round(available * .47f);
            values.ColumnDefinitions = [
                new("source", "来源", 56), new("name", "名称或表达式", name),
                new("value", "值", available - name), new("type", "类型", 84)];
        }));
        toggle.Click += (_, _) =>
        {
            showStack = !showStack;
            Fit();
        };
        frames.ItemActivated += (_, _) => _model.LocateFrame();

        void CloseDetail()
        {
            detail.Visible = false;
            text.Text = "";
        }

        values.ItemActivated += (_, _) =>
        {
            if (!_model.ScriptPaused || _model.InspectionRows.FirstOrDefault(r => r.Id == values.SelectedKey) is not { } row) return;
            text.Text = $"{row.Name}    ({row.Type})\n{row.Value}";
            detail.Visible = true;
            text.Context?.TryFocus(text);
            text.Select(0, 0);
        };
        void ReturnToGrid()
        {
            CloseDetail();
            values.Context?.TryFocus(values);
        }
        text.KeyDown += (_, e) =>
        {
            if (!e.IsDown || e.Handled || e.Key != (int)Key.Escape) return;
            e.Handled = true;
            ReturnToGrid();
        };
        panel.Find<Button>("CloseDetail").Click += (_, _) => ReturnToGrid();
        _resetInspection = () =>
        {
            CloseDetail();
            showStack = false;
            values.ClearSelection();
            values.HorizontalOffset = values.VerticalOffset = frames.VerticalOffset = 0;
            Fit();
        };
        Fit();
    }
}

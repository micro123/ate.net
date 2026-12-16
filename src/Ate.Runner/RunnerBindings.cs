using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;

namespace Ate.Runner;

// Reposition the four existing editors, keeping each station's binding and keyboard focus.
public sealed class RunnerBindings : IDisposable
{
    private readonly GuiWindow _window;
    private readonly RunnerWindow _view;
    private readonly RunnerModel _model;
    private readonly IDisposable _resize;
    private readonly TextBox[] _inputs;
    private bool? _compact;

    public RunnerBindings(GuiWindow window, RunnerWindow view)
    {
        _window = window;
        _view = view;
        _model = view.ViewModel;
        _model.LayoutChanged += Apply;
        _model.PropertyChanged += UpdateVerdict;
        _model.EditingDone += Dismiss;
        _inputs = "ABCD".Select(station => view.Find<TextBox>("Input" + station)).ToArray();
        foreach (var input in _inputs) input.KeyDown += Next;
        window.VirtualKeyboard.BindLayout(SerialKeyboard());
        window.VirtualKeyboard.ConfigureOnEdit(window, VirtualKeyboardActivation.OnTouchEdit,
            options: new(Presentation: VirtualKeyboardPresentation.Overlay) { AllowWithHardwareKeyboard = true });
        _resize = view.Root.Observe(Control.BoundsProperty, _ => Resize());
        Resize();
    }

    // Three rows leave a visible editor even at 800 x 480. Keys keep SimpleSharp's minimum target.
    private static VirtualKeyboardLayout SerialKeyboard()
    {
        static IEnumerable<VirtualKey> Keys(string values) => values.Select(c => new VirtualKey("input-" + c,
            c.ToString(), Text:c.ToString(), Shifted:char.IsLetter(c) ? char.ToLowerInvariant(c).ToString() : null, CapsSensitive:char.IsLetter(c)));
        return new("serial", [new("serial", [
            [.. Keys("QWERTYUIOP789"), new("back", "退格", Edit:VirtualKeyAction.Backspace, Repeat:true)],
            [.. Keys("ASDFGHJKL-456"), new("all", "全选", Edit:VirtualKeyAction.SelectAll)],
            [.. Keys("ZXCVBNM_0123"), new("case", "Aa", Edit:VirtualKeyAction.Caps), new("close", "收起", Edit:VirtualKeyAction.Hide)]
        ])]);
    }

    private void UpdateVerdict(object? sender, System.ComponentModel.PropertyChangedEventArgs change)
    {
        if (change.PropertyName?.StartsWith("State") == true || change.PropertyName?.StartsWith("Serial") == true ||
            change.PropertyName?.StartsWith("Summary") == true) UpdateCards();
        if (change.PropertyName is not ("StateA" or "StateB" or "StateC" or "StateD")) return;
        var (id, value) = change.PropertyName switch
        {
            "StateA" => ("A", _model.StateA), "StateB" => ("B", _model.StateB), "StateC" => ("C", _model.StateC),
            _ => ("D", _model.StateD)
        };
        _view.Find<TextBlock>("Result" + id).Foreground = Color.FromRgb(value.Split(' ')[0] switch
        {
            "合格" => 0x116737u, "超限" or "异常" or "待复核" => 0xB12230u, "运行中" => 0x075FABu, _ => 0x364D64u
        });
    }

    private void Dismiss() => _window.VirtualKeyboard.Hide();

    private void Resize()
    {
        bool compact = _window.ClientSize.Width < 940 || _window.ClientSize.Height < 600;
        if (_compact == compact) return;
        _compact = compact;
        ((Grid)_view.Root).RowSpec = compact ? "46,64,*,46,68" : "58,88,*,56,86";
        _view.Find<Grid>("Body").ColumnSpec = compact ? "*,268" : "3*,2*";
        _view.Find<Grid>("Actions").ColumnSpec = compact ? "120,*,120,194" : "156,*,156,240";
        Apply();
    }

    private readonly List<(Tile Tile, TextBlock View)> _cards = [];

    private void UpdateCards()
    {
        foreach (var (tile, view) in _cards)
            view.ToolTipText = view.Text = DashboardLayout.Display(tile, c => c switch
            {
                'A' => (_model.SerialA, _model.StateA, _model.SummaryA),
                'B' => (_model.SerialB, _model.StateB, _model.SummaryB),
                'C' => (_model.SerialC, _model.StateC, _model.SummaryC),
                _ => (_model.SerialD, _model.StateD, _model.SummaryD)
            });
    }

    private void BindCards()
    {
        var host = _view.Find<Border>("Dashboard");
        _cards.Clear();
        host.Child = null;
        host.Visible = _model.Package?.Visual?.Dashboard.Length > 0;
        if (!host.Visible) return;
        var tiles = _model.Package!.Visual!.Dashboard;
        int rows = tiles.Max(t => t.Y + t.Height);
        var grid = new Grid
        {
            Height = rows * 36, RowSpec = string.Join(",", Enumerable.Repeat("*", rows)),
            ColumnSpec = string.Join(",", Enumerable.Repeat("*", DashboardLayout.Columns))
        };
        foreach (var tile in tiles)
        {
            var value = new TextBlock { Wrap = false, ScrollOnOverflow = true, VerticalAlignment = Alignment.Center };
            var card = new Border { Margin = new(2), Padding = new(5), Child = value,
                BackgroundColor = Color.FromRgb(0xE7F1FA) };
            Grid.SetColumn(card, tile.X);
            Grid.SetRow(card, tile.Y);
            Grid.SetColumnSpan(card, tile.Width);
            Grid.SetRowSpan(card, tile.Height);
            grid.Add(card);
            _cards.Add((tile, value));
        }
        host.Child = grid;
        UpdateCards();
    }

    private void Apply()
    {
        BindCards();
        var plan = _model.Operation;
        bool tiles = plan.Layout == "tiles";
        var cards = _view.Find<Grid>("Cards");
        cards.RowSpec = _model.Single ? "64,*" : tiles ? "*,*" : "*,*,*,*";
        foreach (char station in "BCD") _view.Find<Grid>("Slot" + station).Visible = !_model.Single;
        _view.Find<TextBlock>("PcsProfile").Visible = _model.Single;
        cards.ColumnSpec = tiles ? "*,*" : "*";
        for (int i = 0; i < plan.Order.Length; i++)
        {
            char station = plan.Order[i];
            var slot = _view.Find<Grid>("Slot" + station);
            var input = _view.Find<TextBox>("Input" + station);
            var result = _view.Find<TextBlock>("Result" + station);
            Grid.SetRow(slot, tiles ? i / 2 : i);
            Grid.SetColumn(slot, tiles ? i % 2 : 0);
            var detail = _view.Find<TextBlock>("Note" + station);
            detail.Visible = tiles && _compact != true;
            slot.RowSpec = tiles ? _compact == true ? "40,*" : "*,58,*" : "*";
            result.FontSize = tiles && _compact != true ? 21 : 17;
            slot.ColumnSpec = tiles ? "44,*" : "44,*,122";
            Grid.SetColumn(result, tiles ? 1 : 2);
            Grid.SetRow(input, tiles ? 1 : 0);
            Grid.SetColumn(input, tiles ? 0 : 1);
            Grid.SetColumnSpan(input, tiles ? 2 : 1);
        }
    }

    private void Next(object? sender, KeyEventArgs key)
    {
        if (!key.IsDown || key.Key != (int)Key.Enter || _model.Running || _model.Finished || !_model.Loaded) return;
        var order = _model.Operation.Order;
        for (int i = 0; i < order.Length; i++)
        {
            var input = _view.Find<TextBox>("Input" + order[i]);
            if (!ReferenceEquals(sender, input)) continue;
            key.Handled = true;
            if (string.IsNullOrWhiteSpace(input.Text)) return;
            Dismiss();
            if (i + 1 < order.Length) _window.Context.TryFocus(_view.Find<TextBox>("Input" + order[i + 1]));
            // A scanner Enter never triggers a confirmation or a test.
            return;
        }
    }

    public void Dispose()
    {
        _resize.Dispose();
        _model.LayoutChanged -= Apply;
        _model.PropertyChanged -= UpdateVerdict;
        _model.EditingDone -= Dismiss;
        // The window owns the mounted component and may have already disposed its name scope.
        foreach (var input in _inputs) input.KeyDown -= Next;
        if (!_window.IsClosed) _window.VirtualKeyboard.ConfigureOnEdit(_window, false);
    }
}

using Ate;
using Ate.Views;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Charts;
using SimpleSharp.Gui.Core;
using SimpleSharp.Gui.Dsl;

return DesktopThread.Run(() =>
{
    using var app = new Application(BackendKind.Auto) { Theme = ConsoleTheme.Value };
    using var window = new GuiWindow(app, "ATE.NET  |  四工位操作台", 1100, 680,
        args.Contains("--fullscreen") ? WindowTarget.Fullscreen : WindowTarget.Window);
    var storage = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ate.Net", "Simulation");
    var model = new ConsoleViewModel(storage, app.Dispatcher, engineer: !args.Contains("--operator"));
    var console = new OperatorConsole(model);
    window.Mount(console);
    using var bindings = ConsoleBindings.Attach(window, console);
    model.CloseRequested += window.RequestClose;
    try { app.Run(window); }
    finally
    {
        model.ShutdownAsync().GetAwaiter().GetResult();
    }
    return 0;
});

public static class ConsoleBindings
{
    public static IDisposable Attach(GuiWindow window, OperatorConsole console)
    {
        var scope = console.Find<WaveformView>("Scope");
        console.ViewModel.FitRequested += () => window.Application.Dispatcher.TryPost(() =>
        {
            if (!console.ViewModel.HasTrace) return;
            scope.Fit();
            var range = scope.GetChannelRange("voltage");
            double pad = range.Span * .1;
            scope.SetChannelRange("voltage", new(range.Minimum - pad, range.Maximum + pad));
        });
        console.ViewModel.ArchiveChanged += () =>
        {
            window.VirtualKeyboard.Hide();
            window.Application.Dispatcher.TryPost(() =>
            {
                if (console.ViewModel.HistoryOpen && console.ViewModel.ArchiveTrace)
                    console.Find<ComponentHost>("Archive").MountedComponent?.Find<WaveformView>("HistoryScope").Fit();
            });
        };
        console.ViewModel.HideKeyboard += () => window.VirtualKeyboard.Hide();
        var scanner = console.Find<ComponentHost>("Continuous").MountedComponent!.Find<TextBox>("Scanner");
        scanner.KeyDown += (_, key) =>
        {
            if (key.IsDown && !key.Handled && key.Key == (int)Key.Enter && console.ViewModel.LineOpen)
            {
                console.ViewModel.Assign();
                key.Handled = true;
            }
        };
        var input = console.Find<TextBox>("SerialInput");
        var options = new VirtualKeyboardOptions(Presentation: VirtualKeyboardPresentation.Overlay)
            { AllowWithHardwareKeyboard = true };
        window.VirtualKeyboard.ConfigureOnEdit(window, VirtualKeyboardActivation.OnEdit, options: options);
        console.ViewModel.EditorChanged += open =>
        {
            if (!open) { window.VirtualKeyboard.Hide(); return; }
            window.Application.Dispatcher.TryPost(() =>
            {
                if (!console.ViewModel.EditorOpen) return;
                window.Context.TryFocus(input);
                input.Select(0, input.Text.Length);
                window.VirtualKeyboard.TryShow(input, out _, options);
            });
        };
        // Grid specs are ordinary CLR setters. Keep the DSL layout and adjust it only at the breakpoint.
        var monitor = console.Find<Grid>("Monitor");
        var header = console.Find<Grid>("TableHeader");
        var review = console.Find<Grid>("ReviewKeys");
        var defaults = (monitor.RowSpec, header.ColumnSpec, Review: review.ColumnSpec);
        bool compact = false;
        void Resize()
        {
            bool small = window.ClientSize.Height < 575 || window.ClientSize.Width < 960;
            if (compact == small) return;
            compact = small;
            monitor.RowSpec = small ? "40,*,36,68" : defaults.RowSpec;
            header.ColumnSpec = small ? "52,*,92,114,84,86" : defaults.ColumnSpec;
            review.ColumnSpec = small ? "80,80,80,80,*,122,122" : defaults.Review;
            foreach (string row in new[] { "RowA", "RowB", "RowC", "RowD" })
                if (console.Find<ComponentHost>(row).MountedComponent is { } component)
                    component.Find<Grid>("Cells").ColumnSpec = header.ColumnSpec;
        }
        Resize();
        return console.Root.Observe(Control.BoundsProperty, _ => window.Application.Dispatcher.TryPost(Resize));
    }
}

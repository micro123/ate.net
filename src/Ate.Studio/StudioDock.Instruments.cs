using Ate.Views;
using SimpleSharp.Gui.Charts;
using SimpleSharp.Gui.Controls;

namespace Ate;

internal sealed partial class StudioDock
{
    private readonly Dictionary<string, (InstrumentPanel View, Action Fit)> _instruments = [];

    internal InstrumentPanel Panel(string role) => _instruments[role].View;

    private void OpenInstrument(InstrumentViewModel model)
    {
        string id = "@instrument-" + model.Role;
        if (!_instruments.ContainsKey(model.Role))
        {
            var view = new InstrumentPanel(model);
            void Fit() => _window.Application.Dispatcher.TryPost(() =>
            {
                if (_disposed || !model.HasSamples) return;
                var trace = view.Find<WaveformView>("Trace");
                trace.Fit();
                var range = trace.GetChannelRange("manual");
                double pad = range.Span * 0.1;
                trace.SetChannelRange("manual", new(range.Minimum - pad, range.Maximum + pad));
            });
            var tab = new DockItem
            {
                ItemId = id, Title = model.Role, Kind = DockItemKind.Document, CanAutoHide = false,
                Content = view.Root
            };
            _layout.Add(tab);
            _instruments.Add(model.Role, (view, Fit));
            model.Fit += Fit;
            if (!_workspace.HideAsync(id).GetAwaiter().GetResult().Succeeded)
                throw new InvalidOperationException("添加仪器面板失败。");
        }
        Request(id);
    }

    private void DisposeInstruments()
    {
        foreach (var (view, fit) in _instruments.Values)
        {
            view.ViewModel.Fit -= fit;
            view.Dispose();
        }
        _instruments.Clear();
    }
}

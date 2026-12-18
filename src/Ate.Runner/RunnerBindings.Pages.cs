using Ate.Controls;
using Ate.Outputs;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Dsl;

namespace Ate.Runner;

public sealed partial class RunnerBindings
{
    private readonly Dictionary<string,VisualOutputs> _pageObservers = [];
    private ViewDeck Deck => _view.Find<ViewDeck>("Deck");
    private long _pageGeneration;
    private bool _pageQueued;

    private void UpdatePages(string? property)
    {
        if (property == nameof(RunnerModel.Viewing))
        {
            SizeRows();
            _pageGeneration++;
            _pageQueued = false;
            if (!_model.Viewing) { Deck.Clear(); return; }
            var source = _model.Package!.Visual!;
            Deck.Configure(_model.DisplayPages,OutputCatalog.For(source),source.Operation.Order,actualStations:VisibleStations);
            RenderPage();
        }
        if (property == nameof(RunnerModel.Finished) && _model.Viewing) RenderPage();
    }

    private void ObservePage(NodeEvent e)
    {
        if (!_pageObservers.TryGetValue(e.Station,out var observer)) return;
        observer.Observe(e);
        if (_model.Viewing && !_pageQueued && (!_model.Independent || _model.Selected == e.Station))
        {
            _pageQueued = true;
            var generation = _pageGeneration;
            var dispatcher = Application.Current!.Dispatcher;
            _ = RefreshLater();
            async Task RefreshLater()
            {
                await Task.Delay(100).ConfigureAwait(false);
                dispatcher.TryPost(() =>
                {
                    if (_window.IsClosed || _pageGeneration != generation) return;
                    _pageQueued = false;
                    if (_model.Viewing && !_model.Finished) RenderPage();
                });
            }
        }
    }

    private void RenderPage()
    {
        if (_model.Finished)
            Deck.Show(_model.CompletedOutputs ?? new(Guid.Empty,[]),error:_model.OutputError);
        else Deck.Show(VisualOutputs.Frame(VisibleStations.Where(_pageObservers.ContainsKey).Select(id => _pageObservers[id])),live:true);
    }
}

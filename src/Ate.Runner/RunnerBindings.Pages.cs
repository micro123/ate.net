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
        if (property == nameof(RunnerModel.Running) && _model.Running)
        {
            _pageObservers.Clear();
            if (!_model.HasPages || _model.Package?.Visual is not { } project) return;
            foreach (char id in project.Operation.Order)
            {
                var serial = id switch { 'A' => _model.SerialA, 'B' => _model.SerialB, 'C' => _model.SerialC, _ => _model.SerialD };
                _pageObservers.Add(id.ToString(),new(project,serial));
            }
        }
        if (property == nameof(RunnerModel.Viewing))
        {
            SizeRows();
            _pageGeneration++;
            _pageQueued = false;
            if (!_model.Viewing) { Deck.Clear(); return; }
            var source = _model.Package!.Visual!;
            Deck.Configure(source.Display!.Pages,OutputCatalog.For(source),source.Operation.Order);
            RenderPage();
        }
        if (property == nameof(RunnerModel.Finished))
        {
            if (_model.Viewing) RenderPage();
            if (_model.Finished) _pageObservers.Clear();
        }
    }

    private void ObservePage(NodeEvent e)
    {
        if (!_pageObservers.TryGetValue(e.Station,out var observer)) return;
        observer.Observe(e);
        if (_model.Viewing && !_pageQueued)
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
        else Deck.Show(VisualOutputs.Frame(_pageObservers.Values),live:true);
    }
}

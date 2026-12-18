using Ate.Remote;
using SimpleSharp.Gui.Core;

namespace Ate.Views;

// The socket reader never waits on rendering. Keep a bounded number of updates
// and tell the UI to replace its view from a fresh snapshot on overflow.
internal sealed class TargetConnection : IDisposable
{
    private readonly Lock _gate = new();
    private readonly Queue<Feed> _queue = new();
    private bool _posted, _missed;
    private Action<Feed>? _receive;
    private Action? _closed;
    private readonly IUiDispatcher _dispatcher;
    internal RemoteClient Client { get; }
    internal Subscription Initial { get; private set; } = null!;
    internal bool Resumed { get; private set; }

    private TargetConnection(RemoteClient client, IUiDispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        Client = client;
        Client.Updated += Enqueue;
        Client.Disconnected += Lost;
    }

    internal static async Task<TargetConnection> Open(RemoteClient client, IUiDispatcher dispatcher,
        Target? previous, Snapshot? cursor, CancellationToken token)
    {
        var link = new TargetConnection(client, dispatcher);
        try
        {
            // A cursor belongs to a single listener, visibility policy and filter.
            if (previous == client.Target && cursor?.Policy == client.Welcome.Snapshot.Policy)
            {
                try
                {
                    link.Initial = await client.Call<Subscription>("Subscribe",
                        new Subscribe(null,cursor.ThroughSeq,cursor.Policy),token);
                    link.Resumed = !link.Initial.Gap;
                    return link;
                }
                catch (RemoteError e) when (e.Code == "ScopeChanged") { }
            }
            link.Initial = await client.Call<Subscription>("Subscribe",new Subscribe(),token);
            return link;
        }
        catch { link.Dispose(); throw; }
    }

    internal void Listen(Action<Feed> receive, Action closed)
    {
        lock (_gate)
        {
            _receive = receive;
            _closed = closed;
        }
        Drain();
        _ = CheckConnection();
    }

    // An idle subscriber may receive no events. Detect a broken route even
    // when no debugger lease is held. This probe never advances the UI cursor.
    private async Task CheckConnection()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        try
        {
            while (await timer.WaitForNextTickAsync(Client.Closed).ConfigureAwait(false))
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                await Client.Call<Snapshot>("Snapshot",new Empty(),deadline.Token).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Client.Dispose(); }
    }

    private void Lost() => _dispatcher.TryPost(Drain);

    private void Enqueue(Feed feed)
    {
        lock (_gate)
        {
            if (_queue.Count >= 12) { _queue.Clear(); _missed = true; }
            _queue.Enqueue(feed);
            if (_posted || _receive == null) return;
            _posted = true;
        }
        _dispatcher.TryPost(Drain);
    }

    private void Drain()
    {
        Feed[] updates;
        bool missed;
        lock (_gate)
        {
            if (_receive == null) return;
            updates = _queue.ToArray();
            _queue.Clear();
            missed = _missed;
            _posted = _missed = false;
        }
        foreach (var feed in updates)
        {
            _receive?.Invoke(missed ? feed with { Gap = true } : feed);
            missed = false;
        }
        if (!Client.Connected) _closed?.Invoke();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _receive = null;
            _closed = null;
            _queue.Clear();
        }
        Client.Updated -= Enqueue;
        Client.Disconnected -= Lost;
        Client.Dispose();
    }
}

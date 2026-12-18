using System.Runtime.CompilerServices;
using SimpleSharp.Gui.Automation.Client;
using SimpleSharp.Gui.Automation.Protocol;

namespace Ate.GuiAutomation.Runtime;

// The preview host owns the connection and disposes it on cancellation or failure.
internal static class GuiElementPicker
{
    internal static async Task<IReadOnlyList<AutomationLocatorStep>?> PickAsync(AutomationClient client,
        ulong window, Action ready, CancellationToken token)
    {
        var pick = await client.BeginPickAsync(window, token).ConfigureAwait(false);
        ready();
        while (true)
        {
            await Task.Delay(70, token).ConfigureAwait(false);
            var reply = await client.PollPickAsync(pick, cancellationToken: token).ConfigureAwait(false);
            if (reply.Pending) continue;
            if (reply.Locator is not { } path) return null;
            if (await client.ReadStateAsync(window, path, token).ConfigureAwait(false) is not { Visible: true })
                throw new InvalidOperationException("控件已变化，请重新拾取。");
            return path;
        }
    }

    internal static async IAsyncEnumerable<AutomationLocatorStep[]> ChoicesAsync(AutomationClient client,
        ulong window, [EnumeratorCancellation] CancellationToken token)
    {
        var controls = await client.InspectAsync(window, token).ConfigureAwait(false);
        foreach (var node in controls)
        {
            var control = node.Control;
            var id = control.Properties.GetValueOrDefault("automation_id") as string;
            var byId = !string.IsNullOrEmpty(id);
            if (!control.Visible || !byId && (string.IsNullOrEmpty(control.Name) ||
                control.Name.StartsWith("PART_", StringComparison.Ordinal))) continue;
            AutomationLocatorStep[] path = [new(LocatorRelation.Descendant, control.Type, byId ? id! : control.Name, byId)];
            try
            {
                if (await client.ReadStateAsync(window, path, token).ConfigureAwait(false) is not { Visible: true }) continue;
            }
            catch (AutomationRequestException e) when (e.Status == AutomationStatus.Ambiguous) { continue; }
            yield return path;
        }
    }
}

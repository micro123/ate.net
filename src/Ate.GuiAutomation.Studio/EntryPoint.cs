using Ate.Components;
using Ate.GuiAutomation.Runtime;
using Ate.Visual;
using SimpleSharp.Gui.Automation.Client;

namespace Ate.GuiAutomation.Studio;

internal sealed class EntryPoint : IPanelEditor
{
    public Task<PanelControl[]> PreviewAsync(PanelInstallation install, PanelOperation operation, bool pick,
        Action ready, CancellationToken token) => Preview(install, operation, pick, _ => ready(), token);

    internal static async Task<PanelControl[]> Preview(PanelInstallation install, PanelOperation operation, bool pick,
        Action<PanelProcess> ready, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(45));
        await using var panel = new PanelProcess(install);
        var controls = PanelActions.Controls(operation);
        PanelControl? Match(IReadOnlyList<AutomationLocatorStep> path) =>
            controls.SingleOrDefault(c => path.SequenceEqual(PanelProcess.Locator(c)));
        var found = new List<PanelControl>();
        async Task<bool> Available(PanelControl choice)
        {
            if (await panel.VisibleAsync(choice, deadline.Token).ConfigureAwait(false) == null) return false;
            if (!panel.Client.SupportsSemantic || operation is not (PanelOperation.Click or PanelOperation.Enter)) return true;
            var description = await panel.Client.SemanticAsync(panel.Window, PanelProcess.Locator(choice),
                new("describe"), deadline.Token).ConfigureAwait(false);
            var expected = operation == PanelOperation.Click ? "invoke" : "set_value";
            return description["commands"]?.AsArray().Any(action => action?.GetValue<string>() == expected) == true;
        }
        try
        {
            if (controls.Length == 0) throw new InvalidDataException("当前操作无可选控件。");
            await panel.OpenAsync(deadline.Token).ConfigureAwait(false);
            if (pick)
            {
                var path = await GuiElementPicker.PickAsync(panel.Client, panel.Window, () => ready(panel), deadline.Token)
                    .ConfigureAwait(false);
                if (path != null)
                {
                    if (Match(path) is not { } choice || !await Available(choice).ConfigureAwait(false))
                        throw new InvalidDataException("拾取的控件不支持当前操作，请选择匹配的控件。");
                    found.Add(choice);
                }
            }
            else
            {
                ready(panel);
                await foreach (var path in GuiElementPicker.ChoicesAsync(panel.Client, panel.Window, deadline.Token).ConfigureAwait(false))
                    if (Match(path) is { } choice && await Available(choice).ConfigureAwait(false))
                        found.Add(choice);
            }
            if (!await panel.CloseAsync().ConfigureAwait(false))
                throw new InvalidOperationException("无法确认预览已正常结束。");
            deadline.Token.ThrowIfCancellationRequested();
            return [..found];
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested) { throw new TimeoutException("预览已超时，请重新拾取。"); }
        catch (InvalidDataException) { throw; }
        catch (Exception e) when (e is not OutOfMemoryException)
        { throw new InvalidOperationException("无法连接或关闭直流监视器预览，工程未修改。"); }
    }
}

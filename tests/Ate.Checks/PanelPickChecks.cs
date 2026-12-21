using System.Diagnostics;
using System.Runtime.InteropServices;
using Ate.GuiAutomation.Runtime;
using Ate.Visual;
using SimpleSharp.Gui.Automation.Client;
using Editor = Ate.GuiAutomation.Studio.EntryPoint;

internal static partial class PanelChecks
{
    [DllImport("user32.dll", EntryPoint="PostMessageW")]
    private static extern bool PostMessage(nint handle, uint message, nuint key, nint point);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint handle, out uint processId);
    [StructLayout(LayoutKind.Sequential)]
    private struct ClientRect { internal int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")]
    private static extern bool GetClientRect(nint handle, out ClientRect area);

    // Send a real Win32 gesture only to the child we just launched, without moving the desktop pointer.
    internal static void Gesture(PanelProcess panel, PanelControl control, CancellationToken token)
    {
        var window = panel.Client.ListWindowsAsync(token).GetAwaiter().GetResult().Single();
        var bounds = panel.VisibleAsync(control, token).GetAwaiter().GetResult()!.Bounds;
        Gesture(panel.ProcessId, window, bounds, control.Id);
    }

    internal static void Gesture(int processId, AutomationWindow window, AutomationBounds bounds, string id)
    {
        using var child = Process.GetProcessById(processId);
        var hwnd = VisualChecks.FixtureWindow(processId, window.Title);
        // PostMessage and GetClientRect use the sender's DPI context, the automation bounds are logical.
        Check(GetClientRect(hwnd, out var rect) && window.Width > 0 && window.Height > 0 &&
            Math.Abs(rect.Right - window.Width * rect.Bottom / window.Height) < 4, "unexpected fixture area");
        var x = (int)((bounds.X + bounds.Width / 2) * rect.Right / window.Width);
        var y = (int)((bounds.Y + bounds.Height / 2) * rect.Bottom / window.Height);
        var point = (nint)(x | y << 16);
        Check(x >= 0 && x < rect.Right && y >= 0 && y < rect.Bottom, "target center outside fixture");
        Console.WriteLine($"Pick {id}: {rect.Right} × {rect.Bottom} · {x}, {y}");
        Check(hwnd != 0 && !child.HasExited && GetWindowThreadProcessId(hwnd, out var owner) != 0 && owner == child.Id,
            "fixture must own the Win32 window");
        Check(PostMessage(hwnd, 0x200, 0, point) && PostMessage(hwnd, 0x201, 1, point) && PostMessage(hwnd, 0x202, 0, point),
            "targeted test gesture failed");
    }

    internal static async Task Pick(string folder)
    {
        var install = Fixture(folder);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token = deadline.Token;
        var click = PanelActions.Controls(PanelOperation.Click).Single();
        var enter = PanelActions.Controls(PanelOperation.Enter).Single();
        await using (var panel = new PanelProcess(install))
        {
            await panel.OpenAsync(token);
            var client = panel.Client;
            var path = PanelProcess.Locator(enter);
            await client.FocusAsync(panel.Window, path, token);
            await client.CommitToAsync(panel.Window, path, "5", cancellationToken:token);
            var result = await GuiElementPicker.PickAsync(client, panel.Window, () => Gesture(panel, click, token), token);
            var entered = (await panel.VisibleAsync(enter, token))?.Text == "5";
            Check(result != null && result.SequenceEqual(PanelProcess.Locator(click)) && entered,
                $"Pick must consume both halves of the click without applying. Actual {result?.Last().Selector}, input retained {entered}");
            await client.ClickAsync(panel.Window, result!, token);
            Check((await panel.VisibleAsync(enter, token))?.Text == "", "the next real click applies exactly once");
            Check(await panel.CloseAsync(), "picker target retirement");
        }
        var choices = await Editor.Preview(install, PanelOperation.Read, false, _ => { }, token);
        Check(choices.Select(c => c.Id).Order().SequenceEqual(["current", "voltage"]), "real choices filtered by operation");
        var current = choices.Single(c => c.Id == "current");
        var selected = await Editor.Preview(install, PanelOperation.Read, true, panel => Gesture(panel, current, token), token);
        Check(selected is [var item] && item == current, "target picker and unique readback");
        try
        {
            await Editor.Preview(install, PanelOperation.Enter, true, panel => Gesture(panel, current, token), token);
            throw new InvalidOperationException("picked text display for text entry");
        }
        catch (InvalidDataException e) when (e.Message.Contains("不支持")) { }
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        Process? cancelled = null;
        try
        {
            await Editor.Preview(install, PanelOperation.Click, true, panel =>
            {
                cancelled = Process.GetProcessById(panel.ProcessId);
                cancel.Cancel();
            }, cancel.Token);
            throw new InvalidOperationException("cancelled pick committed a result");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        { Check(cancelled is { HasExited:true }, "cancelled preview leaked its child"); }
        finally { cancelled?.Dispose(); }
        try
        {
            await Editor.Preview(install, PanelOperation.Click, true, panel =>
            {
                using var child = Process.GetProcessById(panel.ProcessId);
                child.Kill();
            }, token);
            throw new InvalidOperationException("closed target committed a result");
        }
        catch (InvalidOperationException e) when (e.Message.Contains("未修改")) { }
        Console.WriteLine("Win32 Pick consumes the gesture, returns canonical controls, filters choices and drains cancellation and exit.");
    }
}

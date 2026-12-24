using Ate;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

internal static class StudioNavigation
{
    internal static void Reveal(TestSession ui, VisualDesk desk, string page)
    {
        ui.WaitForIdle();
        var tabs = (Panel)desk.Shell.Find<ScrollViewer>("Tabs").Content!;
        if (tabs.Children.OfType<Button>().Any(b => b.Text == page && b.Visible)) return;
        var more = desk.Shell.Find<Button>("MorePages").WindowBounds;
        ui.ClickAt(more.X + more.Width / 2, more.Y + more.Height / 2);
        ui.WaitForIdle();
    }
}

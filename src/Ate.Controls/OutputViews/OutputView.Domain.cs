using Ate.Outputs;

namespace Ate.Controls;

public sealed partial class OutputView
{
    private DomainView? _domain;
    private bool _specialized, _viewerFailed;

    internal void BindDomain(DesktopDomains domains, OutputPort port, PageView slot)
    {
        try
        {
            var viewer = domains.CreateView(port,slot);
            if (viewer == null) return;
            if (string.IsNullOrWhiteSpace(viewer.Name) || viewer.Name.Length > 24 || viewer.Content == null ||
                viewer.Show == null) throw new InvalidDataException("专用控件声明不完整");
            DomainContent.Child = viewer.Content;
            _domain = viewer;
            // Prefer the specialized presentation on the package's own template, not on raw evidence pages.
            _specialized = slot.Origin?.Package == port.Library?.Id;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            _viewerFailed = true;
        }
    }

    internal void ToggleViewer()
    {
        if (_domain == null || _content == null || _parents.Count != 0) return;
        _specialized = !_specialized;
        Redraw(_content);
    }

    private bool ShowDomain(ViewContent data)
    {
        if (_parents.Count > 0 || data.OnlyKeys != null) return false;
        if (_domain is { } viewer)
        {
            SwitchViewer.Visible = true;
            SwitchViewer.Text = _specialized ? "通用视图" : viewer.Name;
            SwitchViewer.ToolTipText = SwitchViewer.AccessibleName = "切换到" + SwitchViewer.Text;
            if (!_specialized || !data.Cell.HasValue || data.Cell.Type.Trace && data.Series == null) return false;
            try
            {
                viewer.Show(data);
                DomainContent.Visible = true;
                Empty.Visible = false;
                return true;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                _viewerFailed = true;
                ReleaseDomain();
            }
        }
        return false;
    }

    internal void ReleaseDomain()
    {
        var content = _domain?.Content;
        _domain = null;
        DomainContent.Visible = SwitchViewer.Visible = false;
        DomainContent.Child = null;
        if (content is IDisposable disposable)
            try { disposable.Dispose(); }
            catch (Exception e) when (e is not OutOfMemoryException) { _viewerFailed = true; }
    }
}

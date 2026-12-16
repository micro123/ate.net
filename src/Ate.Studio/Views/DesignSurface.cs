using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;

namespace Ate.Views;

internal sealed partial class DesignSurface : ContainerControl
{
    public DesignSurface() => InitializeLayout();
    protected override Size OnMeasure(Size available) => LayoutRoot.Measure(available);
    protected override void OnArrange(Size finalSize) => LayoutRoot.Arrange(Rect.FromSize(finalSize));
}

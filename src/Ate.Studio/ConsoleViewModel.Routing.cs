using Ate.Scripts;
using SimpleSharp.Gui.Binding;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Mvvm;

namespace Ate;

public sealed partial class ConsoleViewModel
{
    private PropertyGridSource? _routeProperties;
    public PropertyGridSource RouteProperties => _routeProperties ??= new PropertyGridSource([
        PropertyGridField.Create(nameof(RouteDriver), "驱动", () => RouteDriver, value => { RouteDriver = value; return BindingResult.Ok; }),
        PropertyGridField.Create(nameof(RouteChannel), "通道", () => RouteChannel, value => { RouteChannel = value; return BindingResult.Ok; }),
        PropertyGridField.Create(nameof(RouteResource), "资源", () => RouteResource, value => { RouteResource = value; return BindingResult.Ok; })
    ], this);
    private string? _routeBaseline;
    private int _routeIndex;
    [Observable] private bool _routing;
    [Observable] private string _routeTitle = "";
    [Observable] private string _routeDriver = "";
    [Observable] private string _routeChannel = "";
    [Observable] private string _routeResource = "";
    [Observable] private string _routeConsumers = "";

    [Command] private void InspectRoute() => InspectRouteAt(0);

    internal void InspectRouteAt(int index) => StudioAction(() =>
    {
        if (Routing) return;
        var lab = CurrentLab();
        if ((uint)index >= lab.Routes.Length) throw new InvalidDataException("请先在台架中配置设备角色。");
        _routeIndex = index;
        ShowRoute(lab);
        Routing = true;
    });

    private void ShowRoute(LabPlan lab)
    {
        _routeBaseline = _scripts!.Lab;
        var route = lab.Routes[_routeIndex];
        RouteTitle = $"{_routeIndex+1}/{lab.Routes.Length}    {route.Role}    ·    {route.Unit}";
        RouteDriver = route.Driver;
        RouteChannel = route.Channel;
        RouteResource = route.Resource;
        RouteConsumers = string.Join("、", lab.Library.Where(i => i.Role == route.Role).Select(i => i.Name));
    }

    private LabPlan RoutingPlan()
    {
        if (_routeBaseline != _scripts!.Lab)
            throw new InvalidOperationException("台架已经变更。请关闭接线面板并重新打开。");
        return CurrentLab();
    }

    [Command] private void NextRoute() => StudioAction(() =>
    {
        var lab = RoutingPlan();
        var route = lab.Routes[_routeIndex];
        if (route.Driver != RouteDriver || route.Channel != RouteChannel || route.Resource != RouteResource)
            throw new InvalidOperationException("请先应用接线更改，或点关闭放弃。");
        _routeIndex = (_routeIndex + 1) % lab.Routes.Length;
        ShowRoute(lab);
    });

    [Command] private void CloseRoute() => Routing = false;

    [Command] private void ApplyRoute() => StudioAction(() =>
    {
        var lab = RoutingPlan();
        var route = lab.Routes[_routeIndex] with
        {
            Driver = RouteDriver.Trim(), Channel = RouteChannel.Trim(), Resource = RouteResource.Trim()
        };
        lab.Routes[_routeIndex] = route;
        lab.Validate();
        if (ManagedProject) _ = ManagedContract.Bind(lab);
        var draft = _scripts! with { Lab = lab.Text() };
        if (draft != _scripts)
        {
            PushUndo();
            _scripts = draft;
            if (_scriptIndex == 3) EditScript(3);
            else UpdateScriptTitle();
        }
        ShowRoute(lab);
        ScriptStatus = $"已更新草稿    {route.Role} → {route.Driver} / {route.Channel}，请检查并保存。";
    });
}

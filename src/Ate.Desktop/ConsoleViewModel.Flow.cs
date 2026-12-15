using SimpleSharp.Gui.Mvvm;

namespace Ate;

public sealed partial class ConsoleViewModel
{
    private readonly List<CaptureAction> _items = [];
    private int _selectedItem;
    private SampleWindow _sampleWindow;
    [Observable] private bool _flowOpen;
    [Observable] private string _selection = "";
    [Observable] private string _windowLabel = "";

    [Command] private void EditFlow()
    {
        HideKeyboard?.Invoke();
        FlowOpen = true;
        DescribeChange();
    }
    [Command] private void LeaveFlow() => FlowOpen = false;
    [Command] private void AddWait() => Insert(CaptureAction.Wait);
    [Command] private void AddVoltage() => Insert(CaptureAction.Read);
    [Command] private void AddCheck() => Insert(CaptureAction.Check);

    private void Insert(CaptureAction action)
    {
        if (_items.Count >= 8) { Selection = "最多 8 项附加步骤"; return; }
        _selectedItem = _items.Count;
        _items.Add(action);
        DescribeChange();
    }

    [Command] private void NextItem()
    {
        if (_items.Count > 0) _selectedItem = (_selectedItem + 1) % _items.Count;
        DescribeChange();
    }

    [Command] private void MoveUp()
    {
        if (_selectedItem > 0)
        {
            int i = _selectedItem--;
            (_items[i-1], _items[i]) = (_items[i], _items[i-1]);
            DescribeChange();
        }
    }

    [Command] private void RemoveItem()
    {
        if (_items.Count == 0) return;
        _items.RemoveAt(_selectedItem);
        _selectedItem = Math.Max(0, _selectedItem - 1);
        DescribeChange();
    }

    [Command] private void NextWindow()
    {
        _sampleWindow = (SampleWindow)(((int)_sampleWindow + 1) % 3);
        DescribeChange();
    }
}

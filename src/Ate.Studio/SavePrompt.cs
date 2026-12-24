using Ate.Controls;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using static Ate.StudioUi;

namespace Ate;

internal enum SaveDecision { Cancel, Save, Discard }

// The script editor supports Save All and Cancel only. The visual editor also
// offers a separate discard action, with the existing close checks in its owner.
internal sealed class SavePrompt
{
    internal ContentDialog Dialog { get; }
    private readonly Button _save;
    private SaveDecision _choice;

    internal SavePrompt(string title,string names,string saveLabel,bool allowDiscard=false,string? error=null,string discardLabel="不保存退出")
    {
        string detail=allowDiscard ? "不保存将丢失本次修改。" : "将一并保存所有修改过的文件。";
        var heading=Text(title,20,Ink);
        var icon=Surface(DesktopIcons.Create("save",24),9,Tint,false);
        icon.VerticalAlignment=Alignment.Start;
        var files=Text(names,16,Accent);
        files.ToolTipText=names;
        var message=Stack(5,heading,files,Text(detail,14,Muted));
        if (error!=null) message.Add(Surface(Text("保存失败  "+error,14,Danger),8,Rose,false));
        var main=Columns("42,*",icon,message);
        main.ColumnSpacing=14;
        var body=new ScrollViewer {Content=main,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
            AccessibleName="未保存的修改",Focusable=false};
        var layout=new Grid {RowSpec="*,1,36",RowSpacing=14};
        var divider=Rule();
        Grid.SetRow(divider,1);
        Dialog=new ContentDialog {AccessibleName=title,CornerRadius=10,PrimaryButtonText="",SecondaryButtonText="",
            PreferredSize=new(480,198+(names.Length>25?24:0)+(error==null?0:48)),ScrollContent=false,Content=layout};
        void Choose(SaveDecision result)
        {
            _choice=result;
            Dialog.Dismiss();
        }
        var cancel=Command("取消",Dialog.Dismiss);
        _save=Command(saveLabel,()=>Choose(SaveDecision.Save),true);
        var actions=new Grid {ColumnSpec="auto,*,84,126",ColumnSpacing=10};
        if (allowDiscard)
        {
            var discard=Command(discardLabel,()=>Choose(SaveDecision.Discard));
            discard.Foreground=Danger;
            discard.BorderThickness=0;
            discard.HoverColor=Rose;
            discard.Padding=new(6,4);
            actions.Add(discard);
        }
        Grid.SetColumn(cancel,2);
        Grid.SetColumn(_save,3);
        actions.Add(cancel,_save);
        Grid.SetRow(actions,2);
        layout.Add(body,divider,actions);
    }

    internal Task<SaveDecision> Show(GuiWindow window)
    {
        var closed=Dialog.ShowOverlayAsync(window);
        window.Context.TryFocus(_save);
        return Result(closed);
    }
    private async Task<SaveDecision> Result(Task<ContentDialogResult> closed)
    {
        await closed.ConfigureAwait(false);
        return _choice;
    }
}

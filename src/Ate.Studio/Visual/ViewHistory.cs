using Ate.Controls;
using Ate.Outputs;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

namespace Ate;

public sealed partial class VisualDesk
{
    internal void ShowArchivedPages(ArchivedRun record,bool raw = false)
    {
        var frame = VisualOutputs.History(record);
        ShowArchivedPages(record,frame,raw);
    }

    private void ShowArchivedPages(ArchivedRun record,OutputFrame frame,bool raw)
    {
        if (!record.IntegrityVerified || record.Snapshot is not { } project)
            throw new InvalidDataException("归档校验未通过，请查看过程记录");
        var ports = OutputCatalog.For(project);
        var pages = project.Display?.Pages ?? [];
        string explanation = "";
        if (!raw && pages.Any(p => p.Check(ports,project.Operation.Order).Length != 0))
        {
            raw = true;
            explanation = "原页面版本或绑定不可用，正显示归档中的原始结果";
        }
        if (raw || pages.Length == 0)
        {
            var available = ports.Where(p => p.Instance != OutputCatalog.Run &&
                (p.Output != "reading" || !ports.Any(q => q.Instance == p.Instance && q.Output == "values")) &&
                frame.Find(p.Address(),record.Run.StationId) != null).ToArray();
            pages = available.Select((port,i) => new ViewPage("raw"+i,port.Title + " · " + port.Instance,
                [PageView.Create("raw",port.Title,port,ViewSelection.For(port),0,0,w:12,h:8)])).ToArray();
            if (pages.Length == 0) throw new InvalidDataException("归档没有可查看的公开结果，请查看过程记录");
        }
        var board = Shell.Find<ScrollViewer>("Board");
        LeaveDesigner();
        Journal?.Dispose();
        Journal = null;
        var deck = ArchivedDeck = new ViewDeck();
        board.HorizontalScrollBarVisibility = board.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        board.Content = deck;
        deck.Configure(pages,ports,project.Operation.Order,record.Run.StationId);
        deck.Show(frame,error:explanation);
        Transport();
        Status = $"{project.Name}    {record.Run.DutId}    归档只读    " + (raw ? "原始结果" : "已冻结页面");
    }
}

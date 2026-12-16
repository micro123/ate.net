using Ate.Visual;

namespace Ate.Outputs;

public static class ViewExamples
{
    public static VisualProject LoadSweep()
    {
        var project = VisualExamples.LoadSweep() with { Name = "LoadSweepViews" };
        return project.WithDisplay(Stations(project,"test"));
    }

    public static ViewDesign Stations(VisualProject project, string check)
    {
        var ports = OutputCatalog.For(project);
        OutputPort Port(string id, string output) => ports.Single(p => p.Instance == id && p.Output == output);
        var voltage = Port(check,"values");
        PageView Widget(string id,string title,OutputPort port,int x,int y,int w,int h,string? mode = null) =>
            PageView.Create(id,title,port,ViewSelection.For(port),x,y,mode,w,h);
        var state = Port(OutputCatalog.Run,"state");
        var done = Port(OutputCatalog.Run,"progress");
        var serial = Port(OutputCatalog.Run,"serial");
        var panel = new ViewPage("summary","工位概览",[
            Widget("reading",voltage.Title,voltage,0,0,3,2,"reading") with { Precision = 3 },
            Widget("state","工位状态",state,3,0,3,2),
            Widget("done","执行进度",done,0,2,3,2),
            Widget("serial","序列号",serial,3,2,3,2)
        ]);
        var template = ViewTemplate.Extract("station","工位概览",panel,panel.Views.Select(v => v.Id),ports,out var inputs);
        var overview = new ViewPage("overview","工位总览",[]);
        int slot = 0;
        foreach (char id in project.Operation.Order)
        {
            var bindings = inputs.ToDictionary(p => p.Key,p => p.Value with { Station = id.ToString() });
            overview = template.Insert(overview,"station"+id,slot % 2 * 6,slot / 2 * 4,bindings,ports,project.Operation.Order);
            slot++;
        }
        var detail = new ViewPage("detail","单工位详情",[
            Widget("latest",voltage.Title,voltage,0,0,4,2,voltage.Type.Limits == null ? "reading" : "gauge") with { Precision = 3 },
            Widget("cursor","游标读数",voltage,4,0,4,2,"cursor") with { Precision = 3 },
            Widget("progress","执行进度",done,8,0,4,2),
            Widget("trace",voltage.Title + " · 全部测点",voltage,0,2,12,3,"trend") with { Precision = 3 },
            Widget("readings","测点明细",voltage,0,5,6,3,"samples") with { Precision = 3 },
            voltage.Type.Limits != null
                ? Widget("alerts","异常定位",voltage,6,5,6,3,"alerts") with { Precision = 3 }
                : Widget("state","工位状态",state,6,5,6,3)
        ]);
        return new([overview,detail],[template]);
    }
}

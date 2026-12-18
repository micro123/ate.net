using Ate.Visual;

namespace Ate.Outputs;

public static class ViewExamples
{
    public static VisualProject LoadSweep()
    {
        var project = VisualExamples.LoadSweep() with { Name = "LoadSweepViews" };
        return project.WithDisplay(Stations(project,"test"));
    }

    // The generated overview is a repeating panel. Keep custom fixed-station pages literal.
    // Project one group at a time without rewriting the template or its saved bindings.
    public static ViewPage Overview(ViewPage page, string[] ids, string selected, bool editing = false, bool compact = false)
    {
        if (page.Id != "overview" || page.Views.Length == 0 || !page.Views.All(v =>
            v.Origin is { Package: "", Template: "station", Version: 1 } source &&
            v.Binding.Source.Station.Length == 1 && source.Group == "station" + v.Binding.Source.Station))
            return page;
        var panels = page.Views.GroupBy(v => v.Binding.Source.Station).ToArray();
        if (panels.Any(g => g.Count() != 4) || panels.Length > 4) return page;
        // Only identical copies of the built-in panel can change station. Preserve edited sources.
        var first = panels[0].Select(v => v.Binding.Source with { Station = "" }).ToArray();
        if (panels.Skip(1).Any(g => !g.Select(v => v.Binding.Source with { Station = "" }).SequenceEqual(first)))
            return page;
        // The original template occupies four 6 x 4 cells. A hand-edited arrangement
        // must not be stretched or have one of its cells elided.
        for (int i = 0; i < panels.Length; i++)
            if (panels[i].Where((v, j) => v.Bounds != new ViewBounds(i % 2 * 6 + j % 2 * 3,
                i / 2 * 4 + j / 2 * 2, 3, 2)).Any()) return page;
        int size = Math.Min(compact ? 2 : 4, panels.Length);
        int start = Math.Max(0, Array.IndexOf(ids, selected)) / size * size;
        int count = Math.Min(ids.Length - start, size);
        if (count == 4 && ids.SequenceEqual(panels.Select(g => g.Key))) return page;
        int sx = editing || count > 1 ? 1 : 2, sy = editing || count > 2 ? 1 : 2;
        var views = new List<PageView>();
        for (int slot = 0; slot < panels.Length; slot++)
        {
            if (slot >= count)
            {
                if (editing) views.AddRange(panels[slot]);
                continue;
            }
            string id = ids[start + slot];
            foreach (var view in panels[slot])
            {
                var address = view.Binding.Source with { Station = id };
                var cell = view.Bounds;
                views.Add(view with
                {
                    Binding = view.Binding with { Source = address },
                    Bounds = new(cell.X * sx, cell.Y * sy, cell.Width * sx, cell.Height * sy)
                });
            }
        }
        return page with { Views = views.ToArray() };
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

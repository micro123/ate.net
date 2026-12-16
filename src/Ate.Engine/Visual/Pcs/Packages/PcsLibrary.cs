using Ate.Components;
using Ate.Outputs;

namespace Ate.Visual;

// The catalogue is a reusable authoring resource. No instrument addresses, records or signatures.
public static class PcsLibrary
{
    public const string Id = "pcs.inspections";
    internal const string Format = "pcs.2023";
    internal const string Calculation = "PCS-2023.3";
    internal static string Key(int n) => n == 34 ? "efficiency" : "item" + n.ToString("00",System.Globalization.CultureInfo.InvariantCulture);

    internal static readonly InspectionPanel[] Panels =
    [
        new("catalog","项目清单"),new("conditions","工况表"),new("mapping","点表映射"),new("acquire","设备采集"),
        new("recordings","采集记录"),new("events","时序曲线"),new("rules","判据"),new("lab","试验条件"),
        new("instruments","仪器清单"),new("checks","检查证据"),new("forms","专项读数"),new("prepare","准备清单")
    ];

    internal static InspectionSection Section(PcsItem item)
    {
        int n = item.Number;
        var checks = PcsCheck.For(n).Select(c => new InspectionCheck(c.Id,c.Prompt)).ToArray();
        var forms = PcsPlan.Measures.Values.Where(m => m.Item == n).Select(f =>
            new InspectionForm(f.Code,f.Label,f.Hint,f.Fields.Select(p =>
                new InspectionField(p.Name,p.Unit,p.Min,p.Max,p.Integer,p.Parameter,p.Choices)
                {
                    Limit=f.Code == "barrier" ? new("接触防护","不低于 IP2X",2) : null
                }).ToArray())).ToArray();
        return new(Key(n),item.Group,item.Method,item.Requirement,
            PcsCatalog.Modes.Where(mode => item.Listed(mode,false)).ToArray(),item.Listed("",true),
            checks,forms,PcsTable.Channels(n));
    }

    internal static bool Manual(int number) => number is 1 or 49 or 58 or 59 or 60;

    internal static ComponentDefinition Node(PcsItem item,LibraryPin module)
    {
        int n = item.Number;
        if (n == 34) return EfficiencyLibrary.Create().Nodes.Single() with { Stations=1 };
        var table = PcsTable.Type(n);
        var result = InspectionResults.Result(table);
        var input = new TemplateInput("result",result);
        var port = input.Port;
        var views = new List<PageView>
        {
            PageView.Create("state","项目结论",port,ViewSelection.For(port,"verdict"),0,0,w:12,h:2),
            PageView.Create("readings","检测明细",port,ViewSelection.For(port,"readings",
                columns:["name","number","unit","verdict","text","rule"]),0,2,w:12,h:3)
        };
        var channel = table.VisibleFields.FirstOrDefault(c => c.Type.Trace);
        if (channel != null)
        {
            views.Add(PageView.Create("cases","工况记录",port,ViewSelection.For(port,"cases",
                columns:["caseId","mode","source","sampleCount"]),0,5,w:6,h:3));
            views.Add(PageView.Create("signal",channel.Title,port,ViewSelection.For(port,"cases."+channel.Key,
                rows:[new("cases","cases")]),6,5,"trend",6,3));
        }
        return new(Key(n),item.Title,[new("records","工况记录",table)],[new("result","检测结果",result,"result")],[])
        {
            Stations=1,Clause=n.ToString(System.Globalization.CultureInfo.InvariantCulture),Checklist=Manual(n),
            Managed=Manual(n) ? null : new(module,Key(n),1),View=new(Key(n),item.Title,1,[input],views.ToArray())
        };
    }

    public static ComponentLibrary Create(LibraryPin module,int version = 1)
    {
        var items = PcsCatalog.All;
        var result = new ComponentLibrary(Id,version,"储能变流器 · 检测与复算",items.Select(i => Node(i,module)).ToArray())
        {
            Catalog=new(Format,Calculation,"单台 PCS · 仿真与记录复算","开始复算",1,
                Panels.ToArray(),items.Select(Section).ToArray())
        };
        result.Validate();
        return result;
    }
}

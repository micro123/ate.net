using Ate.Components;
using Ate.Outputs;
using Ate.Visual;
using SimpleSharp.TestEngine;
using static Ate.Harmonics.HarmonicAnalysis;

namespace Ate.Harmonics;

public static class HarmonicLibrary
{
    public static ComponentLibrary Create(LibraryPin module)
    {
        var table = new TemplateInput("spectrum",new HarmonicTable().Type);
        var thd = new TemplateInput("thd",Number("%"));
        var view = new ViewTemplate("analysis","谐波与失真率",1,[thd,table],[
            PageView.Create("ratio","总谐波失真",thd.Port,ViewSelection.For(thd.Port),0,0,w:5,h:2) with { Precision=4 },
            PageView.Create("bins","分量明细",table.Port,ViewSelection.For(table.Port,
                columns:["id","frequency","rms","phase"]),0,2,w:12,h:3) with { Precision=5 }]);
        var node = new ComponentDefinition("analysis","谐波分析",
            [new("input","电压波形",OutputType.Channel("V")),
                new("frequency","基波频率",Number("Hz"),TestValue.Numeric(50,"Hz"),double.Epsilon),
                new("orders","最高阶次",Number("count"),TestValue.Numeric(8,"count"),2,32)],
            [new("spectrum","谐波分量",new HarmonicTable().Type,"bins"),new("thd","总谐波失真",Number("%"),"ratio")],[])
        {
            Managed=new(module,Spectrum.Key,Spectrum.Version), View=view,
            Report=[new("thd","总谐波失真"),new("spectrum","谐波有效值","rms")]
        };
        var check = new ComponentDefinition("limit","失真检查",
            [new("input","失真率",Number("%")),new("min","下限",Number("%"),TestValue.Numeric(0,"%"),0),
             new("max","上限",Number("%"),TestValue.Numeric(5,"%"),0)],
            [new("result","总谐波失真",OutputType.Reading("%",new(0,5)),"check")],
            [new("check",BlockKind.Check,["input","min","max"],"%")])
            { Report=[new("result","总谐波失真")] };
        return new("demo.audio",1,"谐波分析与判定",[node,check]);
    }

    public static VisualProject Example(ComponentLibrary library)
    {
        var wave = new Block("waveform",BlockKind.Capture,"仿真电压",Value:2,Unit:"V") { Sampling=new(4000,.25,50) };
        var example = new VisualProject("Harmonics",[wave]) { Template=ReportTemplate.Default }.Reference(library);
        var analysis = ComponentAuthor.Instance(example,library.Id,"analysis","analysis",bindings:[new("input",wave.Id)]);
        var limit = ComponentAuthor.Instance(example,library.Id,"limit","limit",bindings:[new("input",analysis.Id,"thd")]);
        example = example with { Blocks=[wave,analysis,limit] };
        var page = example.InsertView(analysis,new ViewPage("harmonics","谐波分析",[]),"audio",0,0);
        var ports = OutputCatalog.For(example);
        var measured = ports.Single(p => p.Instance == limit.Id && p.Output == "result");
        var source = ports.Single(p => p.Instance == wave.Id && p.Output == "wave");
        return example.WithDisplay(new([page with { Views=[..page.Views,
            PageView.Create("check","失真判据",measured,ViewSelection.For(measured),5,0,"gauge",7,2) with { Precision=4 },
            PageView.Create("original","原始电压",source,ViewSelection.For(source,window:new(0,60,"ms")),0,5,"trend",12,3) with { Precision=4 }]
        }],[]));
    }

    public static int Main(string[] args)
    {
        if (args is not ["--stage",var dir])
        {
            Console.Error.WriteLine("使用 --stage <输出目录> 生成独立安装文件、组件包和仿真工程");
            return 2;
        }
        var module = ExtensionStore.Stage(new HarmonicAnalysis(),Path.Combine(dir,"extensions"));
        var library = Create(module);
        library.Save(Path.Combine(dir,"Harmonics.atelib"));
        Example(library).Save(Path.Combine(dir,"Harmonics.atevis"),false);
        Console.WriteLine($"{module}    SHA-256 {module.Digest}");
        return 0;
    }
}

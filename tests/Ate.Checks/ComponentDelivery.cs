using System.Diagnostics;
using System.Text;
using Ate;
using Ate.Components;
using Ate.Harmonics;
using Ate.Outputs;
using Ate.Pcs.Analysis;
using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    private static string Cli(string exe, int expected, params string[] arguments)
    {
        var info = new ProcessStartInfo(exe)
        {
            WorkingDirectory=Path.GetDirectoryName(exe)!,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardError=true,StandardErrorEncoding=Encoding.UTF8,
            StandardOutputEncoding=Encoding.UTF8
        };
        foreach (string arg in arguments) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(90000))
        {
            process.Kill(true);
            process.WaitForExit();
            throw new TimeoutException(arguments[0]);
        }
        Check(process.ExitCode == expected,$"{arguments[0]} returned {process.ExitCode}: {error.Result} {output.Result}");
        return (expected == 2 ? error.Result : output.Result).Trim();
    }

    internal static void ComponentDelivery(string root,string[] args)
    {
        var distribution = Path.GetFullPath(args.SingleOrDefault(s => s.StartsWith("--distribution="))?.Split('=',2)[1]
            ?? "build/managed/publish");
        string studioHome = Path.Combine(root,"工程端");
        string runnerHome = Path.Combine(root,"运行端");
        string registrations = Path.Combine(root,"可信登记");
        string sources = Directory.CreateDirectory(Path.Combine(root,"源工程")).FullName;
        string storage = Path.Combine(root,"结果");
        string packages = Path.Combine(root,"离线发布");
        string Install(string home, bool extensions, bool valid=true)
        {
            string zip = Path.Combine(distribution, (home == studioHome ? "Ate.Studio" : "Ate.Runner") + $"-{DeploymentChecks.HostRid}.zip");
            string[] options = extensions ? ["--extensions",registrations] : [];
            return DeploymentChecks.Tool(valid,["install",zip,home,..options]);
        }
        string studio = Install(studioHome,false), runner = Install(runnerHome,false);
        Check(!Directory.Exists(Path.Combine(Path.GetDirectoryName(runner)!,"extensions")),"plain installation has modules");
        var library = PcsAnalysis.Stage(registrations);
        var audio = HarmonicLibrary.Create(ExtensionStore.Stage(new HarmonicAnalysis(),registrations));
        var spectrum = HarmonicLibrary.Example(audio);
        var all = PcsCatalog.All.Select(item => item.Number).ToArray();
        var plan = all.Aggregate(new PcsPlan { Category="B2", Session=new() { Serial="FULL-42" } },(p,n) => p.SimulateMissing(n));
        var model = plan.Create("Complete",all).Upgrade(library).Project;
        var suite = model.WithDisplay(new([model.InsertView(model.Blocks.Single(b => b.Id == "pcs11"),
            new ViewPage("power","功率",[]),"power",0,0)],[])) with
        {
            Operator=model.Operator with { Review=true, Checks=["核对来源"] }
        };
        var isolated = new PcsPlan().SimulateMissing(34).Create("Clause34",[34]).Upgrade(library).Project;
        var example = EfficiencyLibrary.Example(twice:true);
        var voltage = ComponentAuthor.Extract(VisualExamples.LoadSweep(),["test"],"bench",1,"voltage","电压检查").Library;
        var mixed = example.Reference(voltage);
        var meter = ComponentAuthor.Instance(mixed,"bench","voltage","test",bindings:[new("input1",Value:TestValue.Numeric(5,"V"))]);
        mixed = mixed with { Blocks=[mixed.Blocks[0],meter,mixed.Blocks[1]] };
        foreach (var product in new[] { spectrum,suite,isolated,mixed }) product.Save(Path.Combine(sources,product.Name+".atevis"));
        foreach (var lib in new[] { library,audio,voltage,example.Libraries!.Single().Content })
        {
            string file = Path.Combine(sources,lib.Id+".atelib");
            lib.Save(file);
            File.Delete(file);
        }
        string Publish(string host,VisualProject project,bool missing=false)
        {
            var file = Path.Combine(sources,project.Name+".atevis");
            string result = Cli(host,missing ? 2 : 0,"--publish-visual",file,packages);
            if (missing) return result;
            Check(File.Exists(result) && Path.GetFullPath(result) == Path.Combine(packages,project.Name+"-v1.atepkg"),
                "published path "+result);
            return result;
        }
        Check(Publish(studio,suite,true).Contains("pcs.analysis") && Publish(studio,spectrum,true).Contains("ate.harmonics") &&
            !Directory.Exists(packages),"missing modules must prevent publishing");
        string direct = Publish(studio,mixed), single = Publish(studio,isolated);
        string expandedStudio = Install(studioHome,true);
        string full = Publish(expandedStudio,suite), harmonic = Publish(expandedStudio,spectrum);
        if (args.Contains("--win32"))
        {
            string file = Path.Combine(sources,suite.Name+".atevis");
            DeploymentChecks.Window(studio,Path.Combine(root,"studio-window"),file);
            Check(VisualProject.Read(file).Digest() == suite.Digest(),"browsing changed project");
            DeploymentChecks.Window(runner,Path.Combine(root,"runner-window"),direct);
        }
        Directory.Delete(sources,true);
        Check(DeploymentChecks.Tool(true,"rollback",studioHome) == studio,"plain Studio rollback");
        Directory.Delete(studioHome,true);
        var rejected = Path.Combine(root,"拒绝");
        string[] ids = ["DSP-A","DSP-B","DSP-C","DSP-D"];
        Check(Cli(runner,2,"--run",harmonic,rejected,ids[0],ids[1],ids[2],ids[3]).Contains("ate.harmonics") &&
            Cli(runner,2,"--run",full,rejected,"FULL-42").Contains("pcs.analysis") && !Directory.Exists(rejected),
            "missing algorithm started run");
        using (var client = new RunnerClient(storage,runner))
        {
            var declined = client.Load(full,false);
            Check(!declined.Loaded && declined.Status.Contains("pcs.analysis"),"session dependency "+declined.Status);
            Check(client.Load(direct).Digest == mixed.Digest(),"independent cross-process component digest");
            File.Delete(direct);
            client.Prepare("PLAIN-");
            client.Request("start");
            var done = client.Request("wait");
            Check(done.States.Length == 4 && done.States.All(s => s.StartsWith("合格 ")) &&
                done.Status.Contains("合格 4"),"mixed four independent stations "+done.Status+" "+string.Join(",",done.States));
            // An unattended --run must never take over a completed, unacknowledged session.
            Check(done.Finished && !done.ReceiptPending, "plain batch ready for handoff");
            client.Next();
        }
        Check(Directory.Exists(Cli(runner,0,"--run",single,storage,"SINGLE-01")),"single offline declarative run");
        Console.WriteLine("Clean Studio published frozen definitions. A bare Runner executed two efficiency instances and voltage at four stations and one catalog item.");
        var image = Directory.GetFiles(registrations,"*.dll").First();
        var original = File.ReadAllBytes(image);
        File.WriteAllBytes(image,[..original,0]);
        Install(runnerHome,true,false);
        File.WriteAllBytes(image,original);
        Check(DeploymentChecks.Tool(true,"locate",runnerHome) == runner,"damaged registration changed active version");
        var registered = Install(runnerHome,true);
        Check(registered != runner && Install(runnerHome,true) == registered &&
            DeploymentChecks.Tool(true,"locate",runnerHome) == registered,"registered installation not stable");
        Directory.Delete(registrations,true);
        if (args.Contains("--win32")) DeploymentChecks.Window(registered,Path.Combine(root,"full-window"),full);
        Check(Cli(registered,2,"--run",full,rejected,"FULL-42").Contains("确认") && !Directory.Exists(rejected),
            "operator confirmation bypassed");
        Check(Directory.Exists(Cli(registered,0,"--run",harmonic,storage,ids[0],ids[1],ids[2],ids[3])),"harmonic run");
        using (var client = new RunnerClient(storage,registered))
        {
            var loaded = client.Load(full);
            Check(loaded.Order == "A" && loaded.NeedsCheck && loaded.Digest == suite.Digest(),"single suite");
            File.Delete(full);
            client.Request("scan",serials:["WRONG"],expected:false);
            client.Request("scan",serials:["FULL-42"]);
            client.Request("confirm");
            client.Request("start");
            var result = client.Request("wait",timeout:90);
            Check(result.ReceiptPending && result.Status.Contains("共 60 项") && result.Status.Contains("待复核 42"),
                "suite summary "+result.Status);
            client.Next();
        }
        Check(DeploymentChecks.Tool(true,"rollback",runnerHome) == runner,"module rollback");
        var installed = Directory.GetFiles(Path.Combine(Path.GetDirectoryName(registered)!,"extensions"),"*.ateext").First();
        File.AppendAllText(installed," ");
        DeploymentChecks.Tool(false,"rollback",runnerHome);
        Check(DeploymentChecks.Tool(true,"locate",runnerHome) == runner,"damaged staged registration became active");
        Directory.Delete(packages,true);
        Directory.Delete(runnerHome,true);
        var archive = new RunArchive(storage);
        var search = archive.SearchAsync("").Result;
        Check(search is { Rows.Length:10,Unavailable:0 } && search.Rows.All(r => r.Complete && r.Simulation),"10 independent histories");
        foreach (var row in search.Rows)
        {
            var record = archive.ReadAsync(row.Key).Result;
            var frozen = record.Snapshot!;
            var report = HistoryReport.Build(frozen.Template!,row.Key,record);
            Check(record.IntegrityVerified && record.ReportVerified && frozen.Digest() == row.Plan!.Digest &&
                record.Run.State == TestRunState.Completed && report.Html().Length > 0,"offline report "+row.Serial);
            var frame = VisualOutputs.History(record);
            switch (row.Serial)
            {
                case "FULL-42":
                    Check(report.Pcs!.Chapters.Length == 60 && report.Pages.Sum(p => p.Length) == 2362 &&
                        report.Pcs.Chapters.Count(c => c.Status == "合格") == 18 &&
                        record.Run.Steps.Count(s => s.Outputs.ContainsKey("extension")) == 54,"managed report");
                    break;
                case "SINGLE-01":
                    Check(report.Pcs!.Chapters is [{ Status:"合格",Rows.Length:26 }] &&
                        record.Run.Steps.All(s => !s.Outputs.ContainsKey("extension")),"catalog declarative report");
                    break;
                case var id when id.StartsWith("DSP-"):
                    Check(frame.Snapshots.Single(s => s.Identity.Output == "spectrum").Root.Value!.Items.Count == 8,
                        "custom type persisted");
                    break;
                case var id when id.StartsWith("PLAIN-"):
                    var call = frame.Snapshots.Single(s => s.Identity.Instance == "retest" && s.Identity.Output == "result");
                    var channel = call.Root.Field("cases").Row("T34-02").Field("Pdc").Value!.Text!;
                    Check(call.ReadSeries(channel,default).Count == 3000 && report.Clauses is [{ Clause:"34",Executions:2 }] &&
                        report.Pages.Sum(p => p.Length) == 53,"public table and invocation");
                    break;
                default: throw new InvalidDataException(row.Serial);
            }
        }
        Console.WriteLine("Registered Runner-only CLI and session, mandatory review, module rollback, 10 archives after removing both applications passed");
    }
}

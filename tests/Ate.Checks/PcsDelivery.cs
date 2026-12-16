using System.Diagnostics;
using Ate;
using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    private static void PcsDelivery(string root)
    {
        string output = Path.GetFullPath("build/validation/pcs");
        string host = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "Ate.Runner.exe" : "Ate.Runner");
        Directory.CreateDirectory(output);
        var complete = PcsExamples.Complete();
        string zip = Path.Combine(root,"PCS-CSV.zip");
        Check(PcsCsv.ExportTemplates(complete.Pcs!,PcsCatalog.All.Select(i => i.Number).ToArray(),zip) == 398, "complete CSV templates");
        File.Copy(zip,Path.Combine(output,Path.GetFileName(zip)),true);
        var power = PcsExamples.Power();
        var control = PcsExamples.Control();
        var plan = complete.Pcs!;
        foreach (var item in plan.Cases.Select(c => c.Item).Distinct()) plan = plan.SimulateMissing(item);
        var demo = complete with { Name = "PCS-Simulation", Pcs = plan };
        Check(plan.Cases.Length == 418 && plan.Cases.All(c => c.Capture?.Source == "仿真"), "all automatic simulations");
        Check(complete.Blocks.Length == 60 && complete.Pcs!.Cases.All(c => c.Capture == null), "empty full template");
        foreach (var project in new[] { complete,power,control,demo })
        {
            string temp = Path.Combine(root,"deliver",project.Name);
            Directory.CreateDirectory(temp);
            string source = Path.Combine(temp,project.Name + ".atevis");
            project.Save(source);
            var reopened = VisualProject.Read(source);
            string package = RunPackage.Publish(temp,reopened);
            string storage = Path.Combine(temp,"run");
            using var process = Process.Start(new ProcessStartInfo(host)
            {
                UseShellExecute = false, CreateNoWindow = true,
                ArgumentList = { "--run",package,storage,"PCS-SIM-01" }
            })!;
            if (!process.WaitForExit(60000))
            {
                process.Kill(true);
                process.WaitForExit();
                throw new TimeoutException("PCS CLI timeout");
            }
            Check(process.ExitCode == (project == complete || project == demo ? 3 : 0), project.Name + " CLI result " + process.ExitCode);
            var archive = new RunArchive(storage);
            var index = archive.SearchAsync("PCS-SIM-01").GetAwaiter().GetResult();
            Check(index.Rows is [{Station:"A",State:TestRunState.Completed,Complete:true}], project.Name + " archive");
            var key = index.Rows.Single().Key;
            var record = archive.ReadAsync(key).GetAwaiter().GetResult();
            var report = HistoryReport.Build(project.Template!,key,record);
            Check(report.Pcs!.Chapters.Length == project.Blocks.Length && record.Snapshot?.Digest() == project.Digest(),
                "source and clause coverage");
            if (project == complete)
                Check(report.Pcs.Chapters.All(ch => ch.Status == "待复核"),"unrecorded cases must not pass");
            if (project == demo)
                Check(report.Pcs.Chapters.Any(ch => ch.Status == "合格") && report.Pcs.Chapters.Any(ch => ch.Status == "待复核"),
                    "automatic and manual simulation outcomes must remain distinct");
            string summary = Path.Combine(storage,key.Batch.ToString("N"),"reports","A","summary.html");
            Check(File.ReadAllText(summary) == report.Html(), "delivered report");
            foreach (var path in new[] { source,package }) File.Copy(path,Path.Combine(output,Path.GetFileName(path)),true);
            File.Copy(summary,Path.Combine(output,project.Name + ".html"),true);
            Console.WriteLine($"{project.Name} {project.Blocks.Length} items / {project.Pcs!.Cases.Length} cases, {record.Run.Verdict}");
        }
        string folder = Path.Combine(output,"data");
        Directory.CreateDirectory(folder);
        foreach (var c in power.Pcs!.Cases)
        {
            string csv = Path.Combine(root,c.Id + ".csv");
            PcsCsv.Export(csv,c);
            var data = PcsCsv.Import(power.Pcs,c with { Capture = null },csv,"time_ms","ms","CSV",c.Capture!.Mapping);
            Check(data.Checksum == c.Capture.Checksum, "sample roundtrip " + c.Id);
            File.Copy(csv,Path.Combine(folder,Path.GetFileName(csv)),true);
        }
        var stream = new PcsInput(PcsProtocol.TimedTcp, [new("Pac",0),new("Pdc",1),new("Paux",2)]) { Clock = "示例采集装置" };
        string points = Path.Combine(root,"PCS-Power-points.json");
        stream.Export(points,power.Pcs.Cases.First());
        File.Copy(points,Path.Combine(folder,Path.GetFileName(points)),true);
    }
}

using Ate;
using Ate.Outputs;
using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    internal static void LongWaves(string root)
    {
        var wave = new Block("source",BlockKind.Capture,"长采样",Value:2,Unit:"V") { Sampling=new(3000,200,.1) };
        var second = wave with { Id="full",Sampling=new(54000,1,10) };
        var p = new VisualProject("WaveTest",[
            wave, new("rms",BlockKind.Rms,"有效值",Input:"source",Unit:"V"),
            new("check",BlockKind.Check,"检查",Input:"rms",Low:1.414,High:1.415,Unit:"V"),
            second, new("inspect",BlockKind.Span,"峰峰值",Input:"full",Unit:"V")
        ],2);
        Reject(() => (p with { Schema=1 }).Validate());
        Reject(() => new WaveSampling(3000,200,4).Validate());
        Reject(() => new WaveSampling(1_000_001,200,.1).Validate());
        Reject(() => VisualRun.Check(p with
        {
            Blocks = [new("loop",BlockKind.Repeat,"循环",Value:100),..p.Blocks.Select(b => b with { Parent="loop" })]
        }));
        var ports = OutputCatalog.For(p);
        var pulse = ports.Single(x => x.Instance == "source");
        var page = new ViewPage("traces","波形",[
            PageView.Create("plot","电压",pulse,ViewSelection.For(pulse,window:new(180,210,"s")),0,0,"trend",12,5),
            PageView.Create("samples","样本",pulse,ViewSelection.For(pulse),0,5,"samples",12,3)
        ]);
        var frozen = RunPackage.Open(RunPackage.Publish(root,p.WithDisplay(new([page],[]))));
        var batch = frozen.RunAsync(root,"ABCD".Select(c => new StationInput(c.ToString(),"WAVE-"+c)).ToArray(),default)
            .GetAwaiter().GetResult();
        Check(batch.DataFile?.Saved == true, "save waves " + batch.DataFile?.Message);
        using var offline = new Ate.DataFiles.PortableData(batch.DataFile!.File!);
        var archive = new RunArchive(root);
        foreach (var r in batch.Results)
        {
            var key = new RunKey(batch.Id,r.StationRunId);
            var record = archive.ReadAsync(key).Result;
            Check(r.Verdict == TestVerdict.Pass && record.IntegrityVerified && record.Traces.Length == 2 &&
                record.ReportVerified,"recorded wave " + r.StationId + " " + string.Join(",",r.Errors)+" "+record.Evidence);
            Check(r.Inputs["statisticsMethod"].Text == Signals.StatisticsVersion &&
                offline.Stations.Single(s => s.Summary.Key.Run == r.StationRunId).Calculation == Signals.StatisticsVersion,
                "statistics method preserved in runtime and portable data");
            var frame = VisualOutputs.History(record);
            foreach (var source in new[] { wave,second })
            {
                var expected = Signals.Wave(p,source);
                var capture = record.Traces.Single(t => t.Channel == source.Id);
                var station = offline.Stations.Single(s => s.Summary.Key.Run == r.StationRunId);
                var copy = offline.Load(station.Series.Single(s => s.Key == "wave/" + capture.Source));
                Check(Enumerable.Range(0,copy.Count).Select(i => copy[i]).SequenceEqual(expected.Values), "portable waveform");
                Check(capture.Samples.SequenceEqual(expected.Values) && capture.Period == expected.PeriodMs / 1000,
                    "bitwise sample equality " + capture.Samples.Length);
                var snap = frame.Find(ports.Single(pt => pt.Instance == source.Id).Address(),r.StationId)!;
                var series = snap.ReadSeries(snap.Root.Value!.Text!,default);
                Check(series.Count == expected.Values.Length && series.Invocation(960) == snap.Identity.Invocation &&
                    series[960] == expected.Values[960],"invocation and sample values");
                if (source == wave)
                    Check(series.Range(180000,210000) == (900,1050) && series.Position(960) == 192000,
                        "inclusive displayed endpoints and cursor");
            }
            string file = Path.Combine(batch.Directory,"data","content",$"{record.Traces[1].Source:N}.bin");
            using (var stream = File.OpenWrite(file)) { stream.Position = 17231; stream.WriteByte(0xA5); stream.SetLength(stream.Length-1); }
            var corrupted = archive.ReadAsync(key).Result;
            Check(!corrupted.IntegrityVerified && corrupted.Traces.Length == 0,"incomplete artifact cannot replay");
            Reject(() => VisualOutputs.History(corrupted));
        }
        Console.WriteLine("Verified newly generated 3000- and 54000-point attachments for all stations, archive and tamper checks");
    }
}

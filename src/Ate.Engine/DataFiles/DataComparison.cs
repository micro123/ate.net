using System.Security.Cryptography;
using System.Text.Json;

namespace Ate.DataFiles;

internal sealed record ComparisonRow(int File, int Station, int Series, RunSummary? Run, Statistics? Stats,
    string Status, string? Fingerprint, Guid? Acquisition = null);

internal static class DataComparison
{
    // Exclude packaging metadata and journal coverage from measurement identity.
    // Version 1 stores whole series, never disjoint slices of a single acquisition.
    internal static string Fingerprint(PortableData file, StationData station, DataSeries series)
    {
        var ids = series.Calls.ToHashSet();
        var calls = station.Calls.Where(c => ids.Contains(c.Id)).OrderBy(c => c.Id);
        var basis = new
        {
            station.Summary, station.Campaign, station.Profile, station.PlanHash, station.Origin, station.Calculation,
            series.Key, series.Unit, series.Rule, series.Limits, series.Start, series.PeriodMs, series.ExplicitTimes,
            series.Count, series.Calls, series.Verdicts, blocks = series.Blocks.Select(b => b.Sha256),
            calls, plan = DataExport.PlanHash(file.Index.Plan)
        };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(basis,DataContainer.Json)));
    }

    internal static ComparisonRow[] Collect(string[] files, DataAnalysis selected, double from, double to, CancellationToken token)
    {
        var rows = new List<ComparisonRow>();
        for (int f = 0; f < files.Length; f++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var file = new PortableData(files[f],token);
                for (int s = 0; s < file.Stations.Length; s++)
                {
                    var station = file.Stations[s];
                    bool found = false;
                    for (int n = 0; n < station.Series.Length; n++)
                    {
                        var source = station.Series[n];
                        if (source.Key != selected.Source.Key) continue;
                        found = true;
                        try
                        {
                            var current = new DataAnalysis(file,station,source,token);
                            string reason = !current.Comparable(selected) ? "口径不同或证据不全" :
                                source.Calls.Contains(null) ? "调用身份不全" : "";
                            var stats = reason == "" ? DataAnalysis.Calculate(current.Points,from,to,token) : null;
                            if (stats?.Valid == 0) reason = "选区无样本";
                            rows.Add(new(f,s,n,station.Summary,stats,reason,current.Fingerprint,
                                source.Calls.Length == 1 && source.Count > 1 ? source.Calls[0] : null));
                        }
                        catch (Exception e) when (e is IOException or InvalidDataException or JsonException)
                        {
                            rows.Add(new(f,s,n,station.Summary,null,"测量块损坏",null));
                        }
                    }
                    if (!found) rows.Add(new(f,s,-1,station.Summary,null,"没有该测项",null));
                }
            }
            catch (Exception e) when (e is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
            {
                rows.Add(new(f,-1,-1,null,null,"旧格式或文件不可读",null));
            }
        }
        // A conflicting copy invalidates earlier rows too, regardless of opening order.
        foreach (var group in rows.Select((row,index) => (row,index)).Where(x => x.row.Fingerprint != null)
            .GroupBy(x => (x.row.Run!.Key,x.row.Acquisition)))
        {
            bool conflict = group.Select(x => x.row.Fingerprint).Distinct().Skip(1).Any();
            foreach (var (row,index) in group.Skip(conflict ? 0 : 1))
                rows[index] = row with { Stats=null,Status=conflict ? "同次运行的测项内容冲突" : "重复副本" };
        }
        DataContainer.Require(selected.IsCurrent(),"选中文件已变化，请重新打开");
        return [..rows];
    }
}

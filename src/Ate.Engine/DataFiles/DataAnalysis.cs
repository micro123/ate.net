using System.Globalization;
using System.Text;
using System.Xml;
using SimpleSharp.TestEngine;
using static Ate.DataFiles.DataContainer;

namespace Ate.DataFiles;

internal sealed record Statistics(int Valid, int Missing, int Failures, double? Low, double? High,
    double? Mean, double? Rms, double? Deviation)
{
    internal double? Span => High - Low;
}

internal sealed class DataAnalysis
{
    internal readonly StationData Station;
    internal readonly DataSeries Source;
    internal readonly MeasurementSeries Points;
    private readonly FileIndex _index;
    internal readonly string Fingerprint;
    private readonly string _identity;
    private readonly string _path;
    private readonly DateTime _stamp;
    private readonly long _length;
    internal bool IsCurrent()
    {
        var file = new FileInfo(_path);
        return file.Exists && file.Length == _length && file.LastWriteTimeUtc == _stamp;
    }
    private readonly Dictionary<Guid, DataCall> _calls;
    internal DataAnalysis(PortableData file, StationData station, DataSeries source, CancellationToken token = default)
    {
        Require(file.Stations.Any(s => ReferenceEquals(s, station)) &&
            station.Series.Any(s => ReferenceEquals(s, source)));
        Station = station;
        Source = source;
        Points = file.Load(source, token);
        _index = file.Index;
        _identity = file.Identity;
        Fingerprint = DataComparison.Fingerprint(file,station,source);
        _path = file.Path;
        _stamp = File.GetLastWriteTimeUtc(_path);
        _length = new FileInfo(_path).Length;
        _calls = station.Calls.ToDictionary(c => c.Id);
    }

    internal DataCall? Call(int i) => Source.Calls[Source.Calls.Length == 1 ? 0 : i] is Guid id ? _calls[id] : null;
    internal LogEvent[] EventsFor(double from,double to,CancellationToken token)
    {
        var (first,last) = Points.Range(from,to);
        Require(first >= 0);
        var allowed = Source.Calls.Length == 1 ? Source.Calls.ToHashSet() :
            Source.Calls.Skip(first).Take(last-first+1).ToHashSet();
        using var file = new PortableData(_path,token);
        Require(file.Identity == _identity && IsCurrent(),"选中文件已变化，请重新打开");
        var station = file.Stations.Single(s => s.Summary.Key == Station.Summary.Key);
        return file.Events(station,token).Where(e => e.Invocation.HasValue && allowed.Contains(e.Invocation)).ToArray();
    }
    internal AxisPoint[] Axes(int i) => Call(i)?.Position is int p ? _index.Plan[p].Axes : [];

    internal bool Comparable(DataAnalysis other)
    {
        var a = Station.Summary;
        var b = other.Station.Summary;
        return (a.Key != b.Key || Fingerprint == other.Fingerprint) &&
            a.Complete && b.Complete && a.State == TestRunState.Completed && b.State == TestRunState.Completed &&
            Station.Origin == other.Station.Origin && Station.Calculation == other.Station.Calculation &&
            Station.Origin != "来源未证明" && a.Purpose == b.Purpose && a.Simulation == b.Simulation && a.Plan == b.Plan &&
            Station.PlanHash == other.Station.PlanHash && Station.Profile == other.Station.Profile &&
            Source.Key == other.Source.Key && Source.Unit == other.Source.Unit && Source.Limits == other.Source.Limits &&
            Source.Rule == other.Source.Rule && Source.PeriodMs == other.Source.PeriodMs &&
            Source.ExplicitTimes == other.Source.ExplicitTimes;
    }

    // A position is a path in the expanded plan, never an ordinal in a filtered result.
    internal double? Difference(DataAnalysis baseline, int i, double from = double.NegativeInfinity,
        double to = double.PositiveInfinity)
    {
        if (!Comparable(baseline) || Source.PeriodMs != null || Call(i) is not { Position: int p } call) return null;
        bool Same(DataAnalysis item, int j) => item.Call(j) is { } c && c.Position == p &&
            c.Path == call.Path && c.Iteration == call.Iteration && c.Attempt == call.Attempt &&
            c.Node == call.Node && item.Axes(j).SequenceEqual(Axes(i));
        if (Enumerable.Range(0, Points.Count).Count(j => Same(this, j)) != 1) return null;
        var matches = Enumerable.Range(0, baseline.Points.Count).Where(j => Same(baseline, j)).Take(2).ToArray();
        if (matches.Length != 1 || baseline.Points.Position(matches[0]) < from ||
            baseline.Points.Position(matches[0]) > to) return null;
        var delta = Points[i] - baseline.Points[matches[0]];
        return double.IsFinite(delta) ? delta : null;
    }

    internal static Statistics Calculate(MeasurementSeries series, double from, double to, CancellationToken token = default)
    {
        var (first, last) = series.Range(from, to);
        if (first < 0) return new(0, 0, 0, null, null, null, null, null);
        double scale = 0, low = double.PositiveInfinity, high = double.NegativeInfinity;
        int n = 0, failed = 0;
        for (int i = first; i <= last; i++)
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            double v = series[i];
            if (!double.IsFinite(v)) continue;
            low = Math.Min(low, v);
            high = Math.Max(high, v);
            scale = Math.Max(scale, Math.Abs(v));
            n++;
            if (!series.ReviewBand && series.State(i) is ReadingState.Low or ReadingState.High or ReadingState.Fail) failed++;
        }
        if (n == 0) return new(0, last-first+1, 0, null, null, null, null, null);
        double mean = 0, squares = 0, m2 = 0;
        int seen = 0;
        for (int i = first; i <= last; i++)
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            if (!double.IsFinite(series[i])) continue;
            double x = scale == 0 ? 0 : series[i] / scale;
            double delta = x - mean;
            mean += delta / ++seen;
            m2 += delta * (x - mean);
            squares += x * x;
        }
        return new(n, last-first+1-n, failed, low, high, mean*scale, Math.Sqrt(squares/n)*scale,
            n < 2 ? null : Math.Sqrt(Math.Max(0,m2)/(n-1))*scale);
    }

    internal void Export(string target, double from, double to, bool image, CancellationToken token)
    {
        var (first, last) = Points.Range(from, to);
        Require(first >= 0, "选区内没有样本");
        Require(!File.Exists(target), "目标文件已存在，请另存");
        string temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (image) Draw(output, first, last, token);
                else
                {
                    using var csv = new StreamWriter(output, new UTF8Encoding(false));
                    string Field(string s) => "\"" + ("=+-@".Contains(s.TrimStart().FirstOrDefault()) ? "'" : "") +
                        s.Replace("\"","\"\"") + "\"";
                    csv.WriteLine("batch,run,station,series,invocation,attempt,index,axis,x,scan,unit,value,state,low,high,purpose,simulation");
                    var summary = Station.Summary;
                    for (int i = first; i <= last; i++)
                    {
                        if ((i & 2047) == 0) token.ThrowIfCancellationRequested();
                        var call = Call(i);
                        string scan = string.Join("/", Axes(i).Select(a => FormattableString.Invariant($"{a.Node}[{a.Index}]={a.Value:R}{a.Unit}")));
                        string axis = Points.PeriodMs == null ? "ordinal" : "time_ms";
                        csv.WriteLine(FormattableString.Invariant(
                            $"{_index.Batch:N},{summary.Key.Run:N},{Field(summary.Station)},{Field(Source.Key)},{call?.Id:N},{call?.Attempt},{i},{axis},{Points.Position(i):R},{Field(scan)},{Field(Points.Unit)},{Points[i]:R},{Points.State(i)},{Points.Limits?.Low:R},{Points.Limits?.High:R},{summary.Purpose},{summary.Simulation}"));
                    }
                }
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, target);
        }
        finally { File.Delete(temp); }
    }

    private void Draw(Stream output, int first, int last, CancellationToken token)
    {
        var stats = Calculate(Points, Points.Position(first), Points.Position(last), token);
        using var xml = XmlWriter.Create(output, new() { Encoding = new UTF8Encoding(false) });
        xml.WriteStartElement("svg", "http://www.w3.org/2000/svg");
        xml.WriteAttributeString("viewBox","0 0 1080 420");
        void Text(string x, string y, string label)
        {
            xml.WriteStartElement("text");
            xml.WriteAttributeString("x",x);
            xml.WriteAttributeString("y",y);
            xml.WriteString(label);
            xml.WriteEndElement();
        }
        xml.WriteStartElement("rect");
        xml.WriteAttributeString("width","1080");
        xml.WriteAttributeString("height","420");
        xml.WriteAttributeString("fill","white");
        xml.WriteEndElement();
        Text("24","30",$"{Station.Summary.Station}   {Points.Title} ({Points.Unit})   {Station.Summary.Key.Run:N}");
        Text("24","70",$"{stats.High:G6}");
        Text("24","360",$"{stats.Low:G6}");
        Text("110","398",Points.Axis(first));
        Text("925","398",Points.Axis(last));
        var path = new StringBuilder();
        double start = Points.Position(first), span = Points.Position(last) - start;
        double Height(double y) => 360 - 290 * (stats.Span == 0 ? .5 : (y-stats.Low!.Value)/stats.Span!.Value);
        for (int i = first; i <= last;)
        {
            token.ThrowIfCancellationRequested();
            int x = span == 0 ? 0 : (int)(900 * ((Points.Position(i)-start)/span));
            double min = Points[i], max = min;
            do { min = Math.Min(min,Points[i]); max = Math.Max(max,Points[i++]); }
            while (i <= last && span > 0 && (int)(900 * ((Points.Position(i)-start)/span)) == x);
            path.Append(CultureInfo.InvariantCulture,$"{x+110},{Height(min):F2} {x+110},{Height(max):F2} ");
        }
        xml.WriteStartElement("polyline");
        xml.WriteAttributeString("points",path.ToString());
        xml.WriteAttributeString("stroke","#096ea8");
        xml.WriteAttributeString("stroke-width","2");
        xml.WriteAttributeString("stroke-linecap","round");
        xml.WriteAttributeString("fill","none");
        xml.WriteEndElement();
        xml.WriteEndElement();
    }
}

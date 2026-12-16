namespace Ate.Visual;

public sealed partial record PcsPlan
{
    private IEnumerable<PcsCase> PowerCases(int n)
    {
        string[] modes = n == 34 ? ["充电", "放电"] : ["待机", "空载放电", "空载充电"];
        foreach (string mode in modes)
            foreach (double v in DcPoints)
                yield return new("", n, mode, v, n == 34 ? 100 : mode == "待机" ? 0 : MinimumKW / RatedKW * 100,
                    600000, 200, []);
    }

    private Dictionary<string,double[]> PowerSignals(PcsCase c)
    {
        double aux = RatedKW * .001;
        double ratio = c.DcV == MaxDcV ? .965 : c.DcV == MinDcV ? .96 : .97;
        double loss = RatedKW * .005;
        (double ac, double dc) = c.Mode switch
        {
            "充电" => (RatedKW, (RatedKW + aux) * ratio),
            "放电" => (RatedKW, RatedKW / ratio - aux),
            "空载充电" => (MinimumKW, loss - MinimumKW),
            "空载放电" => (-MinimumKW, MinimumKW + loss),
            _ => (aux, aux)
        };
        double[] Vary(double v) => Samples(c, t => v * (1 + .001 * Math.Sin(t * Math.Tau / 10000)));
        return new() { ["Pac"] = Vary(ac), ["Pdc"] = Vary(dc), ["Paux"] = Vary(aux) };
    }

    private void AnalyzePower(List<PcsFinding> report, PcsCase[] expected)
    {
        bool efficiency = expected[0].Item == 34;
        double Read(PcsSeries series)
        {
            var c = series.Condition;
            string prefix = $"{c.Id} {c.Mode} {c.DcV:G} V ";
            double Mean(string channel)
            {
                double value = PcsSeries.Mean(series.Window(channel));
                report.Add(Metric(prefix + channel, c.Capture!.Source + " · 10 min 均值", value, "kW"));
                return value;
            }
            double ac = Mean("Pac"), dc = Mean("Pdc"), aux = Mean("Paux");
            if (aux < 0) throw new InvalidDataException("请核对辅助功率方向");
            if (efficiency)
            {
                if (ac <= 0 || dc <= 0) throw new InvalidDataException("效率按功率正值计算，检查方向和分母");
                bool charge = c.Mode == "充电";
                double input = (charge ? ac : dc) + aux;
                double eta = (charge ? dc : ac) / input * 100;
                if (!double.IsFinite(input) || eta > 100) throw new InvalidDataException("效率无效，请核对功率与单位");
                report.Add(Metric(prefix + "效率", charge ? "Pdc / (Pac + Paux)" : "Pac / (Pdc + Paux)", eta, "%"));
                return eta;
            }
            double total = (ac + dc + aux) / RatedKW * 100;
            if (total < 0 || c.Mode == "空载充电" && ac <= 0 || c.Mode == "空载放电" && ac >= 0)
                throw new InvalidDataException("损耗按流入为正，检查功率符号");
            report.Add(Metric(prefix + "损耗", "(Pdc + Pac + Paux) / Pn", total, "%"));
            return total;
        }

        if (efficiency)
        {
            double min = Category switch { "B2" => 95, "B3" => 94, _ => 96 };
            foreach (string mode in new[] { "充电", "放电" })
                Group(report, "最大" + mode + "效率", expected.Where(c => c.Mode == mode).ToArray(), Read,
                    (name, v) => Limit(name, $"8.1.11 {Category} ≥ {min}%", v, "%", v >= min));
        }
        else
        {
            Group(report, "最大待机损耗", expected[..3], Read,
                (name, v) => Limit(name, "8.1.12 ≤ 0.5%", v, "%", v <= .5));
            Group(report, "最大空载损耗", expected[3..], Read,
                (name, v) => Limit(name, "8.1.12 ≤ 0.8%", v, "%", v <= .8));
        }
    }
}

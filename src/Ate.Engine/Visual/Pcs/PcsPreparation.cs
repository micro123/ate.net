namespace Ate.Visual;

internal sealed record PcsPreparation(PcsItem Item, int Expected, int Recorded, int Conflict, int Extra, int Checks,
    int Verified, int Points, string[] Sources, string? Applicability)
{
    internal string Coverage => Expected == 0 ? "—" : $"{Recorded} / {Expected}";
    internal string Evidence => $"{Verified} / {Checks}";
    internal bool NeedsData => Recorded < Expected || Conflict > 0 || Extra > 0;
    internal string Attention => Conflict > 0 ? "重复工况" : Extra > 0 ? "另有工况" : Sources.Length > 1 ? "混合来源" :
        Recorded < Expected ? "缺记录" : Applicability != null ? "适用性" : Verified < Checks ? "检查单" : "待复算";
}

public sealed partial record PcsPlan
{
    internal PcsPreparation Prepare(int n)
    {
        var item = PcsCatalog.Item(n);
        var expected = Preset(n);
        var rows = Cases.Where(c => c.Item == n).ToArray();
        int recorded = 0, conflict = 0;
        foreach (var target in expected)
        {
            var group = rows.Where(c => Matches(c,target)).ToArray();
            if (group.Length > 1) ++conflict;
            else if (group.Length == 1 && group[0].Capture is { } cap &&
                RequiredChannels(group[0]).All(k => cap.Mapping.Any(m => m.Channel == k))) ++recorded;
        }
        var checks = PcsCheck.For(n);
        int verified = 0;
        if (Evidence.Length != 0)
        {
            string scope = ReviewScope(n);
            verified = Evidence.Count(e => checks.Any(c => c.Id == e.CheckId) && e.Decision != PcsDecision.Pending &&
                !string.IsNullOrWhiteSpace(e.Reviewer) && e.Scope == scope && !(e.Date < Session.Date));
        }
        return new(item,expected.Length,recorded,conflict,rows.Count(c => !expected.Any(p => Matches(c,p))),
            checks.Length,verified,MeasurementsFor(n).Count(),
            rows.Where(c => c.Capture != null).Select(c => c.Capture!.Source).Distinct().ToArray(),item.Qualification(this));
    }

    // The actual laboratory may document an equivalent supply, instrument or external report.
    internal IEnumerable<string> EquipmentFor(int n)
    {
        if (n is >= 3 and <= 7 or >= 10 and <= 36 or 42 or 43 or 44 or 56 or 57)
        {
            if (Mode != "离网型" && (!Session.PublicGrid || n is >= 27 and <= 32)) yield return "电网模拟装置";
            yield return "电池模拟装置";
        }
        if (n is 17 or 26 or 33 || Mode != "并网型" && n is 15 or 21 or 23 or 24) yield return "交流负载";
        if (n is >= 3 and <= 9 or >= 11 and <= 14) yield return "信号发生及采集装置";
        if (n == 5) yield return "可调电阻";
        if (n is >= 20 and <= 25 or 57) yield return "电能质量分析仪";
        if (n is 34 or 35) yield return "功率分析仪";
        if (n == 37) yield return "尺寸量具";
        if (n is 38 or 47) yield return "绝缘电阻表";
        if (n is 39 or 40 or 47) yield return "耐压测试仪";
        if (n == 41) yield return "接地电阻试验仪";
        if (n == 42) yield return "接触电流测试仪";
        if (n == 44) yield return "温度检测设备";
        if (n is >= 45 and <= 47) yield return "温湿度试验箱";
        if (n == 48) yield return "盐雾检测设备";
        if (n == 49) yield return "触及试具";
        if (n == 50) yield return "紫外照射设备";
        if (n is 53 or 54 or 55) yield return "电磁兼容检测设备";
        if (n == 56) yield return "可调电源";
    }

    internal string[] SuggestedRoles(IEnumerable<int> items) =>
        items.SelectMany(EquipmentFor).Distinct().Except(Instruments.Select(i => i.Role)).ToArray();
}

internal static class PcsSelection
{
    internal static int[] EnabledInspections(this VisualProject project)
    {
        var disabled = project.DisabledSteps();
        return project.Blocks.Where(b => b.Kind == BlockKind.Inspection && !disabled.Contains(b.Id))
            .Select(b => PcsCatalog.Resolve(b).Number).Distinct().ToArray();
    }
}

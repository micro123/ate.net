namespace Ate.Visual;

public static class PcsExamples
{
    public static VisualProject Complete()
    {
        var plan = new PcsPlan();
        var selected = PcsCatalog.All.Select(i => i.Number).ToArray();
        foreach (int item in selected) plan = plan.AddPreset(item);
        return plan.Create("PCS-GB34133",selected);
    }

    public static VisualProject Power() =>
        new PcsPlan { Session = new() { Model = "100 kW 仿真样机" } }.SimulateMissing(34).SimulateMissing(35).Create("PCS-Power",[34,35]);

    public static VisualProject Control() =>
        new PcsPlan { Category = "A1", Session = new() { Model = "100 kW 仿真样机" } }.SimulateMissing(3).SimulateMissing(11).Create("PCS-Control",[3,11]);
}

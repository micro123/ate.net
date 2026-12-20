namespace Ate.Scripts;

internal static class Templates
{
    public static ScriptProject Laboratory(LabPlan plan) =>
        new(Resource("devices.js"), Resource("library.js"), Resource("recipe.js"), plan.Text());
    private static string Resource(string name)
    {
        using var stream = typeof(Templates).Assembly.GetManifestResourceStream("Ate.Example." + name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
    public static ScriptProject Sdk() =>
        new(Resource("devices.js"), Resource("sdk-items.js"), Resource("sdk-flow.js"),
            (Demo() with { SdkVersion = ScriptSdk.Version }).Text());

    public static ScriptProject Example() => new(Resource(ScriptProject.Names[0]), Resource(ScriptProject.Names[1]), Resource(ScriptProject.Names[2]));

    public static ScriptProject Managed()
    {
        var lab = new LabPlan("DC5", 5, 0.03, "",
            [new("supply", "supply", "OUT", "PS-{station}", "V"),
             new("load", "load", "I1", "Load-{station}", "A"),
             new("meter", "meter", "VI", "DMM-{station}", "V")],
            [new("Output", "meter", "read", "voltage", "V", 0, 5, "直流输出")],
            [new("Output", 0, 4.95, 5.05), new("Output", 0.5, 4.95, 5.05), new("Output", 1, 4.95, 5.05)]);
        static string Source(string name) => Resource(name).ReplaceLineEndings("\n");
        return new(Source("Meter.cs"), Source("TestItems.cs"), Source("LoadSweep.cs"), lab.Text()) { CSharp = true };
    }

    public static LabPlan Demo(string rack = "Rack1") => new("DC5", 5, 0.03, "D",
        [new("load", "load", "I1", "Load-{station}", "A"),
         new("meter", "measure", "OUT", rack + "-DMM", "V"),
         new("scope", "sample", "OUT", rack + "-Scope-{station}", "V"),
         new("fixture", "contact", "READY", "Jig-{station}", "count")],
        [new("加载", "load", "set", "identity", "A", 0, 3, "激励"),
         new("输出电压", "meter", "read", "identity", "V", 0, 0, "电气"),
         new("纹波", "scope", "capture", "span", "V", 16, 512, "波形"),
         new("工装就位", "fixture", "check", "identity", "count", 0, 0, "工装")],
        [new("加载", 1, 1, 1, "setup"), new("输出电压", 0, 4.95, 5.05),
         new("纹波", 128, 0, 0.1), new("加载", 0, 0, 0, "cleanup")],
        [new("DC5", 5, 0.03, new() { ["输出电压"] = new(4.95, 5.05), ["纹波"] = new(0, 0.1) }),
         new("DC12", 12, 0.04, new() { ["输出电压"] = new(11.90, 12.10), ["纹波"] = new(0, 0.12) })]);
}

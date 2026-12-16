using Ate.Visual;
using Ate;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
    }
    static void Reject(Action action)
    {
        try { action(); } catch (InvalidDataException) { return; }
        throw new Exception("invalid project accepted");
    }
    public static void Run(string root, string[] args)
    {
        var p = new VisualProject("Blank", []);
        string path = Path.Combine(root, "sample.atevis");
        p.Save(path);
        Check(VisualProject.Read(path).Digest() == p.Digest(), "draft roundtrip");
        var a = new Block("a", BlockKind.Group, "group");
        var b = new Block("b", BlockKind.Read, "read", "a");
        Reject(() => (p with { Blocks = [a, a] }).Validate());
        Reject(() => (p with { Blocks = [a with { Parent = "a" }] }).Validate());
        Reject(() => (p with { Blocks = [a, b, new("c", BlockKind.Check, "check", Input: "b")] }).Validate());
        Console.WriteLine("Visual checks passed");
    }
}

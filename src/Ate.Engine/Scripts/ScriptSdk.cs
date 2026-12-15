using System.Text.Json;
using Jint;

namespace Ate.Scripts;

// Only JSON data and ECMAScript functions are exposed to the three interpreters.
internal static class ScriptSdk
{
    internal const string Version = "1.0";

    internal static string Configuration(WorkerInput init, VariableFrame frame) =>
        JsonSerializer.Serialize(new
        {
            version = Version, station = init.Station, serial = init.Serial, variables = frame.At("station"),
            routes = frame.Resolved.Routes, library = frame.Resolved.Library
        });

    internal static void Install(Engine engine, string entry, string config)
    {
        engine.Execute("const __ateConfig = " + config + ";", "ate.config");
        foreach (string file in new[] { "common.js", entry })
        {
            using var stream = typeof(ScriptSdk).Assembly.GetManifestResourceStream("Ate.Sdk." + file)!;
            using var reader = new StreamReader(stream);
            engine.Execute(reader.ReadToEnd(), "ate." + file);
        }
    }
}

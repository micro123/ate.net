using System.Diagnostics;
using System.Text.Json;
using Segment = Ate.Views.MusicGuiDemo.Segment;

namespace Ate.Views;

internal interface IMusicGuiPlayer
{
    string Screenshot { get; }
    Task<(Segment[]? Picked, List<Segment[]> Tree)> PickAsync(bool tree, Action ready);
    // The digest belongs to the committed artifact of this run, even when the
    // local preview path is shared with another Studio instance.
    Task<string?> RunAsync(byte[] snapshot, Action<string> progress);
}

internal sealed class MusicGuiPlayer(string playerAssembly, string checksAssembly, string workingDirectory) : IMusicGuiPlayer
{
    public string Screenshot => Path.Combine(workingDirectory, "build", "validation", "music-search-window.png");

    public async Task<(Segment[]? Picked, List<Segment[]> Tree)> PickAsync(bool tree, Action ready)
    {
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = workingDirectory,
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(Path.GetFullPath(checksAssembly));
        start.ArgumentList.Add(tree ? "--gui-music-tree" : "--gui-music-pick");
        start.ArgumentList.Add(Path.GetFullPath(playerAssembly));
        using var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动拾取程序。");
        var errors = process.StandardError.ReadToEndAsync();
        Segment[]? picked = null;
        List<Segment[]> choices = [];
        while (await process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (line == "READY") ready();
            else if (line.StartsWith("PICK ", StringComparison.Ordinal)) picked = JsonSerializer.Deserialize<Segment[]>(line[5..]);
            else if (line.StartsWith("TREE ", StringComparison.Ordinal)) choices.Add(JsonSerializer.Deserialize<Segment[]>(line[5..])!);
        }
        await process.WaitForExitAsync().ConfigureAwait(false);
        var reason = await errors.ConfigureAwait(false);
        if (process.ExitCode != 0) throw Failure(process.ExitCode, reason);
        return (picked, choices);
    }

    public async Task<string?> RunAsync(byte[] snapshot, Action<string> progress)
    {
        string player = Path.GetFullPath(playerAssembly);
        string checks = Path.GetFullPath(checksAssembly);
        if (!File.Exists(player) || !File.Exists(checks))
            throw new InvalidOperationException("找不到 music.net 自动化测试版或 ATE.NET 验收程序。");
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = workingDirectory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true
        };
        foreach (string argument in new[] { checks, "--gui-music", player, "--window", "--plan-stdin" })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 ATE.NET 验收程序。");
        var errors = process.StandardError.ReadToEndAsync();
        var output = ObserveProgress(process.StandardOutput, progress);
        using (var input = process.StandardInput.BaseStream)
            await input.WriteAsync(snapshot).ConfigureAwait(false);
        await process.WaitForExitAsync().ConfigureAwait(false);
        var digest = await output.ConfigureAwait(false);
        var diagnostics = await errors.ConfigureAwait(false);
        if (process.ExitCode != 0) throw Failure(process.ExitCode, diagnostics);
        return digest;
    }

    // Keep process stack frames and successful step traces out of the status bar.
    internal static InvalidOperationException Failure(int exitCode, string diagnostics)
    {
        var lines = diagnostics.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (lines.Any(line => line.Contains("GUI 目标退场未能确认")))
            return new("未确认播放器退出自动化会话，已保持隔离。请核对播放器和验收程序的 SimpleSharp 版本。");
        var failed = lines.FirstOrDefault(line => line.Contains("/Fail") || line.Contains(": Error/"));
        if (failed != null) return new("请检查步骤 " + failed);
        var message = lines.FirstOrDefault(line => line.StartsWith("Unhandled exception. ")) ??
            lines.FirstOrDefault(line => !line.StartsWith("at "));
        if (message == null) return new($"验收程序退出码 {exitCode}。");
        if (message.StartsWith("Unhandled exception. ") && message.IndexOf(": ", StringComparison.Ordinal) is >= 0 and var start)
            message = message[(start + 2)..];
        return new(message);
    }

    private static async Task<string?> ObserveProgress(StreamReader reader, Action<string> progress)
    {
        const string prefix = "PREVIEW-SHA256 ";
        string? digest = null;
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (line.StartsWith("music.net demo is open", StringComparison.Ordinal))
                progress("music.net 已打开，正在执行搜索用例…");
            else if (line.StartsWith("Search passed.", StringComparison.Ordinal))
                progress("搜索通过 · 播放器窗口将保留 15 秒。");
            else if (line.StartsWith(prefix, StringComparison.Ordinal)) digest = line[prefix.Length..];
        }
        return digest;
    }
}

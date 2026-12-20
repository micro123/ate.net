namespace Ate.Scripts;

internal static class ManagedCommands
{
    internal static int Run(string[] args)
    {
        if (Console.IsOutputRedirected)
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false)) { AutoFlush = true });
        if (Console.IsErrorRedirected)
            Console.SetError(new StreamWriter(Console.OpenStandardError(), new System.Text.UTF8Encoding(false)) { AutoFlush = true });
        try
        {
            if (args is ["--create-managed", var directory])
            {
                Templates.Managed().Create(directory);
                Console.WriteLine(Path.GetFullPath(directory));
            }
            else if (args is ["--check-managed", var source])
            {
                var image = ManagedCompiler.Build(ScriptProject.Read(source), default);
                Console.WriteLine($"C# 12 / {image.Contract} / Roslyn {image.Compiler} / {image.SourceHash}");
            }
            else if (args is ["--publish-managed", var folder, var number, var destination] &&
                int.TryParse(number, out int version) && version > 0)
            {
                var name = new DirectoryInfo(folder).Name;
                var release = Publisher.FreezeManaged(name, version, ScriptProject.Read(folder), default);
                Console.WriteLine(Publisher.WritePackage(release, destination));
            }
            else throw new ArgumentException("请使用 --create-managed <目录>、--check-managed <目录> 或 --publish-managed <目录> <正整数版本> <新文件.atepkg>。");
            return 0;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Console.Error.WriteLine(e.Message);
            return 2;
        }
    }
}

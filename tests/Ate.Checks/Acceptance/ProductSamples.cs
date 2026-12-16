using System.IO.Compression;
using System.Security.Cryptography;
using Ate;
using Ate.Scripts;
using static VirtualProduct;

// Keep editable demonstrations and runnable packages separate from both app installations.
internal static class ProductSamples
{
    internal static void Export(string root, ProductRun verified)
    {
        string output = Path.GetFullPath("build/managed/publish");
        string target = Path.Combine(output, "VirtualProducts");
        string source = Path.Combine(root, "examples");
        Directory.CreateDirectory(source);
        File.Copy("docs/virtual-products.md", Path.Combine(source, "README.md"));
        var packages = Directory.CreateDirectory(Path.Combine(source, "packages"));
        foreach (var product in All)
        {
            var plan = verified.Get(product,1);
            var package = Path.Combine(packages.FullName, product.Filename(1));
            File.Copy(plan.Path, package);
            var folder = Path.Combine(source, "projects", product.Name);
            plan.Release.Source.Create(folder);
            Ensure(ScriptProject.Read(folder) == plan.Release.Source && RunPackage.Open(package).Release == plan.Release,
                "example round trip " + product.Name);
        }
        const string name = "Ate.VirtualProducts.zip";
        string zip = Path.Combine(root, name);
        var hashes = new Dictionary<string,string>();
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                string portable = Path.GetRelativePath(source, file).Replace('\\', '/');
                var entry = archive.CreateEntry(portable, CompressionLevel.Optimal);
                entry.LastWriteTime = new DateTimeOffset(2000,1,1,0,0,0,TimeSpan.Zero);
                using var content = entry.Open();
                var bytes = File.ReadAllBytes(file);
                hashes[portable] = Convert.ToHexString(SHA256.HashData(bytes));
                content.Write(bytes);
            }
        }
        using (var archive = ZipFile.OpenRead(zip))
        {
            Ensure(archive.Entries.Count == hashes.Count, "examples zip entry count");
            foreach (var entry in archive.Entries)
            {
                using var file = entry.Open();
                Ensure(Convert.ToHexString(SHA256.HashData(file)) == hashes[entry.FullName], "read back " + entry.FullName);
            }
        }
        Directory.CreateDirectory(target);
        foreach (var file in packages.GetFiles())
        {
            var path = Path.Combine(target,file.Name);
            if (!File.Exists(path)) File.Copy(file.FullName, path);
            Ensure(File.ReadAllBytes(path).SequenceEqual(File.ReadAllBytes(file.FullName)), "unexpected existing sample " + file.Name);
        }
        string dest = Path.Combine(output,name);
        File.Move(zip, dest, true);
        Console.WriteLine($"{name} {hashes.Count} entries, {All.Length} self-contained run packages; " +
            Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(dest))));
    }
}

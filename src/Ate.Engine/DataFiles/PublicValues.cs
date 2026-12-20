using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Ate.Outputs;
using SimpleSharp.TestEngine;
using static Ate.DataFiles.DataContainer;

namespace Ate.DataFiles;

internal sealed record PublicCell(Guid Run, Guid Call, string Path, string Type, string Kind, string Unit, string? Value);
internal sealed class PublicValues(ZipArchive zip, Guid run)
{
    private readonly List<Part> _pages = [];
    private readonly List<PublicCell> _rows = [];
    private int _size;

    internal void Project(Guid call, string port, OutputType schema, TestValue value)
    {
        var snapshot = schema.ProjectSnapshot(value);
        foreach (var leaf in snapshot.Leaves(port,
            expand: t => t.Signature.Kind is not (nameof(OutputKind.Progress) or nameof(OutputKind.Evidence)),
            include: (parent, field) => parent.Signature.Kind != nameof(OutputKind.Measurement) ||
                field.Name is "value" or "verdict"))
        {
            var type = leaf.Schema.Signature;
            var v = leaf.Value ?? TestValue.Null;
            string? text = v.Kind switch
            {
                TestValueKind.Number => v.Number.ToString("R",CultureInfo.InvariantCulture),
                TestValueKind.Boolean => v.Boolean ? "true" : "false",
                TestValueKind.Text when type.Kind is nameof(OutputKind.Identifier) or nameof(OutputKind.Verdict) or
                    nameof(OutputKind.Choice) or nameof(OutputKind.Status) or nameof(OutputKind.Timestamp) => v.Text,
                TestValueKind.Null => null,
                _ => "已隐去"
            };
            var cell = new PublicCell(run,call,leaf.Path,type.Identity,type.Kind,type.Unit,text);
            int size = JsonSerializer.SerializeToUtf8Bytes(cell,Json).Length+1;
            Require(size < MaxBlock-2);
            if (_rows.Count == 200 || _size+size > MaxBlock-2) Flush();
            _rows.Add(cell);
            _size += size;
        }
    }

    private void Flush()
    {
        if (_rows.Count == 0) return;
        _pages.Add(Write(zip,$"{run:N}/values/{_pages.Count}",JsonSerializer.SerializeToUtf8Bytes(_rows,Json)));
        _rows.Clear();
        _size = 0;
    }

    internal Part[] Finish()
    {
        Flush();
        return [.._pages];
    }
}

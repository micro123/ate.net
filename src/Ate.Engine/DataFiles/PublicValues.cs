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
        // Includes both public type projection and recursive removal of persisted
        // private placeholders. Never serialize the original value or declaration.
        Visit(schema.PublicType(),schema.Project(value),port);
        void Visit(OutputType type,TestValue v,string path)
        {
            void Record(TestValue row,string prefix)
            {
                foreach (var f in type.VisibleFields)
                    Visit(f.Type,row.Fields.GetValueOrDefault(f.Key) ?? TestValue.Null,prefix+"/"+f.Key);
            }
            if (v.Kind != TestValueKind.Null)
            {
                if (type.Kind == OutputKind.Table)
                {
                    foreach (var row in v.Items)
                        Record(row,path+"["+Uri.EscapeDataString(row.Fields[type.RowKey!].Text!)+"]");
                    return;
                }
                if (type.Kind == OutputKind.Record) { Record(v,path); return; }
                if (type.Kind == OutputKind.List)
                {
                    for (int i=0;i<v.Items.Count;i++) Visit(type.Element!,v.Items[i],$"{path}[{i}]");
                    return;
                }
                if (type.Kind == OutputKind.Measurement)
                {
                    foreach (var key in new[] { "value","verdict" })
                        Visit(type.Field(key).Type,v.Fields[key],path+"/"+key);
                    return;
                }
            }
            string? text = v.Kind switch
            {
                TestValueKind.Number => v.Number.ToString("R",CultureInfo.InvariantCulture),
                TestValueKind.Boolean => v.Boolean ? "true" : "false",
                TestValueKind.Text when type.Kind is OutputKind.Identifier or OutputKind.Verdict or
                    OutputKind.Choice or OutputKind.Status or OutputKind.Timestamp => v.Text,
                TestValueKind.Null => null,
                _ => "已隐去"
            };
            var cell = new PublicCell(run,call,path,type.Identity,type.Kind.ToString(),type.Unit,text);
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

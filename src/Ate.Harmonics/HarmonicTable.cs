using Ate.Components;
using Ate.Outputs;
using SimpleSharp.TestEngine;

namespace Ate.Harmonics;

public sealed class HarmonicTable : IExtensionType
{
    internal static TestParameter Native => new("bins",TestValueKind.Array,Element:new("bin",TestValueKind.Record,
        Members:[new("frequency",TestValueKind.Number,Unit:"Hz"),new("rms",TestValueKind.Number,Unit:"V"),
            new("phase",TestValueKind.Number,Unit:"deg",Nullable:true)]));

    public OutputType Type => new("ate.harmonics","spectrum",1,OutputKind.Table)
    {
        RowKey="id", StableRows=true, Fields=[
            new("id","分量",OutputType.Basic(OutputKind.Identifier)),
            new("order","阶次",HarmonicAnalysis.Number("count")),
            new("frequency","频率",HarmonicAnalysis.Number("Hz")),
            new("rms","有效值",HarmonicAnalysis.Number("V")),
            new("phase","相位",HarmonicAnalysis.Number("deg"),Nullable:true)]
    };

    private static string Key(int order) => "H" + order.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public TestValue ToPublic(TestValue native,CancellationToken token)
    {
        Native.Validate(native);
        return TestValue.List(native.Items.Select((row,i) =>
        {
            token.ThrowIfCancellationRequested();
            return TestValue.Record(new Dictionary<string,TestValue>(row.Fields)
            {
                ["id"]=TestValue.String(Key(i+1)),["order"]=TestValue.Numeric(i+1,"count")
            });
        }));
    }

    public void Validate(TestValue value)
    {
        Type.Project(value);
        if (value.Items.Count is <2 or >32) throw new InvalidDataException("频谱行数无效");
        double fundamental = value.Items[0].Fields["frequency"].Number;
        int order = 0;
        foreach (var bin in value.Items)
        {
            order++;
            var row = bin.Fields;
            if (fundamental <= 0 || row["order"].Number != order || row["id"].Text != Key(order) ||
                row["frequency"].Number != order*fundamental || row["rms"].Number < 0 ||
                row["phase"].Number is < -180 or > 180 || order == 1 && (row["rms"].Number == 0 ||
                    row["phase"].Kind == TestValueKind.Null))
                throw new InvalidDataException("谐波顺序、频率、相位或有效值无效");
        }
    }

    public TestValue FromPublic(TestValue value,CancellationToken token)
    {
        Validate(value);
        return TestValue.List(value.Items.Select(row =>
        {
            token.ThrowIfCancellationRequested();
            return TestValue.Record(row.Fields.Where(pair => pair.Key is "frequency" or "rms" or "phase"));
        }));
    }
}

using System.Buffers.Binary;
using System.IO.Compression;

namespace Ate.DataFiles;

// Render only the selected values. No title, source metadata, absolute
// coordinates or tooltip payload is embedded in an image-only grant.
internal static class CurveImage
{
    internal static byte[] Render(MeasurementSeries points, double from,double to,CancellationToken token)
    {
        var (first,last) = points.Range(from,to);
        DataContainer.Require(first >= 0);
        const int width=800, height=320, stride=1+width*3;
        byte[] pixels = new byte[stride*height];
        Array.Fill(pixels,(byte)255);
        for (int y=0;y<height;y++) pixels[y*stride]=0;
        void Dot(int x,int y,byte red,byte green,byte blue)
        {
            if ((uint)x >= width || (uint)y >= height) return;
            int offset=y*stride+1+x*3;
            pixels[offset]=red;
            pixels[offset+1]=green;
            pixels[offset+2]=blue;
        }
        for (int y=40;y<height;y+=40)
            for (int x=16;x<width-16;x++) Dot(x,y,218,228,236);
        var stats=DataAnalysis.Calculate(points,from,to,token);
        double span=stats.Span!.Value;
        DataContainer.Require(double.IsFinite(span));
        int px=0, py=0;
        for (int i=first;i<=last;i++)
        {
            if ((i & 4095)==0) token.ThrowIfCancellationRequested();
            int x = first == last ? width/2 : 16+(int)((width-33)*(double)(i-first)/(last-first));
            int y = span == 0 ? height/2 : height-17-(int)((height-33)*((points[i]-stats.Low!.Value)/span));
            if (i == first) { px=x; py=y; }
            int steps=Math.Max(1,Math.Max(Math.Abs(x-px),Math.Abs(y-py)));
            for (int j=0;j<=steps;j++)
            {
                int a=px+(x-px)*j/steps,b=py+(y-py)*j/steps;
                Dot(a,b,8,99,162);
                Dot(a,b+1,8,99,162);
            }
            px=x;
            py=y;
        }
        using var output = new MemoryStream();
        output.Write([137,80,78,71,13,10,26,10]);
        void Word(uint number)
        {
            Span<byte> bytes=stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes,number);
            output.Write(bytes);
        }
        void Chunk(ReadOnlySpan<byte> name,ReadOnlySpan<byte> bytes)
        {
            Word((uint)bytes.Length);
            int start=(int)output.Position;
            output.Write(name);
            output.Write(bytes);
            uint checksum=uint.MaxValue;
            foreach (var b in output.GetBuffer().AsSpan(start,4+bytes.Length))
            {
                checksum ^= b;
                for (int i=0;i<8;i++) checksum=(checksum>>1)^((checksum&1)==1 ? 0xedb88320u : 0);
            }
            Word(~checksum);
        }
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header,width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4),height);
        header[8]=8;
        header[9]=2;
        Chunk("IHDR"u8,header);
        using var compressed = new MemoryStream();
        using (var stream = new ZLibStream(compressed,CompressionLevel.Fastest,true)) stream.Write(pixels);
        Chunk("IDAT"u8,compressed.ToArray());
        Chunk("IEND"u8,[]);
        return output.ToArray();
    }
}

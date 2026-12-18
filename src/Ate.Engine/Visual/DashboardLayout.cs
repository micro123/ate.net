namespace Ate.Visual;

public static class DashboardLayout
{
    public const int Columns = 12, Rows = 8;
    public const string Current = "当前工位";
    private static readonly string[] Fields = ["状态", "序列号", "摘要"];
    public static string[] BindingsFor(string[] stations) =>
        ["文本", ..Fields.SelectMany(field => stations.Append(Current).Select(station => $"{field} {station}"))];

    private static bool Valid(string? binding) => binding == "文本" ||
        binding?.Split(' ') is [var field, var id] && Fields.Contains(field) && (id == Current || StationProfile.ValidId(id));

    internal static void Validate(Tile[] tiles)
    {
        bool[,] occupied = new bool[Columns, Rows];
        foreach (var tile in tiles)
        {
            if (tile == null || !Valid(tile.Field) || tile.Text == null || tile.Text.Length > 48 ||
                tile.Text.Any(char.IsControl) || tile.Width is < 3 or > Columns || tile.Height is < 1 or > Rows ||
                tile.X < 0 || tile.X > Columns - tile.Width || tile.Y < 0 || tile.Y > Rows - tile.Height)
                throw new InvalidDataException("信息卡绑定、文字或尺寸超出范围");
            for (int x = tile.X; x < tile.X + tile.Width; ++x)
                for (int y = tile.Y; y < tile.Y + tile.Height; ++y)
                {
                    if (occupied[x,y]) throw new InvalidDataException("信息卡重叠，请移到空白区域");
                    occupied[x,y] = true;
                }
        }
    }

    public static string Display(Tile tile, string current, Func<string, (string Serial, string State, string Summary)> station)
    {
        if (tile.Field == "文本") return tile.Text;
        var parts = tile.Field.Split(' ');
        var id = parts[1] == Current ? current : parts[1];
        var data = station(id);
        string value = parts[0] switch
        {
            "状态" => data.State, "序列号" => data.Serial, _ => data.Summary
        };
        return (tile.Text == "" ? parts[0] + " " + id : tile.Text) + "    " + (value == "" ? "—" : value);
    }
}

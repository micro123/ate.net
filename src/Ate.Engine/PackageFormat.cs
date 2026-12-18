using System.Text.Json;

namespace Ate;

internal static class PackageFormat
{
    internal const string Gui = "ATE.NET/Gui/1";
    internal const int GuiMaximumBytes = 2 * 1024 * 1024;

    internal static string Read(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("运行包根值必须为对象。");
        string? format = null;
        foreach (var property in root.EnumerateObject())
        {
            if (!property.NameEquals("Format")) continue;
            if (format != null || property.Value.ValueKind != JsonValueKind.String)
                throw new InvalidDataException("运行包格式字段重复或无效。");
            format = property.Value.GetString();
        }
        return !string.IsNullOrEmpty(format) ? format : throw new InvalidDataException("运行包缺少格式。");
    }

    internal static void CheckGuiSize(int size)
    {
        if (size is < 1 or > GuiMaximumBytes) throw new InvalidDataException("GUI 运行包大小无效。");
    }
}

internal sealed class GuiPackageUnsupportedException() : IOException("GUI 运行包请使用本机 --run-gui 入口并安装 GUI 自动化运行组件。");

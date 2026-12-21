using System.Globalization;
using System.Text.Json;
using Ate.Extensions;
using Ate.Simulation;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;

namespace Ate.Views;

internal sealed partial class DriverWorkspace
{
    private static readonly string[] Kinds = ["read", "write", "fixed", "on", "off", "status"];
    private static readonly string[] KindTitles = ["读数值", "写数值", "固定设置", "开启输出", "关闭输出", "读状态"];

    private void EditType(Func<DriverFile, string, string?> choose, LineDefinition? imported = null)
    {
        var initial = imported ?? (_domain.Definition == null ? null : LineDefinition.Parse(_domain.Definition));
        var error = StudioUi.Text("填写字段和动作后生成 JavaScript 草稿。整机独占，仅使用虚拟 UART。");
        error.Name = "TypeStatus";
        var fields = new EditableRows { Spacing = 6 };
        var actions = new EditableRows { Spacing = 6 };
        var registers = new List<Func<LineRegister>>();
        var methods = new List<Func<LineAction>>();
        int rowId = 0;
        static TextBox Input(string name, string value)
        {
            var field = Field(name);
            field.Text = value;
            return field;
        }
        static string F(double value) => value.ToString("R", CultureInfo.InvariantCulture);
        static int Int(TextBox box) => int.TryParse(box.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int n)
            ? n : throw new InvalidDataException($"{box.AccessibleName} 需要整数。");
        static double Real(TextBox box) => double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double n)
            && double.IsFinite(n) ? n : throw new InvalidDataException($"{box.AccessibleName} 需要有限数值。");
        static Grid Line(string spec, params Control[] cells)
        {
            var row = StudioUi.Columns(spec, cells);
            row.RowSpec = "auto";
            return row;
        }
        static Grid Labels(string spec, params string[] titles) =>
            Line(spec, titles.Select(label => StudioUi.Text(label,13,StudioUi.Muted)).ToArray());
        void Try(Action action)
        {
            try { action(); }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                error.Text = e.Message;
                error.Foreground = StudioUi.Danger;
            }
        }
        Button Key(string caption,string name,Action action,bool primary = false)
        {
            var b = StudioUi.Tool(name,caption,primary);
            b.Click += (_,_) => Try(action);
            return b;
        }
        var id = Input("类型标识",initial?.Id ?? "my-device");
        var title = Input("类型名称",initial?.Title ?? "自定义仪器");
        var version = Input("接口版本",(initial?.Version ?? 1).ToString(CultureInfo.InvariantCulture));
        var off = Input("关闭状态码",initial?.OffCode ?? "0");
        var on = Input("开启状态码",initial?.OnCode ?? "1");
        var hz = Input("频率字段",initial?.Sine?.Frequency ?? "");
        var amplitude = Input("峰峰值字段",initial?.Sine?.PeakToPeak ?? "");
        const string fieldWidths = "1.3*,0.8*,1.2*,*,*,68,86,58";
        const string methodWidths = "1.3*,1.3*,108,1.1*,*,58";
        void AddField(LineRegister field)
        {
            if (registers.Count >= 32) throw new InvalidDataException("最多 32 个数值字段。");
            string number = (++rowId).ToString(CultureInfo.InvariantCulture);
            var name = Input("字段名" + number,field.Name);
            var unit = Input("单位" + number,field.Unit);
            var min = Input("下限" + number,F(field.Minimum));
            var max = Input("上限" + number,F(field.Maximum));
            var value = Input("初值" + number,F(field.Initial));
            var places = Input("小数位" + number,field.Decimals.ToString(CultureInfo.InvariantCulture));
            var digits = Input("回读整数位" + number,field.ReadDigits.ToString(CultureInfo.InvariantCulture));
            LineRegister Read() => new(name.Text,unit.Text,Real(min),Real(max),Real(value),Int(places),Int(digits));
            var row = Line(fieldWidths,name,unit,min,max,value,places,digits);
            var remove = Key("删除","DropField"+number,() => { fields.Remove(row); registers.Remove(Read); });
            Grid.SetColumn(remove,7);
            row.Add(remove);
            fields.Add(row);
            registers.Add(Read);
        }
        void AddMethod(LineAction a)
        {
            if (methods.Count >= 32) throw new InvalidDataException("最多 32 个动作。");
            string number = (++rowId).ToString(CultureInfo.InvariantCulture);
            var name = Input("方法名"+number,a.Name);
            var label = Input("动作名称"+number,a.Title);
            var kind = Select("动作类型"+number,KindTitles);
            kind.SelectedIndex = Array.IndexOf(Kinds,a.Kind);
            var command = Input("行命令"+number,a.Command);
            var register = Input("关联字段"+number,a.Register ?? "");
            void Update() => register.IsEnabled = kind.SelectedIndex is 0 or 1;
            kind.SelectionChanged += (_,_) => Update();
            Update();
            LineAction Read() => new(name.Text,label.Text,Kinds[kind.SelectedIndex],command.Text,
                register.IsEnabled ? register.Text : null);
            var row = Line(methodWidths,name,label,kind,command,register);
            var remove = Key("删除","DropMethod"+number,() => { actions.Remove(row); methods.Remove(Read); });
            Grid.SetColumn(remove,5);
            row.Add(remove);
            actions.Add(row);
            methods.Add(Read);
        }
        foreach (var field in initial?.Registers ?? []) AddField(field);
        foreach (var method in initial?.Actions ?? []) AddMethod(method);
        LineDefinition ReadType()
        {
            var definition = new LineDefinition(id.Text,Int(version),title.Text,registers.Select(r => r()).ToArray(),
                methods.Select(m => m()).ToArray(),hz.Text == "" && amplitude.Text == "" ? null : new(hz.Text,amplitude.Text),
                off.Text,on.Text);
            definition.Validate();
            return definition;
        }
        void Close()
        {
            _typeEditor.Visible = false;
            _typeEditor.Child = null;
        }
        void WriteDefinition()
        {
            var spec = ReadType();
            if (choose(DriverFile.ExportType, spec.Id) is not { } path) return;
            using var json = JsonDocument.Parse(spec.Encode());
            var bytes = JsonSerializer.SerializeToUtf8Bytes(json.RootElement, new JsonSerializerOptions { WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            if (bytes.Length > LineDefinition.MaxBytes) bytes = System.Text.Encoding.UTF8.GetBytes(spec.Encode());
            DeviceExtensionStore.Write(path,bytes,overwrite:false);
            error.Foreground = StudioUi.Good;
            error.Text = "已保存设备类型    " + Path.GetFileName(path);
        }
        void Generate()
        {
            var spec = ReadType();
            var draft = DriverDraft.New(spec.Domain);
            var prior = Snapshot();
            _drafts[_domain] = prior;
            if (draft.Definition == prior.Definition)
            {
                Close();
                Status("设备定义未改变。可用“恢复模板”重新生成代码。");
                return;
            }
            Load(draft);
            Close();
            Status("已生成 " + spec.Title + " 的驱动草稿。请检查、试跑并另存。");
        }
        var header = StudioUi.Header("instrument","非标准设备类型",StudioUi.Bar(7,
            Key("返回","CloseType",Close), Key("另存类型…","ExportType",WriteDefinition),
            Key("生成驱动草稿","GenerateDriver",Generate,true)));
        var body = StudioUi.Stack(12);
        body.Padding = new(14);
        void Section(string icon,string caption,Control child,Control? action = null)
        {
            var heading = StudioUi.Heading(icon,caption);
            body.Add(StudioUi.Surface(StudioUi.Stack(9,action == null ? heading : Line("*,auto",heading,action),child)));
        }
        const string basic = "1.5*,1.5*,*,*,*";
        Section("instrument","类型与输出状态",StudioUi.Stack(5,
            Labels(basic,"类型标识","类型名称","接口版本","关闭状态码","开启状态码"),
            Line(basic,id,title,version,off,on)));
        Section("library","数值字段",StudioUi.Stack(6,
            Labels(fieldWidths,"字段名","单位","下限","上限","模拟初值","小数位","回读整数位",""),fields),
            Key("添加字段","AddTypeField",() => AddField(new("value","Hz",0,100,1,2))));
        Section("blocks","动作与命令",StudioUi.Stack(6,
            Labels(methodWidths,"方法名","节点名称","动作类型","行命令","关联字段",""),actions,
            StudioUi.Text("写数值时，命令后自动追加定点数。读取与写入同一数值时填写相同字段名。",13,StudioUi.Muted)),
            Key("添加动作","AddTypeMethod",() => AddMethod(new("readValue","读取数值","read","READ?","value"))));
        Section("branch","正弦激励仿真（可选）",StudioUi.Stack(6,
            Labels("*,*","频率字段（Hz）","峰峰值字段（V）"),Line("*,*",hz,amplitude)));
        var scroll = new ScrollViewer { Content = body, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var footer = StudioUi.Surface(error,12,StudioUi.Paper,false);
        Grid.SetRow(scroll,1);
        Grid.SetRow(footer,2);
        _typeEditor.Child = new Grid { RowSpec = "auto,*,auto" }.Add(header,scroll,footer);
        StopSharing();
        _typeEditor.Visible = true;
    }
}

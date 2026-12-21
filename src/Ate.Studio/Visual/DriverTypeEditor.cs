using System.Globalization;
using System.Text.Json;
using Ate.DeviceSdk;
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
        const string help = "填写字段和动作后生成 JavaScript 草稿。整机独占，仅使用虚拟 UART。";
        var error = StudioUi.Text(help);
        error.Name = "TypeStatus";
        var fields = new EditableRows { Spacing = 6 };
        var actions = new EditableRows { Spacing = 6 };
        var choices = new EditableRows { Spacing = 6 };
        var variants = new EditableRows { Spacing = 6 };
        var constraints = new EditableRows { Spacing = 6 };
        var registers = new List<Func<LineRegister>>();
        var methods = new List<Func<LineAction>>();
        var options = new List<Func<(string Field, DeviceOption Option)>>();
        var models = new List<Func<DeviceModel>>();
        var limits = new List<Func<(string Model, DeviceLimit Limit)>>();
        int optionId = 0, modelId = 0, limitId = 0;
        int rowId = 0;
        static TextBox Input(string name, string value)
        {
            var field = Field(name);
            field.Text = value;
            return field;
        }
        static string F(double? value) => value?.ToString("R", CultureInfo.InvariantCulture) ?? "";
        static string[] Items(TextBox box) => string.IsNullOrWhiteSpace(box.Text) ? [] :
            box.Text.Split([',','，'],StringSplitOptions.TrimEntries);
        static int Int(TextBox box) => int.TryParse(box.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int n)
            ? n : throw new InvalidDataException($"{box.AccessibleName} 需要整数。");
        static double Real(TextBox box) => double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double n)
            && double.IsFinite(n) ? n : throw new InvalidDataException($"{box.AccessibleName} 需要有限数值。");
        static double? Optional(TextBox box) => box.Text.Length == 0 ? null : Real(box);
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
            error.Text = help;
            error.Foreground = StudioUi.Body;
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
        var slot = Input("波形槽字段",initial?.Waveform?.Register ?? "");
        var sine = Input("正弦码",F(initial?.Waveform?.SineCode));
        var first = Input("首槽码",F(initial?.Waveform?.FirstCode));
        const string fieldWidths = "1.3*,0.8*,1.2*,*,*,68,86,58";
        const string methodWidths = "1.4*,1.3*,108,*,*,1.2*,58";
        const string three = "*,*,1.5*,58";
        const string limitWidths = "1.2*,1.3*,*,*,1.4*,*,58";
        void Append<T>(EditableRows rows, List<Func<T>> readers, string key, string widths,
            Func<T> read, params Control[] inputs)
        {
            var row = Line(widths, inputs);
            var remove = Key("删除",key,() => { rows.Remove(row); readers.Remove(read); });
            Grid.SetColumn(remove,inputs.Length);
            row.Add(remove);
            rows.Add(row);
            readers.Add(read);
        }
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
            Append(fields,registers,"DropField"+number,fieldWidths,Read,name,unit,min,max,value,places,digits);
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
            var only = Input("专属型号"+number,string.Join(",",a.OnlyOn ?? []));
            void Update() => register.IsEnabled = kind.SelectedIndex is 0 or 1;
            kind.SelectionChanged += (_,_) => Update();
            Update();
            LineAction Read() => new(name.Text,label.Text,Kinds[kind.SelectedIndex],command.Text,
                register.IsEnabled ? register.Text : null, string.IsNullOrWhiteSpace(only.Text) ? null : Items(only));
            Append(actions,methods,"DropMethod"+number,methodWidths,Read,name,label,kind,command,register,only);
        }
        void AddOption(string field, DeviceOption? entry = null)
        {
            if (options.Count >= 32 * 64) throw new InvalidDataException("每个字段最多 64 项。");
            int i = ++optionId;
            var key = Input("选项字段"+i,field);
            var number = Input("选项数值"+i,F(entry?.Value));
            var label = Input("选项名称"+i,entry?.Title ?? "");
            Append(choices,options,"DropOption"+i,three,() => (key.Text,new(Real(number),label.Text)),key,number,label);
        }
        void AddModel(DeviceModel? model = null)
        {
            if (models.Count >= 16) throw new InvalidDataException("最多 16 个型号。");
            int i = ++modelId;
            var key = Input("型号标识"+i,model?.Id ?? "");
            var label = Input("型号名称"+i,model?.Title ?? "");
            var disabled = Input("停用方法"+i,string.Join(",",model?.Disabled ?? []));
            Append(variants,models,"DropModel"+i,three,() => new(key.Text,label.Text,Items(disabled),[]),key,label,disabled);
        }
        void AddLimit(string model,DeviceLimit? limit = null)
        {
            if (limits.Count >= 16 * 32) throw new InvalidDataException("每个型号最多 32 个方法限制。");
            int i = ++limitId;
            var key = Input("限制型号"+i,model);
            var method = Input("限制方法"+i,limit?.Method ?? "");
            var min = Input("型号下限"+i,F(limit?.Minimum));
            var max = Input("型号上限"+i,F(limit?.Maximum));
            var allowed = Input("可选数值"+i,string.Join(",",(limit?.Allowed ?? []).Select(v => F(v))));
            var start = Input("型号初值"+i,F(limit?.Initial));
            double Number(string text) => double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out double n)
                && double.IsFinite(n) ? n : throw new InvalidDataException($"{key.Text} 的 {method.Text} 可选值须用逗号分隔。");
            Append(constraints,limits,"DropLimit"+i,limitWidths,() => (key.Text,
                new(method.Text,Optional(min),Optional(max),string.IsNullOrWhiteSpace(allowed.Text) ? null :
                    Items(allowed).Select(Number).ToArray(),Optional(start))),key,method,min,max,allowed,start);
        }
        foreach (var field in initial?.Registers ?? [])
        {
            AddField(field);
            foreach (var option in field.Options ?? []) AddOption(field.Name,option);
        }
        foreach (var method in initial?.Actions ?? []) AddMethod(method);
        foreach (var model in initial?.Models ?? [])
        {
            AddModel(model);
            foreach (var limit in model.Limits) AddLimit(model.Id,limit);
        }
        LineDefinition ReadType()
        {
            var readFields = registers.Select(r => r()).ToArray();
            var readModels = models.Select(m => m()).ToArray();
            foreach (var group in options.Select(o => o()).GroupBy(o => o.Field))
            {
                int index = Array.FindIndex(readFields,f => f.Name == group.Key);
                if (index < 0) throw new InvalidDataException($"选项关联的字段 {group.Key} 不存在。");
                readFields[index] = readFields[index] with { Options = group.Select(o => o.Option).ToArray() };
            }
            foreach (var group in limits.Select(l => l()).GroupBy(l => l.Model))
            {
                int index = Array.FindIndex(readModels,m => m.Id == group.Key);
                if (index < 0) throw new InvalidDataException($"限制关联的型号 {group.Key} 不存在。");
                readModels[index] = readModels[index] with { Limits = group.Select(l => l.Limit).ToArray() };
            }
            var definition = new LineDefinition(id.Text,Int(version),title.Text,readFields,
                methods.Select(m => m()).ToArray(),hz.Text == "" && amplitude.Text == "" ? null : new(hz.Text,amplitude.Text),
                off.Text,on.Text,readModels.Length == 0 ? null : readModels,
                slot.Text == "" && sine.Text == "" && first.Text == "" ? null : new(slot.Text,Int(sine),Int(first)));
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
            Labels(methodWidths,"方法名","节点名称","动作类型","行命令","关联字段","专属型号",""),actions,
            StudioUi.Text("读写同一数值时关联同一个字段。专属型号填写标识，多个用逗号分隔，留空表示共有。",13,StudioUi.Muted)),
            Key("添加动作","AddTypeMethod",() => AddMethod(new("readValue","读取数值","read","READ?","value"))));
        Section("library","离散选项",StudioUi.Stack(6,
            Labels(three,"关联字段","逻辑数值","显示名称",""),choices),
            Key("添加选项","AddTypeOption",() => AddOption("")));
        Section("instrument","系列型号",StudioUi.Stack(6,
            Labels(three,"型号标识","显示名称","停用方法名（逗号分隔）",""),variants,
            StudioUi.Text("第一项作为试跑和新角色的默认型号。只有在本表声明的型号才可使用专属方法。",13,StudioUi.Muted)),
            Key("添加型号","AddTypeModel",() => AddModel()));
        Section("blocks","型号参数限制",StudioUi.Stack(6,
            Labels(limitWidths,"型号标识","方法名","下限","上限","可选数值","初值",""),constraints,
            StudioUi.Text("上下限须成对填写。可选数值用逗号分隔。留空继承系列设置。",13,StudioUi.Muted)),
            Key("添加限制","AddTypeLimit",() => AddLimit("")));
        const string signal = "1.3*,1.3*,1.2*,*,*";
        Section("branch","信号激励仿真（可选）",StudioUi.Stack(6,
            Labels(signal,"频率字段（Hz）","峰峰值字段（V）","波形槽字段","正弦码","首槽码"),
            Line(signal,hz,amplitude,slot,sine,first),
            StudioUi.Text("只模拟正弦时填写前两项。任意波需另设 count 类型的整数槽，槽 0 为正弦，槽 1 使用首槽码。",13,StudioUi.Muted)));
        var scroll = new ScrollViewer { Content = body, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var footer = StudioUi.Surface(error,12,StudioUi.Paper,false);
        Grid.SetRow(scroll,1);
        Grid.SetRow(footer,2);
        _typeEditor.Child = new Grid { RowSpec = "auto,*,auto" }.Add(header,scroll,footer);
        StopSharing();
        _typeEditor.Visible = true;
    }
}

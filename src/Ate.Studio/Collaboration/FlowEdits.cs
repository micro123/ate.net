using System.Globalization;
using System.Text.Json;
using Ate.Visual;

namespace Ate.Collaboration;

// Only the listed semantic fields cross the adapter. Never deserialize a client-supplied Block.
internal static class FlowEdits
{
    internal sealed class Invalid(int action, string parameter) : Exception
    {
        internal int Action => action;
        internal string Field => parameter;
    }

    internal static readonly BlockKind[] Kinds =
    [
        BlockKind.Supply, BlockKind.Load, BlockKind.Read, BlockKind.Check, BlockKind.ErrorPercent,
        BlockKind.Constant, BlockKind.Report, BlockKind.Group, BlockKind.Sweep, BlockKind.Repeat,
        BlockKind.IfFail, BlockKind.IfPass, BlockKind.IfInside, BlockKind.IfOutside, BlockKind.Break,
        BlockKind.Continue, BlockKind.Absolute, BlockKind.Gain, BlockKind.Add, BlockKind.Subtract,
        BlockKind.Multiply, BlockKind.Divide, BlockKind.Ratio, BlockKind.Lesser, BlockKind.Greater,
        BlockKind.ConvertUnit
    ];

    internal static string[] Parameters(BlockKind kind) => kind switch
    {
        BlockKind.Supply or BlockKind.Load => ["value","input"],
        BlockKind.Constant => ["value","unit"],
        BlockKind.Repeat => ["value"],
        BlockKind.Sweep => ["points","unit"],
        BlockKind.Check or BlockKind.IfInside or BlockKind.IfOutside => ["input","low","high","unit"],
        BlockKind.ErrorPercent => ["input","value","low","high"],
        BlockKind.Gain => ["input","value","unit"],
        BlockKind.Absolute or BlockKind.ConvertUnit or BlockKind.Report => ["input","unit"],
        BlockKind.IfFail or BlockKind.IfPass => ["input"],
        _ when ScalarMath.Binary(kind) => ["input","inputB"],
        _ => []
    };

    internal static string FixedUnit(BlockKind kind) => kind switch
    {
        BlockKind.Supply or BlockKind.Read => "V", BlockKind.Load => "A",
        BlockKind.ErrorPercent => "%", BlockKind.Repeat => "1", _ => ""
    };

    internal static object Catalog(VisualProject project, bool edit) => new
    {
        stations = StationPlan.For(project).Ids,
        actions = edit ? new[] { "insert","update","move","remove" } : [],
        maxActions = 32, maxNodes = 128, maxExpanded = 1000, maxPoints = 128,
        location = "parent and after are IDs. Empty parent means root, empty after means first child. Move/remove include descendants.",
        inputs = "Inputs must be upstream in scope. Supply/Load take either input or value. Binary units are inferred. Repeat uses value. Sweep uses points.",
        kinds = Kinds.Select(k => new
        {
            kind = k.ToString(), parameters = Parameters(k), fixedUnit = FixedUnit(k),
            container = new Block("sample",k,"").Container,
            formula = ScalarMath.Binary(k) || k == BlockKind.Absolute ? ScalarMath.Formula(k) : null
        })
    };

    private static string Text(JsonElement obj,string key,int limit,bool empty=false)
    {
        if (!obj.TryGetProperty(key,out var field) || field.ValueKind != JsonValueKind.String ||
            field.GetString() is not { } s || s.Length > limit || (!empty && string.IsNullOrWhiteSpace(s)) ||
            s.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) is UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)) throw new Invalid(0,key);
        return s;
    }

    private static int Find(List<Block> blocks,string id,string field)
    {
        int at = blocks.FindIndex(b => b.Id == id);
        return at < 0 ? throw new Invalid(0,field) : at;
    }

    private static int End(List<Block> blocks,int at)
    {
        var tree = new HashSet<string> { blocks[at].Id };
        int i = at+1;
        while (i < blocks.Count && tree.Contains(blocks[i].Parent)) tree.Add(blocks[i++].Id);
        return i;
    }

    private static int Location(List<Block> blocks,string parent,string after)
    {
        int owner = parent == "" ? -1 : Find(blocks,parent,"parent");
        if (owner >= 0 && !blocks[owner].Container) throw new Invalid(0,"parent");
        if (after == "") return owner+1;
        int sibling = Find(blocks,after,"after");
        if (blocks[sibling].Parent != parent) throw new Invalid(0,"after");
        return End(blocks,sibling);
    }

    private static Block Configure(Block b, JsonElement action, bool insert)
    {
        bool Has(string name) => action.TryGetProperty(name,out _);
        double Number(string key,double original)
        {
            if (!Has(key)) return original;
            var field = action.GetProperty(key);
            return field.ValueKind == JsonValueKind.Number && field.TryGetDouble(out double d) && double.IsFinite(d)
                ? d : throw new Invalid(0,key);
        }
        var options = Parameters(b.Kind);
        string[] common = insert ? ["op","node","title","kind","parent","after"] : ["op","node","title"];
        foreach (var p in action.EnumerateObject())
            if (!common.Contains(p.Name) && !options.Contains(p.Name)) throw new Invalid(0,"parameters");
        if (insert)
        {
            foreach (string key in options)
                if (!Has(key) && b.Kind is not (BlockKind.Supply or BlockKind.Load)) throw new Invalid(0,key);
        }
        bool fromValue = b.Kind is BlockKind.Supply or BlockKind.Load;
        if (fromValue && ((insert && !Has("input") && !Has("value")) || Has("input") && Has("value")))
            throw new Invalid(0,"input");
        string values = b.Values;
        if (Has("points"))
        {
            var points = action.GetProperty("points");
            if (points.ValueKind != JsonValueKind.Array || points.GetArrayLength() is < 1 or > 128) throw new Invalid(0,"points");
            values = string.Join(',',points.EnumerateArray().Select(p =>
                p.ValueKind == JsonValueKind.Number && p.TryGetDouble(out var value) && double.IsFinite(value)
                    ? value.ToString("R",CultureInfo.InvariantCulture) : throw new Invalid(0,"points")));
        }
        b = b with
        {
            Title = Has("title") ? Text(action,"title",64) : b.Title,
            Value = fromValue && Has("input") ? 0 : Number("value",b.Value),
            Unit = Has("unit") ? Text(action,"unit",32,true) : b.Unit,
            Low = Number("low",b.Low), High = Number("high",b.High), Values = values,
            Input = Has("input") ? Text(action,"input",48) : fromValue && Has("value") ? "" : b.Input,
            InputB = Has("inputB") ? Text(action,"inputB",48) : b.InputB
        };
        return b;
    }

    private static void Apply(List<Block> blocks, HashSet<string> used, JsonElement action)
    {
        if (action.ValueKind != JsonValueKind.Object) throw new Invalid(0,"action");
        string op = Text(action,"op",12), id = Text(action,"node",48);
        if (!id.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')) throw new Invalid(0,"node");
        if (op == "insert")
        {
            if (blocks.Count >= 128 || !used.Add(id)) throw new Invalid(0,"node");
            string name = Text(action,"kind",32);
            if (!Enum.TryParse<BlockKind>(name,out var kind) || kind.ToString() != name || !Kinds.Contains(kind))
                throw new Invalid(0,"kind");
            var parent = Text(action,"parent",48,true);
            int destination = Location(blocks,parent,Text(action,"after",48,true));
            var block = new Block(id,kind,Text(action,"title",64),parent,Unit:FixedUnit(kind));
            blocks.Insert(destination,Configure(block,action,true));
            return;
        }
        int at = Find(blocks,id,"node");
        if (op == "update")
        {
            blocks[at] = Configure(blocks[at],action,false);
            return;
        }
        if (op is not ("move" or "remove") || action.EnumerateObject().Count() != (op == "move" ? 4 : 2))
            throw new Invalid(0,"op");
        int count = End(blocks,at)-at;
        var subtree = blocks.GetRange(at,count);
        blocks.RemoveRange(at,count);
        if (op == "remove") return;
        string newParent = Text(action,"parent",48,true);
        subtree[0] = subtree[0] with { Parent = newParent };
        blocks.InsertRange(Location(blocks,newParent,Text(action,"after",48,true)),subtree);
    }

    internal static (VisualProject Project,string Description) Build(VisualProject original, VisualProject basis,JsonElement request)
    {
        if (!SimulationWorker.Allowed(basis) || basis.Blocks.Any(b => b.Spec != "" || b.Disabled))
            throw new Invalid(0,"protected");
        string reason = Text(request,"reason",240);
        var actions = request.GetProperty("actions");
        if (actions.ValueKind != JsonValueKind.Array || actions.GetArrayLength() is < 1 or > 32)
            throw new Invalid(0,"actions");
        var blocks = basis.Blocks.ToList();
        var used = original.Blocks.Concat(blocks).Select(b => b.Id).ToHashSet();
        int index = 0;
        foreach (var action in actions.EnumerateArray())
        {
            index++;
            try { Apply(blocks,used,action); }
            catch (Invalid failure) { throw new Invalid(index,failure.Field); }
        }

        // Validate the final graph as a unit. A caller can rewire references and remove the
        // old source in the same proposal, but never leave dangling inputs behind.
        var seen = new HashSet<string>();
        for (int i = 0; i < blocks.Count; i++)
        {
            var block = blocks[i];
            if (block.Input != "" && !seen.Contains(block.Input) || block.InputB != null && !seen.Contains(block.InputB))
                throw new Invalid(0,"upstream");
            if (ScalarMath.Binary(block.Kind)) blocks[i] = ScalarMath.Connect(block,block.Input,block.InputB,blocks);
            seen.Add(block.Id);
        }
        var candidate = basis with { Blocks = [..blocks] };
        if (!SimulationWorker.Allowed(candidate) || blocks.SequenceEqual(basis.Blocks) || blocks.SequenceEqual(original.Blocks))
            throw new Invalid(0,"candidate");
        VisualRun.Check(candidate);
        return (candidate,Describe(original,candidate,reason));
    }

    // Compare the reviewed snapshot directly to the current editor baseline, including
    // indirectly changed units and sibling order. An agent's reason is never the diff.
    private static string Describe(VisualProject original,VisualProject next,string reason)
    {
        static Dictionary<string,(Block Node,string After)> Layout(VisualProject p)
        {
            var previous = new Dictionary<string,string>();
            var items = new Dictionary<string,(Block,string)>();
            foreach (var b in p.Blocks)
            {
                items.Add(b.Id,(b,previous.GetValueOrDefault(b.Parent,"")));
                previous[b.Parent] = b.Id;
            }
            return items;
        }
        static string Format((Block Node,string After) item)
        {
            var b = item.Node;
            string input = b.Input == "" ? "" : $"  ← {b.Input}" + (b.InputB == null ? "" : $"、{b.InputB}");
            string parameters = b.Kind switch
            {
                BlockKind.Sweep => $"  [{b.Values}]",
                BlockKind.Supply or BlockKind.Load when b.Input != "" => "",
                _ when Parameters(b.Kind).Contains("value") => $"  {b.Value:R}",
                _ => ""
            };
            if (b.Judge || b.Condition) parameters += $"  [{b.Low:R}, {b.High:R}]";
            return $"{b.Title}  {b.Kind}{input}{parameters} {b.Unit}    " +
                $"{(b.Parent == "" ? "根" : b.Parent)} / {(item.After == "" ? "首位" : item.After+" 之后")}";
        }
        var before = Layout(original);
        var after = Layout(next);
        var lines = new List<string> { "提案说明（来自客户端）    "+reason, "与原工程相比" };
        foreach (var id in before.Keys.Union(after.Keys))
        {
            if (!before.TryGetValue(id,out var a)) lines.Add($"新增 {id}    {Format(after[id])}");
            else if (!after.TryGetValue(id,out var b)) lines.Add($"删除 {id}    {Format(a)}" + (a.Node.Judge ? "    ⚠ 删除判定" : ""));
            else if (a != b)
            {
                string warning = a.Node.Judge && (b.Node.Low < a.Node.Low || b.Node.High > a.Node.High) ? "    ⚠ 放宽判定范围" : "";
                lines.Add($"修改 {id}{warning}\n原    {Format(a)}\n新    {Format(b)}");
            }
        }
        return string.Join("\n",lines);
    }
}

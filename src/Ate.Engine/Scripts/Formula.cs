using System.Globalization;
using System.Text.Json;

namespace Ate.Scripts;

// Type checking covers both sides of short-circuit operators. An inactive branch
// is still parsed, but never performs a division or concatenation at run time.
internal sealed class Formula(string source, Func<string, object> lookup, bool propertyPaths = false)
{
    private int _offset;

    internal static bool Identifier(string? name) => name is { Length: > 0 and <= 32 } &&
        (char.IsLetter(name[0]) || name[0] == '_') && name.All(c => char.IsLetterOrDigit(c) || c == '_') &&
        name is not ("true" or "false" or "__proto__" or "constructor" or "prototype");

    internal static string TypeName(object value) => value switch
    {
        string => "text", bool => "boolean", double => "number", _ => throw new InvalidDataException("不支持的类型。")
    };

    internal object Evaluate(string? expected = null, bool validateOnly = false)
    {
        if (string.IsNullOrWhiteSpace(source) || source.Length > 256) throw Error("表达式为空或超过 256 字符");
        object value = Expression(0, !validateOnly, 0);
        Skip();
        if (_offset != source.Length) throw Error("运算符或字符无效");
        if (expected != null && expected != TypeName(value))
            throw Error($"类型不符，应为 {expected}，实际为 {TypeName(value)}");
        return value;
    }

    private InvalidDataException Error(string reason) => new($"表达式第 {_offset + 1} 列，{reason}。");
    private void Skip()
    {
        while (_offset < source.Length && char.IsWhiteSpace(source[_offset])) ++_offset;
    }

    private bool Take(string token)
    {
        Skip();
        if (!source.AsSpan(_offset).StartsWith(token, StringComparison.Ordinal)) return false;
        _offset += token.Length;
        return true;
    }

    private static readonly (string Symbol, int Priority)[] Operators =
    [
        ("||", 1), ("&&", 2), ("==", 3), ("!=", 3), ("<=", 4), (">=", 4), ("<", 4), (">", 4),
        ("+", 5), ("-", 5), ("*", 6), ("/", 6), ("%", 6)
    ];

    private object Expression(int minimum, bool active, int depth)
    {
        if (depth > 32) throw Error("嵌套超过 32 层");
        object left = Primary(active, depth);
        while (true)
        {
            string? op = null;
            int precedence = 0;
            foreach (var (symbol, priority) in Operators)
                if (priority >= minimum && Take(symbol)) { op = symbol; precedence = priority; break; }
            if (op == null) break;
            bool evaluate = active && !(op == "&&" && left is false || op == "||" && left is true);
            object right = Expression(precedence + 1, evaluate, depth + 1);
            left = Binary(op, left, right, active);
        }
        if (minimum == 0 && Take("?"))
        {
            if (left is not bool condition) throw Error("条件必须是 boolean 类型");
            var yes = Expression(0, active && condition, depth + 1);
            if (!Take(":")) throw Error("三元条件缺少冒号");
            var no = Expression(0, active && !condition, depth + 1);
            if (yes.GetType() != no.GetType()) throw Error("条件结果类型不一致");
            return condition ? yes : no;
        }
        return left;
    }

    private object Primary(bool active, int depth)
    {
        if (Take("("))
        {
            var result = Expression(0, active, depth + 1);
            if (!Take(")")) throw Error("缺少右括号");
            return result;
        }
        if (Take("!")) return Expression(7, active, depth + 1) is bool b ? !b : throw Error("! 需要 boolean 类型");
        if (Take("-")) return Expression(7, active, depth + 1) is double n ? -n : throw Error("- 需要 number 类型");
        if (_offset >= source.Length) throw Error("缺少操作数");
        int start = _offset;
        if (source[start] == '"')
        {
            ++_offset;
            while (_offset < source.Length)
            {
                char c = source[_offset++];
                if (c == '\\' && _offset < source.Length) ++_offset;
                else if (c == '"')
                {
                    try { return JsonSerializer.Deserialize<string>(source[start.._offset])!; }
                    catch (JsonException) { throw Error("文本转义无效"); }
                }
            }
            throw Error("缺少引号");
        }
        if (char.IsAsciiDigit(source[start]) || source[start] == '.')
        {
            while (_offset < source.Length && (char.IsAsciiDigit(source[_offset]) || source[_offset] == '.')) ++_offset;
            if (_offset < source.Length && source[_offset] is 'e' or 'E')
            {
                ++_offset;
                if (_offset < source.Length && source[_offset] is '+' or '-') ++_offset;
                while (_offset < source.Length && char.IsAsciiDigit(source[_offset])) ++_offset;
            }
            if (!double.TryParse(source[start.._offset], NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ||
                !double.IsFinite(number)) throw Error("需要有限数值");
            return number;
        }
        while (_offset < source.Length && (char.IsLetterOrDigit(source[_offset]) || source[_offset] == '_')) ++_offset;
        string name = source[start.._offset];
        if (propertyPaths && Identifier(name))
        {
            while (_offset < source.Length && source[_offset] == '.')
            {
                int segment = ++_offset;
                while (_offset < source.Length && (char.IsLetterOrDigit(source[_offset]) || source[_offset] == '_')) ++_offset;
                if (segment == _offset) throw Error("缺少属性名");
            }
            return lookup(source[start.._offset]);
        }
        return name switch
        {
            "true" => true, "false" => false,
            _ when Identifier(name) => lookup(name),
            _ => throw Error("变量名无效")
        };
    }

    private object Binary(string op, object left, object right, bool active)
    {
        if (left.GetType() != right.GetType()) throw Error($"{op} 两侧类型不一致");
        if (op == "==") return Equals(left, right);
        if (op == "!=") return !Equals(left, right);
        if (left is bool a && right is bool b)
        {
            if (op == "&&") return a && b;
            if (op == "||") return a || b;
        }
        if (left is string s && op == "+" && right is string t)
        {
            if (!active) return "";
            if (s.Length + t.Length > 256) throw Error("文本结果超过 256 字符");
            return s + t;
        }
        if (left is not double x || right is not double y) throw Error($"{op} 运算类型不符");
        if (op == "<") return x < y;
        if (op == ">") return x > y;
        if (op == "<=") return x <= y;
        if (op == ">=") return x >= y;
        if (!active && op is "+" or "-" or "*" or "/" or "%") return 0d;
        double result = op switch
        {
            "+" => x + y, "-" => x - y, "*" => x * y, "/" => x / y, "%" => x % y,
            _ => throw Error($"{op} 运算类型不符")
        };
        return double.IsFinite(result) ? result : throw Error("结果必须为有限数值");
    }
}

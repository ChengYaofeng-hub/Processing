using System.Text.Json;

namespace Processing.Core.Jobs;

internal static class JobJson
{
    public static T Read<T>(string text, string resource, Func<JobObject, T> read)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            return read(new JobValue(document.RootElement, resource, "$").Object());
        }
        catch (JsonException error)
        {
            throw new JobPackageException(resource, error.Path ?? "$",
                $"JSON 格式错误（第 {error.LineNumber + 1} 行，第 {error.BytePositionInLine + 1} 字节）。");
        }
    }
}

// 从取值开始携带文件名和字段位置，子资源中的错误也能定位到数组元素。
internal readonly record struct JobValue(JsonElement Element, string Resource, string Path)
{
    public JobPackageException Error(string reason) => new(Resource, Path, reason);

    public JobObject Object() => new(this);

    public JobValue[] Array()
    {
        if (Element.ValueKind != JsonValueKind.Array)
            throw Error("应为数组。");

        var items = new JobValue[Element.GetArrayLength()];
        var index = 0;
        foreach (var value in Element.EnumerateArray())
        {
            items[index] = new JobValue(value, Resource, $"{Path}[{index}]");
            index++;
        }
        return items;
    }

    public JobValue[] NonEmptyArray()
    {
        var items = Array();
        if (items.Length == 0)
            throw Error("数组至少需要一项。");
        return items;
    }

    public JobValue[] ArrayOfLength(int length)
    {
        var items = Array();
        if (items.Length != length)
            throw Error($"数组必须包含 {length} 项。");
        return items;
    }

    public string Text()
    {
        if (Element.ValueKind != JsonValueKind.String)
            throw Error("应为非空字符串。");

        string? text;
        try
        {
            text = Element.GetString();
        }
        catch (InvalidOperationException)
        {
            // JSON 解析器在实际读取字符串时才检查转义后的 Unicode 字符。
            throw Error("字符串包含无效的 Unicode 转义。");
        }

        return !string.IsNullOrWhiteSpace(text) ? text : throw Error("应为非空字符串。");
    }

    public string Identifier()
    {
        var text = Text();
        if (!IsIdentifier(text))
            throw Error("标识须以英文字母或数字开头，最多 64 字符，只允许英文字母、数字、点、下划线和连字符。");
        return text;
    }

    public static bool IsIdentifier(string text) => text.Length is > 0 and <= 64 && char.IsAsciiLetterOrDigit(text[0]) &&
        text.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.');

    public double Number()
    {
        if (Element.ValueKind != JsonValueKind.Number || !Element.TryGetDouble(out var number) || !double.IsFinite(number))
            throw Error("应为有限数值。");
        return number;
    }

    public double InRange(NumericRange range)
    {
        var number = Number();
        if (!range.Contains(number))
            throw Error(FormattableString.Invariant($"数值 {number} 超出范围 [{range.Min}, {range.Max}]。"));
        return number;
    }

    public int Integer(int min, int max)
    {
        if (Element.ValueKind != JsonValueKind.Number || !Element.TryGetInt32(out var number) || number < min || number > max)
            throw Error($"应为 {min} 到 {max} 之间的整数。");
        return number;
    }

    public bool Boolean() => Element.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => throw Error("应为布尔值 true 或 false。")
    };
}

internal sealed class JobObject
{
    private readonly Dictionary<string, JobValue> _fields = new(StringComparer.Ordinal);

    public JobObject(JobValue value)
    {
        Location = value;
        if (value.Element.ValueKind != JsonValueKind.Object)
            throw value.Error("应为对象。");

        foreach (var property in value.Element.EnumerateObject())
        {
            string name;
            try
            {
                name = property.Name;
            }
            catch (InvalidOperationException)
            {
                throw value.Error("对象的字段名包含无效的 Unicode 转义。");
            }

            var field = new JobValue(property.Value, value.Resource, $"{value.Path}.{name}");
            if (!_fields.TryAdd(name, field))
                throw field.Error("字段重复。");
        }
    }

    public JobValue Location { get; }
    public IEnumerable<KeyValuePair<string, JobValue>> Fields => _fields;

    public JobValue Required(string name) => _fields.TryGetValue(name, out var value)
        ? value
        : throw Error(name, "缺少必填字段。");

    public JobValue? Optional(string name) => _fields.TryGetValue(name, out var value) ? value : null;

    public JobPackageException Error(string field, string reason) => new(Location.Resource, $"{Location.Path}.{field}", reason);

    public void Only(params string[] allowed)
    {
        foreach (var (name, value) in _fields)
        {
            if (!allowed.Contains(name, StringComparer.Ordinal))
                throw value.Error("此处不支持该字段。");
        }
    }
}

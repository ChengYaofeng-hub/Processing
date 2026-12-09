using System.Globalization;

namespace Processing.Core.Jobs;

internal static class MillProgramReader
{
    private static readonly string[] ActiveCommentPrefixes =
    [
        "MSG,", "DEBUG,", "PRINT,", "ABORT,", "LOG,", "LOGOPEN,", "LOGAPPEND,", "LOGCLOSE",
        "PROBEOPEN", "PROBECLOSE", "PY,", "PYRUN,", "PYRELOAD", "AXIS,", "PREVIEW,"
    ];

    public static MillProgram Read(string text, string resource, JobValidationProfile profile)
    {
        using var reader = new StringReader(text);
        var moves = new List<MillMove>();
        var lineNumber = 0;
        var hasPreamble = false;
        var hasFeedMove = false;
        var hasEnd = false;

        while (reader.ReadLine() is { } line)
        {
            lineNumber++;
            var words = ReadWords(line, resource, lineNumber);
            if (words.Count == 0)
                continue;

            if (hasEnd)
                throw Error(resource, lineNumber, "M2 后只允许空行和普通注释。");

            if (!hasPreamble)
            {
                if (words.Count != 4 || words.Any(word => word.Letter != 'G') ||
                    !words.Select(word => word.Value).ToHashSet().SetEquals([21d, 90d, 54d, 94d]))
                {
                    throw Error(resource, lineNumber, "首个有效行必须仅包含 G21、G90、G54、G94，每项各一次。");
                }

                hasPreamble = true;
                continue;
            }

            if (words[0] is ('M', 2))
            {
                if (words.Count != 1)
                    throw Error(resource, lineNumber, "M2 必须独占一行。");
                if (moves.Count == 0)
                    throw Error(resource, lineNumber, "M2 前至少需要一个运动段。");
                if (!hasFeedMove)
                    throw Error(resource, lineNumber, "M2 前至少需要一个 G1 进给段。");

                hasEnd = true;
                continue;
            }

            var move = ReadMove(words, resource, lineNumber, profile, moves.Count == 0);
            moves.Add(move);
            hasFeedMove |= !move.Rapid;
        }

        if (!hasPreamble)
            throw Error(resource, Math.Max(1, lineNumber), "文件缺少 G21、G90、G54、G94 初始化行。");
        if (!hasEnd)
            throw Error(resource, lineNumber + 1, "文件结束前缺少独占一行的 M2。");

        return new MillProgram(resource, moves.AsReadOnly());
    }

    private static MillMove ReadMove(
        List<Word> words, string resource, int lineNumber, JobValidationProfile profile, bool isFirst)
    {
        var parameters = new Dictionary<char, double>();
        foreach (var word in words)
        {
            if (word.Letter is not ('G' or 'X' or 'Y' or 'Z' or 'F'))
                throw Error(resource, lineNumber, $"运动行不允许使用 {word.Letter} 字。");
            if (!parameters.TryAdd(word.Letter, word.Value))
                throw Error(resource, lineNumber, $"同一运动行不能重复使用 {word.Letter} 字。");
        }

        if (!parameters.TryGetValue('G', out var code) || code is not (0 or 1))
            throw Error(resource, lineNumber, "每个运动行必须显式指定 G0 或 G1。");

        var x = ReadAxis(parameters, 'X', profile.WorkX, resource, lineNumber);
        var y = ReadAxis(parameters, 'Y', profile.WorkY, resource, lineNumber);
        var z = ReadAxis(parameters, 'Z', profile.WorkZ, resource, lineNumber);
        if (isFirst && (x is null || y is null || z is null))
            throw Error(resource, lineNumber, "首个运动段必须显式给出 X、Y、Z 三轴坐标。");
        if (x is null && y is null && z is null)
            throw Error(resource, lineNumber, "运动行至少需要一个 X、Y 或 Z 坐标。");

        var rapid = code == 0;
        var hasFeed = parameters.TryGetValue('F', out var feed);
        if (rapid && hasFeed)
            throw Error(resource, lineNumber, "G0 快移行不能指定 F。");
        if (!rapid && (!hasFeed || feed <= 0 || feed > profile.MaxFeedMmPerMinute))
            throw Error(resource, lineNumber, "每个 G1 行必须指定大于零且不超过校验配置上限的 F（mm/min）。");

        // 省略的坐标保留为 null，由模拟器按前一段终点解释。
        return new MillMove(lineNumber, rapid, x, y, z, hasFeed ? feed : null);
    }

    private static double? ReadAxis(
        Dictionary<char, double> parameters, char axis, NumericRange limits, string resource, int lineNumber)
    {
        if (!parameters.TryGetValue(axis, out var value))
            return null;
        if (!limits.Contains(value))
            throw Error(resource, lineNumber, $"{axis} 坐标超出校验配置中的 G54 工作范围。");

        return value;
    }

    private static List<Word> ReadWords(string line, string resource, int lineNumber)
    {
        if (line.Any(character => char.IsControl(character) && character != '\t'))
            throw Error(resource, lineNumber, "行内包含非法控制字符。");

        var words = new List<Word>();
        var offset = 0;
        while (offset < line.Length)
        {
            SkipHorizontalSpace(line, ref offset);
            if (offset == line.Length)
                break;

            var character = line[offset++];
            if (character == ';')
            {
                CheckComment(line.AsSpan(offset), resource, lineNumber);
                break;
            }
            if (character == '(')
            {
                var end = line.IndexOf(')', offset);
                if (end < 0 || line.AsSpan(offset, end - offset).Contains('('))
                    throw Error(resource, lineNumber, "圆括号注释必须同行闭合且不得嵌套。");

                CheckComment(line.AsSpan(offset, end - offset), resource, lineNumber);
                offset = end + 1;
                continue;
            }
            if (!char.IsAsciiLetter(character))
                throw Error(resource, lineNumber, $"第 {offset} 列需要以英文字母开头的指令字。");

            var letter = char.ToUpperInvariant(character);
            SkipHorizontalSpace(line, ref offset);
            var valueStart = offset;
            if (offset < line.Length && line[offset] is '+' or '-')
                offset++;
            while (offset < line.Length && (char.IsAsciiDigit(line[offset]) || line[offset] == '.'))
                offset++;

            var literal = line.AsSpan(valueStart, offset - valueStart);
            if (letter is 'G' or 'M')
            {
                if (!int.TryParse(literal, NumberStyles.None, CultureInfo.InvariantCulture, out var code))
                    throw Error(resource, lineNumber, $"{letter} 指令需要无符号十进制整数。");

                words.Add(new Word(letter, code));
                continue;
            }

            const NumberStyles coordinateStyle = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
            if (!double.TryParse(literal, coordinateStyle, CultureInfo.InvariantCulture, out var value) ||
                !double.IsFinite(value))
            {
                throw Error(resource, lineNumber, $"{letter} 字需要有限的十进制数。");
            }

            words.Add(new Word(letter, value));
        }

        return words;
    }

    private static void SkipHorizontalSpace(string line, ref int offset)
    {
        while (offset < line.Length && line[offset] is ' ' or '\t')
            offset++;
    }

    private static void CheckComment(ReadOnlySpan<char> comment, string resource, int lineNumber)
    {
        // LinuxCNC 的活动注释可能输出信息、操作文件或调用脚本。
        var compact = string.Concat(comment.ToString().Where(character => !char.IsWhiteSpace(character)));
        if (ActiveCommentPrefixes.Any(prefix => compact.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            throw Error(resource, lineNumber, "铣削文件只允许普通注释，不能包含 LinuxCNC 活动注释。");
    }

    private static JobPackageException Error(string resource, int lineNumber, string message) =>
        new(resource, $"line[{lineNumber}]", message);

    private readonly record struct Word(char Letter, double Value);
}

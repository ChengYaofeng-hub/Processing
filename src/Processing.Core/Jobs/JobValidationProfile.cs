namespace Processing.Core.Jobs;

internal readonly record struct NumericRange(double Min, double Max)
{
    public bool Contains(double number) => double.IsFinite(number) && number >= Min && number <= Max;
}

internal sealed record JobValidationProfile(string Id, NumericRange WorkX, NumericRange WorkY, NumericRange WorkZ,
    NumericRange LaserX, NumericRange LaserY, HashSet<string> StockIds, Dictionary<string, int> Pens, HashSet<string> ToolIds,
    double MaxFeedMmPerMinute, double MaxSpindleRpm)
{
    public static JobValidationProfile Load(string path) =>
        JobJson.Read(JobFiles.ReadProfileFile(path), Path.GetFileName(path), Read);

    private static JobValidationProfile Read(JobObject value)
    {
        value.Only("machine_profile_id", "work_bounds_mm", "laser_field_mm", "stock_ids", "pens", "tool_ids",
            "max_feed_mm_per_min", "max_spindle_rpm");

        var work = value.Required("work_bounds_mm").Object();
        work.Only("x", "y", "z");
        var laser = value.Required("laser_field_mm").Object();
        laser.Only("x", "y");
        var pens = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (name, field) in value.Required("pens").Object().Fields)
        {
            if (!JobValue.IsIdentifier(name))
                throw field.Error("笔配置名称必须使用有效标识。");
            pens.Add(name, field.Integer(0, 255));
        }

        return new(value.Required("machine_profile_id").Identifier(), ReadRange(work.Required("x")),
            ReadRange(work.Required("y")), ReadRange(work.Required("z")),
            ReadRange(laser.Required("x")), ReadRange(laser.Required("y")),
            ReadIds(value.Required("stock_ids")), pens, ReadIds(value.Required("tool_ids")),
            Positive(value.Required("max_feed_mm_per_min")), Positive(value.Required("max_spindle_rpm")));
    }

    private static NumericRange ReadRange(JobValue field)
    {
        var pair = field.ArrayOfLength(2);
        var min = pair[0].Number();
        var max = pair[1].Number();
        if (min >= max)
            throw field.Error("范围必须按下限、上限排列，且下限小于上限。");
        return new(min, max);
    }

    private static HashSet<string> ReadIds(JobValue field)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in field.Array())
        {
            if (!ids.Add(item.Identifier()))
                throw item.Error("标识重复。");
        }
        return ids;
    }

    private static double Positive(JobValue field)
    {
        var number = field.Number();
        if (number <= 0)
            throw field.Error("应为大于零的数值。");
        return number;
    }
}

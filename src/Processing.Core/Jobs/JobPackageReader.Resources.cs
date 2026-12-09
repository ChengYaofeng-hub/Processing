namespace Processing.Core.Jobs;

internal sealed partial class PackageImport
{
    // 保留旧包的动作序列校验。新包以运动类型表达工序，执行侧再拆解动作。
    private static readonly string[] LegacyFirstWindowActions =
    [
        "lift_to_safe_z", "move_xy_to_stock", "lower_to_pick_z",
        "vacuum_on", "wait_for_pick", "lift_to_safe_z",
        "move_xy_to_window", "set_press_work_position", "lower_to_press_z"
    ];

    private static readonly string[] LegacyLaterWindowActions =
    [
        "lift_to_safe_z", "move_xy_to_window", "lower_to_press_z"
    ];

    private ProcessSheetOperation ReadSheet(string id, JobValue reference) => ReadJsonResource(reference, (path, value) =>
    {
        value.Only("sheet_id", "stock_id", "windows");
        var sheet = value.Required("sheet_id").Identifier();
        var stock = ReadKnownId(value.Required("stock_id"), _profile.StockIds, "料堆");
        var windows = new List<SheetWindow>();
        var windowIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in value.Required("windows").NonEmptyArray())
        {
            var window = field.Object();
            window.Only("window_id", "press_xy_mm", "motion", "tack");
            var windowId = window.Required("window_id").Identifier();
            if (!windowIds.Add(windowId))
                throw window.Error("window_id", "窗口标识在同一片内重复。");

            var press = ReadPointXY(window.Required("press_xy_mm"), _profile.WorkX, _profile.WorkY);
            var motion = ReadMotion(window.Required("motion").Object(), sheet, stock, windowId, press, windows.Count == 0);
            var tack = ReadTack(window.Required("tack").Object(), sheet, windowId);
            windows.Add(new(windowId, press, motion, tack));
        }

        return new ProcessSheetOperation(id, path, sheet, stock, windows.AsReadOnly());
    });

    private WindowMotionStep ReadMotion(JobObject value, string sheet, string stock, string window, Point2 press, bool first)
    {
        AllowStepFields(value, "steps");
        var id = ReadOperationId(value.Required("operation_id"));
        var kind = first ? WindowMotionKind.PickPlacePress : WindowMotionKind.RepositionPress;
        RequireText(value.Required("type"), first ? "pick_place_press" : "reposition_press");
        if (value.Optional("steps") is { } legacySteps)
            CheckLegacyMotionSteps(legacySteps, first ? LegacyFirstWindowActions : LegacyLaterWindowActions);

        return new(id, ReadSettings(value), sheet, stock, window, press, kind);
    }

    private static void CheckLegacyMotionSteps(JobValue field, string[] expected)
    {
        var steps = field.Array();
        for (var index = 0; index < Math.Min(expected.Length, steps.Length); index++)
            RequireText(steps[index], expected[index]);
        if (steps.Length < expected.Length)
            throw field.Error($"缺少动作“{expected[steps.Length]}”。");
        if (steps.Length > expected.Length)
            throw steps[expected.Length].Error("运动段包含多余动作。");
    }

    private TackStep ReadTack(JobObject value, string sheet, string window)
    {
        value.Only("operation_id", "pen_ref", "points_xy_mm", "timeout_ms", "expected_feedback");
        var id = ReadOperationId(value.Required("operation_id"));
        var pen = ReadPen(value.Required("pen_ref"));
        var points = ReadLaserPoints(value.Required("points_xy_mm"), minimumCount: 1);
        return new(id, ReadSettings(value, ProcessTimeout), sheet, window, pen, points);
    }

    private ScanStep ReadScan(string id, OperationSettings settings, JobValue reference) => ReadJsonResource(reference, (path, value) =>
    {
        value.Only("paths");
        var segments = new List<ScanPath>();
        var paths = value.Required("paths");
        foreach (var field in paths.NonEmptyArray())
        {
            var segment = field.Object();
            segment.Only("laser_on", "pen_ref", "points_xy_mm");
            var laserOn = segment.Required("laser_on").Boolean();
            LaserPen? pen = null;
            if (laserOn)
                pen = ReadPen(segment.Required("pen_ref"));
            else if (segment.Optional("pen_ref") is { } penField)
                throw penField.Error("关光段不能指定 pen_ref。");

            var points = ReadLaserPoints(segment.Required("points_xy_mm"), minimumCount: 2);
            segments.Add(new(laserOn, pen, points));
        }
        if (!segments.Any(segment => segment.LaserOn))
            throw paths.Error("扫描资源至少需要一条开光路径。");

        return new ScanStep(id, settings, path, segments.AsReadOnly());
    });

    private T ReadJsonResource<T>(JobValue reference, Func<string, JobObject, T> read)
    {
        var path = reference.Text();
        var text = JobFiles.ReadPackageFile(_root, path, ".json", reference.Resource, reference.Path);
        return JobJson.Read(text, path, value => read(path, value));
    }

    private IReadOnlyList<Point2> ReadLaserPoints(JobValue field, int minimumCount)
    {
        var values = field.Array();
        if (values.Length < minimumCount)
            throw field.Error($"至少需要 {minimumCount} 个激光坐标点。");

        // 预处理已确定设备坐标及路径，上位机用激光设备的范围核对每个点。
        var points = values.Select(point => ReadPointXY(point, _profile.LaserX, _profile.LaserY)).ToArray();
        return Array.AsReadOnly(points);
    }

    private static Point2 ReadPointXY(JobValue field, NumericRange xRange, NumericRange yRange)
    {
        var point = field.ArrayOfLength(2);
        return new(point[0].InRange(xRange), point[1].InRange(yRange));
    }

    private LaserPen ReadPen(JobValue field)
    {
        var reference = field.Identifier();
        if (!_profile.Pens.TryGetValue(reference, out var number))
            throw field.Error($"未知的笔配置“{reference}”。");
        return new(reference, number);
    }
}

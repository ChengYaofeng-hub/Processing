namespace Processing.Core.Jobs;

public static class JobPackageReader
{
    // 机器配置由调用方指定，包内只引用其标识。
    public static JobPackage Load(string packageDirectory, string profileFile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(profileFile);
        var profile = JobValidationProfile.Load(profileFile);
        return new PackageImport(packageDirectory, profile).Load();
    }
}

internal sealed partial class PackageImport
{
    private const int DefaultTimeout = 30_000;
    private const int ProcessTimeout = 120_000;
    private const int MaxTimeout = 3_600_000;

    private static readonly HashSet<string> FeedbackSignals = new(StringComparer.Ordinal)
    {
        "laser_done", "spindle_fault", "spindle_running", "spindle_at_speed", "z_axis_fault",
        "axes_stationary", "press_confirmed", "laser_sdk_completed"
    };

    private static readonly HashSet<string> OutputSignals = new(StringComparer.Ordinal)
    {
        "vacuum", "positive_pressure_1", "positive_pressure_2", "positive_pressure_3"
    };

    private readonly Dictionary<string, string> _operationLocations = new(StringComparer.Ordinal);
    private readonly string _root;
    private readonly JobValidationProfile _profile;

    public PackageImport(string root, JobValidationProfile profile)
    {
        _root = root;
        _profile = profile;
    }

    public JobPackage Load()
    {
        const string manifest = "manifest.json";
        var text = JobFiles.ReadPackageFile(_root, manifest, ".json", manifest, "$");
        return JobJson.Read(text, manifest, ReadManifest);
    }

    private JobPackage ReadManifest(JobObject value)
    {
        value.Only("format_version", "units", "part_frame", "machine_profile_id", "job_id", "layers");
        var version = RequireText(value.Required("format_version"), "0.4");
        var units = RequireText(value.Required("units"), "mm");
        var frame = RequireText(value.Required("part_frame"), "G54");
        var profileId = value.Required("machine_profile_id").Identifier();
        if (profileId != _profile.Id)
            throw value.Error("machine_profile_id", $"与指定机器配置的标识“{_profile.Id}”不一致。");

        var jobId = value.Optional("job_id")?.Identifier();
        var layers = new List<JobLayer>();
        var previousIndex = -1;
        foreach (var field in value.Required("layers").NonEmptyArray())
        {
            var layer = field.Object();
            layer.Only("index", "layer_surface_z_mm", "operations");
            var index = layer.Required("index").Integer(0, int.MaxValue);
            if (index <= previousIndex)
                throw layer.Error("index", "层号必须严格递增。");

            layers.Add(ReadLayer(layer, index));
            previousIndex = index;
        }

        return new(version, units, frame, profileId, jobId, layers.AsReadOnly()) { MaxSpindleRpm = _profile.MaxSpindleRpm };
    }

    private JobLayer ReadLayer(JobObject layer, int index)
    {
        var z = layer.Required("layer_surface_z_mm").InRange(_profile.WorkZ);
        var values = layer.Required("operations").NonEmptyArray();
        var operations = new List<JobOperation>();
        var steps = new List<JobStep>();
        var sheetIds = new HashSet<string>(StringComparer.Ordinal);
        for (var operationIndex = 0; operationIndex < values.Length; operationIndex++)
        {
            var operation = ReadOperation(values[operationIndex].Object());
            operations.Add(operation);
            if (operation is ProcessSheetOperation sheet)
            {
                if (!sheetIds.Add(sheet.SheetId))
                    throw new JobPackageException(sheet.Resource, "$.sheet_id", "片材标识在同一层内重复。");

                // 每个窗口的点阵紧跟本窗口运动，模型中无需再通过 ID 猜测配对关系。
                foreach (var window in sheet.Windows)
                {
                    steps.Add(window.Motion);
                    steps.Add(window.Tack);
                }
            }
            else if (operation is JobStep step)
            {
                steps.Add(step);
            }
        }

        CheckLayerOrder(operations, values, layer.Required("operations"));
        return new(index, z, operations.AsReadOnly(), steps.AsReadOnly());
    }

    private static void CheckLayerOrder(IReadOnlyList<JobOperation> operations, JobValue[] values, JobValue list)
    {
        var production = operations.Select((operation, index) => (Operation: operation, Field: values[index]))
            .Where(entry => entry.Operation is ProcessSheetOperation or RetractPressStep or ScanStep or SlideUpStep or MillStep)
            .ToArray();

        // 单独扫描及通用步骤可以组成静止轴样包。含其它生产动作的层必须具有完整的层加工顺序。
        if (production.All(entry => entry.Operation is ScanStep))
            return;

        var position = production.TakeWhile(entry => entry.Operation is ProcessSheetOperation).Count();
        if (position == 0)
            throw production[0].Field.Error("生产层必须先执行至少一个 process_sheet。");

        (Type Type, string Name)[] tail =
        [
            (typeof(RetractPressStep), "retract_press"), (typeof(ScanStep), "scan"),
            (typeof(SlideUpStep), "slide_up"), (typeof(MillStep), "mill")
        ];
        foreach (var (type, name) in tail)
        {
            if (position == production.Length)
                throw list.Error($"生产层缺少 {name} 工序。");
            if (production[position].Operation.GetType() != type)
                throw production[position].Field.Error($"生产层此处应为 {name} 工序。");
            position++;
        }
        if (position < production.Length)
            throw production[position].Field.Error("铣削之后不能继续添加生产工序。");
    }

    private JobOperation ReadOperation(JobObject value)
    {
        var type = value.Required("type").Text();
        var id = ReadOperationId(value.Required("operation_id"));
        switch (type)
        {
            case "process_sheet":
                value.Only("type", "operation_id", "sheet");
                return ReadSheet(id, value.Required("sheet"));
            case "retract_press":
                AllowStepFields(value, "direction");
                return new RetractPressStep(id, ReadSettings(value), RequireText(value.Required("direction"), "Y+"));
            case "scan":
                AllowStepFields(value, "paths");
                return ReadScan(id, ReadSettings(value, ProcessTimeout), value.Required("paths"));
            case "slide_up":
                AllowStepFields(value);
                return new SlideUpStep(id, ReadSettings(value));
            case "mill":
                AllowStepFields(value, "program", "tool_id");
                var tool = ReadKnownId(value.Required("tool_id"), _profile.ToolIds, "刀具");
                var program = value.Required("program");
                var programPath = program.Text();
                var text = JobFiles.ReadPackageFile(_root, programPath, ".ngc", program.Resource, program.Path);
                return new MillStep(id, ReadSettings(value, ProcessTimeout), tool, MillProgramReader.Read(text, programPath, _profile));
            case "set_output":
                AllowStepFields(value, "signal", "value");
                return new SetOutputStep(id, ReadSettings(value), ReadKnownId(value.Required("signal"), OutputSignals, "输出信号"),
                    value.Required("value").Boolean());
            case "wait":
                AllowStepFields(value, "duration_ms");
                var settings = ReadSettings(value);
                var duration = value.Optional("duration_ms")?.Integer(1, settings.TimeoutMs);
                if (duration is null && settings.ExpectedFeedback.Count == 0)
                    throw value.Error("duration_ms", "等待必须给出时长或至少一项期望反馈。");
                return new WaitStep(id, settings, duration);
            case "spindle":
                AllowStepFields(value, "action", "rpm");
                return ReadSpindle(id, value);
            case "confirm":
                AllowStepFields(value, "prompt");
                return new ConfirmStep(id, ReadSettings(value), value.Required("prompt").Text());
            case "move":
                AllowStepFields(value, "target_xyz_mm");
                var axes = value.Required("target_xyz_mm").ArrayOfLength(3);
                return new MoveStep(id, ReadSettings(value), new Point3(axes[0].InRange(_profile.WorkX),
                    axes[1].InRange(_profile.WorkY), axes[2].InRange(_profile.WorkZ)));
            default:
                throw value.Error("type", $"未知的操作类型“{type}”。");
        }
    }

    private SpindleStep ReadSpindle(string id, JobObject value)
    {
        var field = value.Required("action");
        var action = field.Text() switch
        {
            "start" => SpindleAction.Start,
            "stop" => SpindleAction.Stop,
            "reset" => SpindleAction.Reset,
            _ => throw field.Error("主轴动作应为 start、stop 或 reset。")
        };
        double? rpm = null;
        if (action == SpindleAction.Start)
        {
            var speed = value.Required("rpm");
            rpm = speed.Number();
            if (rpm <= 0 || rpm > _profile.MaxSpindleRpm)
                throw speed.Error(FormattableString.Invariant($"转速须大于 0 且不超过 {_profile.MaxSpindleRpm} rpm。"));
        }
        else if (value.Optional("rpm") is { } speed)
        {
            throw speed.Error("仅主轴启动动作可指定转速。");
        }

        return new(id, ReadSettings(value), action, rpm);
    }

    private string ReadOperationId(JobValue field)
    {
        var id = field.Identifier();
        var location = $"{field.Resource} {field.Path}";
        if (!_operationLocations.TryAdd(id, location))
            throw field.Error($"操作 ID“{id}”重复，首次出现在 {_operationLocations[id]}。");
        return id;
    }

    private static void AllowStepFields(JobObject value, params string[] fields) =>
        value.Only(["type", "operation_id", "timeout_ms", "expected_feedback", .. fields]);

    private static OperationSettings ReadSettings(JobObject value, int defaultTimeout = DefaultTimeout)
    {
        var timeout = value.Optional("timeout_ms")?.Integer(1, MaxTimeout) ?? defaultTimeout;
        var conditions = new List<FeedbackCondition>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in value.Optional("expected_feedback")?.Array() ?? [])
        {
            var condition = field.Object();
            condition.Only("signal", "equals");
            var signalField = condition.Required("signal");
            var signal = ReadKnownId(signalField, FeedbackSignals, "反馈信号");
            if (!used.Add(signal))
                throw signalField.Error("同一步骤内的反馈信号重复。");
            conditions.Add(new(signal, condition.Required("equals").Boolean()));
        }

        return new(timeout, conditions.AsReadOnly());
    }

    private static string RequireText(JobValue field, string expected) => field.Text() == expected
        ? expected
        : throw field.Error($"应为“{expected}”。");

    private static string ReadKnownId(JobValue field, HashSet<string> known, string type)
    {
        var id = field.Identifier();
        if (!known.Contains(id))
            throw field.Error($"未知的{type}“{id}”。");
        return id;
    }
}

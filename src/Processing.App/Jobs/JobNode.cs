using System.Globalization;
using Processing.Core.Jobs;

namespace Processing.App.Jobs;

internal sealed record JobNode(string Title, string Detail, JobLayer Layer, JobStep? Step, IReadOnlyList<JobNode> Children)
{
    public static JobNode[] FromPackage(JobPackage package) => package.Layers.Select(layer => new JobNode(
        $"第 {layer.Index} 层", FormattableString.Invariant($"层表面 Z {layer.LayerSurfaceZMm:G} mm，{layer.Steps.Count} 个工序。"),
        layer, null, layer.Operations.Select(operation => FromOperation(layer, operation)).ToArray())).ToArray();

    private static JobNode FromOperation(JobLayer layer, JobOperation operation)
    {
        if (operation is ProcessSheetOperation sheet)
            return new($"片材 {sheet.SheetId}", $"料堆 {sheet.StockId}，{sheet.Windows.Count} 个窗口。", layer, null,
                sheet.Windows.Select(window => new JobNode($"窗口 {window.WindowId}",
                    $"G54 压紧 XY {Format(window.PressXY)} mm。", layer, null, [ForStep(layer, window.Motion), ForStep(layer, window.Tack)])).ToArray());
        return ForStep(layer, (JobStep)operation);
    }

    private static JobNode ForStep(JobLayer layer, JobStep step)
    {
        var (title, description) = step switch
        {
            WindowMotionStep motion => (motion.Kind == WindowMotionKind.PickPlacePress ? "上料并首次压紧" : "换窗并压紧",
                $"G54 压紧 XY {Format(motion.PressXY)} mm，料堆 {motion.StockId}。"),
            TackStep tack => ("点阵", $"{tack.Points.Count} 个激光点，笔 {tack.Pen.Reference} #{tack.Pen.Number}。"),
            RetractPressStep retract => ("压盘避让", $"方向 {retract.Direction}。"),
            ScanStep scan => ("整层扫描", $"{scan.Paths.Count} 条路径，{scan.Paths.Count(path => path.LaserOn)} 条开光。资源 {scan.Resource}"),
            SlideUpStep => ("抬升滑台", "等待滑台到位。"),
            MillStep mill => ("铣削", $"刀具 {mill.ToolId}，{mill.Program.Moves.Count} 条移动。资源 {mill.Program.Resource}"),
            SetOutputStep output => ("设置输出", $"{output.Signal} = {output.Value}"),
            WaitStep wait => ("等待", wait.DurationMs is { } duration ? $"至少等待 {duration} ms。" : "等待所需反馈。"),
            SpindleStep spindle => ("主轴", FormattableString.Invariant($"{spindle.Action} {spindle.Rpm:G} rpm")),
            ConfirmStep confirm => ("人工确认", confirm.Prompt),
            MoveStep move => ("G54 移动", FormattableString.Invariant($"X {move.Target.X:G}  Y {move.Target.Y:G}  Z {move.Target.Z:G} mm")),
            _ => (step.OperationId, string.Empty)
        };
        var feedback = string.Join("、", step.Settings.ExpectedFeedback.Select(item => $"{item.Signal}={item.EqualsValue}"));
        var detail = $"{step.OperationId}\n{description}\n超时 {step.Settings.TimeoutMs} ms";
        if (feedback.Length > 0)
            detail += $"，所需反馈 {feedback}";
        return new(title, detail, layer, step, []);
    }

    private static string Format(Point2 point) => string.Create(CultureInfo.InvariantCulture, $"({point.X:G}, {point.Y:G})");
}

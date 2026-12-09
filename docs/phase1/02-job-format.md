# 任务 02 · 加工包格式与校验

加工包以目录交付，根目录固定包含 `manifest.json`。清单引用片材、扫描和铣削文件。校验时另外传入机器配置 JSON，其设备工作范围、料堆、笔和刀具用于检查加工包。目录示例和运行命令见[示例加工包](../../examples/jobs/README.md)。

0.4 版区分 CNC 工件坐标和激光软件坐标。`press_xy_mm`、机械运动及铣削使用 G54 毫米坐标，点阵和扫描的 `points_xy_mm` 使用激光软件直接接收的毫米坐标。预处理依据实测通光条件决定压紧目标及轨迹。上位机使用各设备对应的工作范围，并保留所有输入坐标和路径顺序。0.3 版包的激光点原以 G54 表示，迁移时由预处理按 0.4 版重新导出设备坐标。

## 读取方式

在解决方案根目录完成构建后运行校验。

```powershell
dotnet run --project src/Processing.Simulator --no-build -- validate-job <包目录> <机器配置.json>
```

C# 调用 `Processing.Core.Jobs.JobPackageReader.Load(string packageDirectory, string profileFile)`。成功时返回 `JobPackage`，按清单顺序保存层和分组，并在各层的 `Steps` 中按窗口展开运动段和点阵段。窗口运动段通过 `WindowMotionStep.Kind` 表达类型，具体动作由任务 03 拆解。校验在第一个错误处停止，抛出 `JobPackageException`。

| 异常属性 | 含义 |
| --- | --- |
| `Resource` | 出错的资源，或包含错误引用的文件。 |
| `Field` | 字段路径或铣削文件行号。`$` 表示 JSON 根，JSON 数组索引从 0 开始，铣削文件的行号从 1 开始。 |
| `Reason` | 错误原因。 |

本任务验证包结构、设备工作范围和受限 G 代码。任务 03 使用校验后的步骤模拟执行。设备间联动、现场参数和实机放行由后续任务验证。

## 文件与清单

文件使用 UTF-8，允许 UTF-8 BOM。每个文件最大 32 MiB。JSON 按下表的字段和类型严格校验，字段名区分大小写，未知字段和重复属性均报错。资源路径以包根为起点，使用 `/` 分隔。包内文件必须可读，包根和资源路径各段须为普通目录或文件。绝对路径、空路径段、`.`、`..`、Windows 保留设备名、符号链接和重解析点均报错。片材与扫描资源使用 `.json`，铣削资源使用 `.ngc`。

标识区分大小写，长度 1–64 字符。首字符为 ASCII 字母或数字，后续字符还可使用 `.`、`_`、`-`。

| 所在对象 | 字段 | 约束 |
| --- | --- | --- |
| 根 | `format_version` | 字符串，固定为 `"0.4"`。 |
| 根 | `units` | 字符串，固定为 `"mm"`。 |
| 根 | `part_frame` | 字符串，固定为 `"G54"`，用于 CNC 工件坐标。 |
| 根 | `machine_profile_id` | 标识，必须与独立机器配置一致。 |
| 根 | `job_id` | 可选作业标识。省略时模型保留空值，任务 03 在运行会话中另行生成运行标识。 |
| 根 | `layers` | 非空数组，按给定顺序读取。 |
| 层 | `index` | 非负整数，按层严格递增。 |
| 层 | `layer_surface_z_mm` | 本层材料放好后的工件名义上表面高度，以 G54 毫米表示，须在机器配置的 Z 工作范围内。 |
| 层 | `operations` | 非空数组，按写入顺序读取和展开。 |
| 操作 | `type`、`operation_id` | 操作类型和操作标识。全包 `operation_id` 唯一，涵盖层操作、`process_sheet` 分组，以及片材窗口内的 `motion` 和 `tack`。 |

## 层操作与顺序

生产层去掉通用步骤后，顺序必须为一个或多个 `process_sheet`，随后依次是 `retract_press`、`scan`、`slide_up`、`mill`。静止轴测试包可单独安排 `scan`，并可组合输出、等待、主轴和人工确认。只含通用步骤的层也可用于独立验证。出现除 `scan` 外的任一生产操作时，须提交完整生产顺序。

| 类型 | 专有字段 |
| --- | --- |
| `process_sheet` | `sheet` 指向片材 JSON。该项是窗口分组，按窗口顺序展开为 `W1.motion`、`W1.tack`、`W2.motion`、`W2.tack`，依此类推。 |
| `retract_press` | `direction` 固定为 `"Y+"`。压盘在整层点阵完成后沿 Y 正方向移到扫描避让位，目标位置从可调机器配置取得。 |
| `scan` | `paths` 指向扫描 JSON。 |
| `slide_up` | 只有操作类型、标识和可选的通用执行字段。 |
| `mill` | `program` 指向 `.ngc` 文件，`tool_id` 引用配置中登记的刀具。 |
| `set_output` | `signal` 为 `vacuum`、`positive_pressure_1`、`positive_pressure_2` 或 `positive_pressure_3`，`value` 为布尔值。 |
| `wait` | `duration_ms` 可选，出现时为正整数且不得超过该步骤的超时。省略时须提供至少一项反馈条件。同时给出时长和反馈时，任务 03 须等待指定时长，且在本步骤的超时前确认全部反馈。 |
| `spindle` | `action` 为 `start`、`stop` 或 `reset`。启动须提供大于零且在机器转速上限内的 `rpm`，停止和复位须省略 `rpm`。 |
| `confirm` | `prompt` 为非空的人工确认提示。 |
| `move` | `target_xyz_mm` 为三个数值组成的 `[X,Y,Z]`，须处于 G54 工作范围内。 |

`set_output`、`wait`、`spindle`、`confirm` 和 `move` 是通用步骤。包内信号使用语义名，物理端子和 HAL 映射由机器端配置。

| 通用执行字段 | 约束 |
| --- | --- |
| `timeout_ms` | 可选，整数范围 1–3600000。点阵 `tack`、`scan` 和 `mill` 的默认值为 120000 ms，其余可执行步骤默认 30000 ms。 |
| `expected_feedback` | 可选数组，每项含 `signal` 和布尔值 `equals`。同一步内反馈信号不得重复。省略或为空数组表示本步骤没有附加反馈断言，任务 03 仍需检查机床前置联锁。 |

层内可执行步骤与窗口的 `motion`、`tack` 均可使用通用执行字段。反馈信号允许 `laser_done`、`spindle_fault`、`spindle_running`、`spindle_at_speed`、`z_axis_fault`、`axes_stationary`、`press_confirmed`、`laser_sdk_completed`。

草案样包中的 `mill` 保留刀具引用和程序路径。主轴目标转速可由 `slide_up` 与 `mill` 之间的 `spindle` 启动步骤给出。沿用草案样包时，任务 03 从模拟工艺配置取得目标转速，并验证到速反馈。铣削程序的 `F` 表示刀具进给速度。

## 片材与点阵

| 所在对象 | 字段 | 约束 |
| --- | --- | --- |
| 片材 | `sheet_id` | 片材标识，在所属层内唯一。 |
| 片材 | `stock_id` | 引用机器配置中登记的料堆。 |
| 片材 | `windows` | 非空数组，顺序即加工顺序。 |
| 窗口 | `window_id` | 窗口标识，在所属片材内唯一。 |
| 窗口 | `press_xy_mm` | 压盘基准点的 G54 目标 XY，写为 `[X,Y]`，须处于工作范围。 |
| 窗口 | `motion` | 包含 `operation_id` 和 `type`，可加通用执行字段。首窗使用 `pick_place_press`，后续窗口使用 `reposition_press`。新包省略 `steps`。 |
| 窗口 | `tack` | 包含 `operation_id`、`pen_ref` 和 `points_xy_mm`，可加通用执行字段。笔须在配置中登记。点阵至少含一个激光设备坐标点，按文件中的顺序保留。 |

点阵中每个 `[X,Y]` 直接按 `laser_field_mm` 校验，压紧位置独立按 CNC 工作范围校验。`TackStep.Points` 保存预处理输出的原始激光 XY。预处理负责通过实测通光区域和工艺约束成组选择这些点。片材资源见[两窗示例](../../examples/jobs/valid-multi-window/layers/0000/sheet-01.json)。

### 运动段拆解与可调位置

任务 03 拆包时按 `motion.type` 生成下列动作。当前读取器保留类型和 `motion → tack` 顺序。迁移到 0.4 版的包若保留 `steps`，仍按下表核对动作名及顺序。

| 窗口 | `motion.type` | 后续拆包时生成的动作顺序 |
| --- | --- | --- |
| 第一窗 | `pick_place_press` | `lift_to_safe_z` → `move_xy_to_stock` → `lower_to_pick_z` → `vacuum_on` → `wait_for_pick` → `lift_to_safe_z` → `move_xy_to_window` → `set_press_work_position` → `lower_to_press_z` |
| 后续窗口 | `reposition_press` | `lift_to_safe_z` → `move_xy_to_window` → `lower_to_press_z` |

安全高度、扫描前压盘避让位、铣削后的安全停靠位应分别保留为可调的机器配置项。每个位置写明坐标系，安全高度和机床停靠位置用 G53 标定。`retract_press.direction` 表达 Y 正向约束，终点由扫描避让位配置给出。避让位置调整后需按机床限位和实际干涉条件重新核对。

取料 XY、料堆初始高度和取料工具偏置按 `stock_id` 读取。取料 Z 再根据该料堆已确认取片数与片厚计算。窗口 XY 使用包中的 G54 `press_xy_mm`，压紧 Z 根据 `layer_surface_z_mm` 和机器标定解算。校验用的 `machine-01.json` 提供工作范围，具体位置和工艺参数由独立执行配置提供。 [任务 03 执行配置](03-engine.md)

## 扫描

扫描 JSON 的根字段为 `paths`，其数组顺序即扫描顺序。每段含布尔值 `laser_on` 和 `points_xy_mm`。每段至少有两个顶点。开光段须提供已配置的 `pen_ref`，无光段须省略笔引用。每份资源至少有一个开光段。

每个顶点用激光设备坐标 `[X,Y]` 表示，直接按 `laser_field_mm` 校验。`ScanPath.Points` 保留预处理输出的顶点坐标及顺序，开光、关光和换笔边界由数组中的各段保留。参见[扫描示例](../../examples/jobs/valid-multi-window/layers/0000/scan-paths.json)。

## 铣削

| 位置 | 可接受的内容 |
| --- | --- |
| 首个有效行 | `G21 G90 G54 G94` 四项各一次，可调换顺序。 |
| 首个运动行 | 显式给出 `G0` 或 `G1`，同时给出 `X`、`Y`、`Z`。 |
| 后续运动行 | 每行显式给出 `G0` 或 `G1`，并给出至少一个轴坐标。省略的轴沿用前一段终点。所有坐标须在 G54 工作范围内。 |
| 进给 | 至少有一个 `G1` 段。每个 `G1` 行都须给出大于零且不超过 `max_feed_mm_per_min` 的 `F`。每个 `G0` 行须省略 `F`。 |
| 末尾 | `M2` 独占最后一个有效行。末尾可有空行或普通注释。 |

允许普通分号注释和单行闭合、不嵌套的圆括号注释。LinuxCNC 活动注释、其他 G/M 指令、变量和程序控制语句均报错。G/M 编号写成无符号十进制整数，坐标和进给使用有限十进制数。参见[铣削示例](../../examples/jobs/valid-multi-window/layers/0000/mill.ngc)和 [LinuxCNC 2.9 注释规则](https://linuxcnc.org/docs/2.9/html/gcode/overview.html#_comments)。

## 独立机器配置

配置所有字段均必填。数值须有限。各轴范围用 `[min,max]`，要求 `min < max`，校验时包含边界。

| 字段 | 含义 |
| --- | --- |
| `machine_profile_id` | 机器配置标识，须与清单中的值一致。 |
| `work_bounds_mm` | 包含 `x`、`y`、`z`，表示用于压紧、机械运动和铣削的 CNC G54 工作范围。 |
| `laser_field_mm` | 包含 `x`、`y`，表示激光软件坐标系中的设备工作范围，用于点阵和扫描。 |
| `stock_ids`、`tool_ids` | 料堆和刀具标识数组，各数组内的标识唯一。 |
| `pens` | 字典，键为 `pen_ref` 标识，值为 0–255 的整数笔号。 |
| `max_feed_mm_per_min` | 大于零的进给速度上限，单位 mm/min。 |
| `max_spindle_rpm` | 大于零的主轴转速上限，单位 rpm。 |

0.4 版机器配置已移除 `effective_window_mm`、`tack_to_laser` 和 `scan_to_laser`。上料高度、压紧和扫描焦点 Z、工具偏置及安全高度由后续任务使用机床标定解算。样例参数供模拟使用，见[机器配置示例](../../examples/jobs/machine-01.json)。

## 与预处理数据的对应

| 加工包字段 | Preprocessing 当前来源 | 导出时的处理 |
| --- | --- | --- |
| `layers[].index` | `SliceResult.layers` 和 `PartitionResult.layers` 的数组位置。 | 以源层顺序写入，明确几何空层按加工计划是否需要输出。 |
| `layer_surface_z_mm` | `LayerSliceRef.z` 和 `PartitionLayerRef.z` 提供以整数微米表示的切片平面高度。默认首层取层高中点，也允许显式指定。 | 用层厚和约定的 Z 基准换算为放好材料后的名义上表面 Z，再转为 G54 毫米。 |
| `process_sheet`、`sheet_id`、`stock_id` | `PartitionLayerRef.first_square/square_count` 引用 `PartitionResult.squares`。每个 `PartitionSquare` 提供模型坐标下的左下角 `x/y` 与正方形边长 `size`。 | 枚举属于该层的成品分区。按加工顺序分配片材标识，并用工艺配置将规格映射为料堆。现有分区结果使用单一激活尺寸。 |
| `windows[]`、`press_xy_mm`、`motion` | 现有分区给出每个正方形范围。 | 由预处理按实测通光条件和压紧工艺规划窗口，输出 G54 压盘基准点、运动类型和标识。取料位置、安全高度和压紧 Z 由工艺配置与机器标定解算。 |
| `tack.points_xy_mm`、`scan.paths[]`、`pen_ref` | `SliceResult.points`、`rings` 和分区几何提供上游形状数据。 | 由预处理的点阵和扫描模块输出激光软件坐标下的有序点与折线、开关光边界及笔引用。 |
| `mill.program`、`tool_id` | `SliceResult` 的轮廓数据可作为后续路径规划输入。 | 待铣削路径导出模块和工艺配置生成符合上述子集的 `.ngc` 与刀具标识。 |
| `operation_id`、`timeout_ms`、`expected_feedback` | 当前切片和分区模型存几何数据。 | 由加工包导出与工艺配置生成操作标识和附加执行条件。 |
| `format_version`、`units`、`part_frame`、`machine_profile_id` | 当前预处理用模型坐标，XY 居中，Z 最低点归零，几何核心使用整数微米。 | 以 1000 µm = 1 mm 换算，机械加工坐标按装夹基准导出为 G54。激光点按激光软件坐标导出。版本、CNC 坐标系和机器配置标识随包写入。 |

预处理当前可提供切片、分区和 PPM 预览。工艺区域、加工轨迹和加工包导出待上游实现，现有手写样包可用于验证下游接口。预处理结构见[切片数据](../../../Preprocessing/core/include/Slice/SliceData.h)和[分区数据](../../../Preprocessing/core/include/Partition/PartitionData.h)。

## 实际验收

- `dotnet build Processing.slnx --disable-build-servers -m:1` 构建全部 5 个项目，0 警告、0 错误。
- 0.4 合法包的 3 个窗口均省略 `motion.steps`。读取为 1 层、2 片，原有 6 项层操作展开为 10 个工序段。逐点比对确认压紧、点阵和扫描坐标与源文件一致，扫描开光与关光段按原顺序保留。
- [7 个错误包](../../examples/jobs/README.md#本地校验)均以退出码 1 报告预期文件和字段。临时样包还验证了 CNC 和激光范围独立、边界坐标有效、重复扫描顶点可读、激光越界定位到轴值，以及 0.3 版在版本字段被拒绝。任务 02 此前还验证了错误单位、空窗口、首窗缺少上料、换位乱序、等待条件、无效 Unicode 转义，以及通用步骤插入后的顺序。
- 铣削子集的 19 项独立检查覆盖合法段、各项边界及错误行号。路径读取单独验证了 UTF-8、超限文件及 Windows 重解析点拦截。所有验收均在本地离线执行。

# Processing 第一阶段项目交接记录

交接日期 2026-12-09。发布与开发机验收日期 2026-12-08。

## 当前状态

任务 01–07 已完成。第一阶段交付 Windows x64 上位机和控制台、独立 x86 激光工作进程、LinuxCNC 回环服务，以及加工包样例、验收记录和第二阶段静止轴手写测试模板。现场 HAL 映射及 LMCV4-FIBER 正常 SDK 会话待验证，界面显示「实卡未验证」。 [实施安排](上位机基本功能实施安排.md) · [上位机控制软件架构草案](../上位机控制软件架构草案.md)

| 任务 | 交付物与接手入口 |
| --- | --- |
| 01 项目基线 | `Processing.slnx` 和分项目构建环境。当前发布使用 .NET SDK 10.0.301。 [基线](01-baseline.md) |
| 02 加工包 | `src/Processing.Core/Jobs/` 的 `JobPackageReader.Load()`。加工包 0.4 版、范围校验、合法和非法样包。 [数据契约](02-job-format.md) · [样包](../../examples/jobs/README.md) |
| 03 工序引擎 | `src/Processing.Core/Engine/` 的 `ProcessEngine.RunAsync()`、`EngineSettings` 和 `IEngineDevices`。工序拆解、许可、停止、反馈、剩余库存和检查点。 [引擎说明](03-engine.md) |
| 04 LinuxCNC | `services/linuxcnc-service/main.py` 与 `LinuxCncClient`。回环 HTTP v1、模拟手动点动和倍率、语义 I/O、现场只读能力。 [通信协议](04-linuxcnc-protocol.md) |
| 05 激光 | `Processing.Devices.Laser` 与 `Processing.Devices.Laser.Worker`。同用户、同提升级别的本机命名管道，模拟执行、独立停止、SDK 测试模式和现场只读诊断。 [SDK、ABI 与部署](05-laser-sdk.md) |
| 06 上位机界面 | `src/Processing.App/` 的 `MainWindow.xaml`。加工导入、预览、模拟参数、执行与日志，以及独立 LinuxCNC 设备页。 [操作说明](06-ui.md) · [样包运行截图](06-ui-preview.png) |
| 07 发布与验收 | `scripts/Publish-Phase1.ps1`、`scripts/test_phase1.py` 和 `cnc-snapshot`。发布产物、集成结果与静止轴交接资料。 [验收细目](07-acceptance.md) · [发布包说明](07-release-readme.md) |

## 启动发布版与重现验收

开发机的现有发布目录为 `dist/phase1/`。其中 `release.json` 记录构建版本和架构，`SHA256SUMS.txt` 记录发布文件指纹。运行 WPF 需要 .NET Desktop Runtime 10 x64，独立激光进程需要 .NET Runtime 10 x86，服务和验收脚本需要 Python 3.10 或以上。厂商 EZCAD2、MarkEzd.dll、现场配置与驱动由既有配套目录提供。

在发布目录执行以下命令，打开「加工与模拟」中的「载入样包」。默认使用进程内模拟。若需复测 IPC，在「模拟参数 → 模拟设备」选择完整发布目录中的 `windows/laser-worker/Processing.Devices.Laser.Worker.exe`。

```powershell
.\windows\app\Processing.App.exe
```

开发机运行 `python linuxcnc-service/main.py --mode mock` 后，可从「LinuxCNC 设备」连接 `http://127.0.0.1:8765/`，复测 I/O 显示和模拟手动控制。整层样包的工序许可和 PIN20 由 `SimulatedCell` 提供。LinuxCNC 假服务独立复测回环通信和触发时序。 [发布包操作说明](07-release-readme.md)

从源代码根目录重新发布时选择新的目标目录。复测脚本使用新的结果目录，避免覆盖已有证据。

```powershell
.\scripts\Publish-Phase1.ps1 -Destination .\dist\phase1-retest
python -X utf8 .\scripts\test_phase1.py .\dist\phase1-retest
```

复测汇总位于发布目录的 `records/summary.json`，同目录保存工序日志、检查点和假服务 HTTP 记录。需要重现真实厂商 DLL 的离线测试时，按验收说明另传 EZCAD2 目录和 `.ezd` 模板，脚本使用临时副本。厂商弹出无加密狗提示时，在有桌面的会话中确认进入演示模式，等待未确认会超时。 [离线复测命令](07-acceptance.md#发布与复测)

## 已有验收证据

- 最终发布版验收 **23 项通过、2 项待现场验证**。解决方案构建 0 警告、0 错误，x64 WPF 发布版启动并响应。未验证项分别为现场 LinuxCNC 当前只读快照及 HAL、现场 LMCV4-FIBER。
- 一层样包含 2 片、3 个窗口和 10 个工序。软件启动与外部触发模拟各确认 10 个工序。软件启动的模拟 OT0 脉冲为 0，外部触发模拟为 4，包含 3 次点阵和 1 次扫描。假服务独立核对了连续两笔事务的单次脉冲、当次 PIN20 完成反馈和复位。 [整层运行记录](07-normal-run.log)
- 通信或工序异常已复测。失联、许可撤销、超时、旧 PIN20 反馈、Z 轴故障、主轴故障和主轴未到速均阻止流程继续。命令重放保持原结果，停止反馈与当前工序结果分开记录。 [验收判据和结果](07-acceptance.md#开发机验收记录)
- EZCAD2 演示模式通过测试初始化、模板加载、点与折线对象检查、`320 × 240` 预览释放及 SDK 关闭。无配套文件和会话被占用均在初始化前给出明确失败。实卡授权、正常初始化和物理反馈待现场查证。 [SDK 离线证据](05-laser-sdk.md#开发机验收记录)

## 数据与执行约定

- 加工包以 `manifest.json` 为入口，校验配置和执行配置分别提供。CNC 压紧位置和铣削用 G54 毫米坐标，点阵和扫描用激光设备毫米坐标。预处理负责几何、通光条件和点阵分组，上位机按设备极限范围校验，沿用原坐标及顶点顺序。振镜工作距离沿用现场固定值。 [加工包格式](02-job-format.md)
- 窗口运动通过 `pick_place_press` 和 `reposition_press` 区分首次上料压紧与后续换窗。新包省略 `steps`。安全高度、扫描避让位、停靠位、料堆位置及余量、笔参数来自执行配置，可在界面调整并保存在模拟配置中。每次运行使用固定的配置快照。 [执行配置说明](03-engine.md#提供给界面的参数与状态)
- 工序按运行 ID、操作 ID、命令 ID 和激光事务 ID 追溯。当前许可须与事务匹配并保持有效，外部触发要求本次新完成事件。工序内停止或断连时保留待核对状态，继续从已确认的暂停边界开始。 [工序恢复与状态](03-engine.md#运行记录与恢复) · [激光停止](05-laser-sdk.md#许可状态和停止)

## 第二阶段接手顺序

1. 从现场 LinuxCNC 当前配置开始回读。保存现行 INI/HAL、`cnc-snapshot` 报告、端子原值、语义真值和采样时间。记录 XYZ/A 的静止证据，上位机快照提供 G53 XYZ 与静止状态，A 轴位置单独留档。用 OT/PIN 核对表确认映射、极性、复位和失电状态，包括据现场报告已写入配置的 PIN24。 [只读入口](07-acceptance.md#现场只读与交接) · [端子核对表](../../examples/phase2-static/terminal-checklist.md)
2. 确认板卡与激光源共电条件下的独立禁光方式。满足前提后，核对现场 EZCAD2 成套目录及驱动、授权、校正文件，再保存实卡初始化、输入字、指定笔号参数和关闭结果。按手册将 x86 工作进程的完整输出放到 `EzCad2.exe` 同目录，现场笔参数回读单独展示。 [现场 SDK 诊断](05-laser-sdk.md#构建和复测)
3. 保持 XYZ/A 静止，先核对软件启动的许可、OT0 基线和真实停止。外部触发随后单独核对 IN4 与 OUT4 → PIN20，记录极性、脉宽、锁存、复位及本次整项工序的对应关系。主轴按现场隔离条件核对 PIN21 故障、PIN22 运行、PIN23 到速及异常处置。 [静止轴手写测试包](../../examples/phase2-static/README.md) · [现场待核清单](07-acceptance.md#现场只读与交接)

手写模板为人工验收记录，含 9 项检查。现场条件、授权、参数、结果和证据文件由接手方填写。 [静止轴模板 JSON](../../examples/phase2-static/static-checklist.json)

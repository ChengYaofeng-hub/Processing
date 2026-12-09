# 任务 05 · EZCAD2 适配和不出光诊断

## 目录与调用入口

| 目录 | 入口与职责 |
| --- | --- |
| `src/Processing.Devices.Laser/` | x64 调用方使用 `LaserWorkerClient.Launch` 和 `SendAsync`。`LaserWorkerDevices` 实现任务 03 的 `IEngineDevices`，将模拟加工接入独立工作进程。 |
| `src/Processing.Devices.Laser/Protocol/` | 版本化命令、事务结果、只读诊断结果。 |
| `src/Processing.Devices.Laser.Worker/` | Windows x86 进程。`Program.cs` 启动 `WorkerServer.ListenAsync`。`SimulatedLaser` 和 `LaserGeometry` 负责模拟标刻和有序动作计划。 |
| `src/Processing.Devices.Laser.Worker/Native/` | `SdkDiagnostic.RunSession` 加载厂商 DLL、运行分级诊断。`MarkEzd` 定义本机 ABI。 |
| `src/Processing.Simulator/Laser/` | `laser-diagnose` 和 `laser-worker-check` 命令。整层模拟通过 `simulate-job --laser-worker` 使用同一 IPC。 |

任务 03 的 `ProcessEngine.ExecuteLaserAsync` 发出 `PrepareLaser`，确认静止和压紧条件后取得事务许可，再发出 `RunLaser`。模拟适配器把点阵拆成原顺序的单点，保留 XY、笔号和点时间等参数。扫描将每条开光折线按顺序分配唯一对象名，关光移动段不生成标刻对象。工件坐标范围仍由任务 02 校验。送入工作进程的坐标沿用加工包数据。

## 现场副本与 ABI

用户登记的现场目录是 `D:\Ezcad2.14.10`，本次核对使用该目录在开发机的副本 `E:\太空制造\软件\Ezcad2.14.10` 和独立的 `无标题.ezd`。包标称 EZCAD2.14.10，目标板卡登记为 LMCV4-FIBER。实际运行的板卡型号、驱动和配置组合由现场只读诊断记录。

| 文件 | 版本或来源 | SHA-256 |
| --- | --- | --- |
| `EzCad2.exe` | x86，文件版本 `2.1.2.0` | `c9b4fd5f541e1ae7044a6df9d59117c1425d00a6a8f668db25e809b6c9b0c783` |
| `MarkEzd.dll` | x86，文件版本 `1.0.0.1`，与仓库武汉、武汉张两份候选 DLL 相同 | `2e75c9686d70cd53becb2ca1697c979acfeb193047ca123ef2b12073d6b9010a` |
| `EZCAD.CFG` | 现场目录副本 | `61f45cfb95767a96738ba8632a9b7bb49de27d21e67621885d4f298144769565` |
| `plug\markcfg7` | 现场目录副本。实际校正文件及启用状态待现场核对 | `a90d105673f38952b8d1042efe9b82e5dbd0c0b3318f3b9ff43e2e45b61ba62b` |
| `无标题.ezd` | 用户从现场复制的模板 | `f1a8cc315614fcf172b95d8657a40bc830af22b880772a07654cf4d54d7829e5` |
| `Lmcv2u.sys` | 随目录提供，AMD64，`5.00.1636.2`。同目录含 INF、CAT 和 WDF 安装组件 | `9148549ee9197ff68c6242647562fb4437c5cfcf1a999afa8754bb5bf9725ce3` |

`MarkEzd.dll` 直接依赖 `Lmc1.dll`、`DataMgr.dll`、`mathlib.dll`、`QDib.dll`、`LMCMIO.dll`、`MFC42u.dll`、`MSVCRT.dll` 和 Windows 系统库。诊断报告记录运行目录、五个厂商依赖、配置、驱动包和模板的指纹。部署时保留成套目录。更换 `MarkEzd.dll` 后须重新核对 ABI 和指纹。 [用户提供的目录信息](../../src/Processing.Devices.Laser/上位机相关信息.md) · [厂商开发手册](../激光二次开发/MarkEzddll_Manual_CN_20180817_Stand.doc)

| 调用 | 本工程采用的 ABI 和行为 |
| --- | --- |
| `lmc1_Initial2`、`lmc1_Close` | x86 `Cdecl`。初始化接收 UTF-16 绝对目录和 32 位 `BOOL`。初始化成功后在 `finally` 调用 `Close`，随后卸载 DLL。 |
| `lmc1_LoadEzdFile`、`lmc1_GetEntityName`、`lmc1_GetEntSize` | UTF-16 路径和对象名，名称缓冲区为 256 个宽字符，边界使用 `double`。名称为空或重复时只报告索引及可读取的笔号。 |
| `lmc1_AddPointToLib`、`lmc1_AddCurveToLib` | 连续的 `double[n][2]`，点数和笔号为 32 位整数，扫描填充参数为 0。 |
| `lmc1_GetPrevBitmap2` | 两个 32 位参数 `width`、`height`。验证为 GDI `HBITMAP` 后以 `GetObjectW` 读取信息并以 `DeleteObject` 释放。 |
| `lmc1_ReadPort`、`lmc1_GetPenParam` | 端口输出参数为 16 位 `WORD&`。笔参数包含 `int`、`double` 和 32 位 `BOOL&`，用于读取频率 Hz 和点时间 ms 等值。 |
| `lmc1_MarkPoint`、`lmc1_MarkEntity`、`lmc1_StopMark` | 已核对导出及 Cdecl 委托。分别对应 `(double x, double y, double delayMs, int pen)`、`(UTF-16 name)` 和无参。第一阶段在模拟进程中执行等价命令流程。 |

厂商 C# 示例把 `Initial2`、`Mark`、`LoadEzdFile` 和 `GetPrevBitmap2` 声明为 `StdCall`。这四个导出经核对均为 x86 `Cdecl`。SDK 返回码与对象数、笔号和位图句柄分别记录。通用调用返回 `0` 代表 SDK 接受本次调用。初始化、只读回读和关闭的原始返回码可在 JSON 中查看。 [C++ 头文件](../激光二次开发/DemoEzd_2016_stand/DemoEzd/MarkEzdDll.h) · [厂商 C# 示例](../激光二次开发/Ezcad_Funtion_Show/Form1.cs)

## 构建和复测

```powershell
dotnet build src/Processing.Simulator/Processing.Simulator.csproj --disable-build-servers -m:1
dotnet publish src/Processing.Devices.Laser.Worker/Processing.Devices.Laser.Worker.csproj -c Release -r win-x86 --self-contained false
$sim = ".\src\Processing.Simulator\bin\Debug\net10.0\Processing.Simulator.exe"
$worker = ".\src\Processing.Devices.Laser.Worker\bin\Release\net10.0\win-x86\publish\Processing.Devices.Laser.Worker.exe"
& $sim laser-worker-check $worker
& $sim simulate-job examples/jobs/valid-multi-window examples/jobs/machine-01.json examples/engine/machine-01.simulation.json --laser-worker $worker
```

应用及模拟器使用 Windows x64 .NET 10。工作进程为框架依赖的 `win-x86` 发布，需要另装 x86 .NET 10 运行时。SDK 诊断按手册要求，将 **工作进程的完整发布输出**放到选定的 `EzCad2.exe` 同目录，退出所有 EZCAD2 图形程序。运行时设置工作目录，并将该目录绝对路径传入 `lmc1_Initial2`。本机同用户、同提升级别的命名管道传递带版本和长度的 JSON。机器范围互斥锁使本软件一次只占用一个 SDK 会话。 [Windows 命名管道访问选项](https://learn.microsoft.com/dotnet/api/system.io.pipes.pipeoptions)

开发机上先复制整套 EZCAD2 运行目录和模板到隔离目录，放入发布输出。运行 SDK 的测试模式，保留完整 JSON 与退出码。`--pen` 默认 0。

```powershell
& $sim laser-diagnose sdk-test "D:\EZCAD2-测试副本\Processing.Devices.Laser.Worker.exe" --template "D:\EZCAD2-测试副本\无标题.ezd" --pen 0
```

在现场由操作员完成硬件禁光、关闭 EZCAD2，然后对已登记的现场目录运行以下命令。该入口依次执行正常初始化、读取输入字、读取指定笔参数和关闭。操作员确认参数记录了现场已硬件禁光的前提。只读结果用于核对板卡、驱动与运行包组合。

```powershell
& $sim laser-diagnose sdk-read-only "D:\Ezcad2.14.10\Processing.Devices.Laser.Worker.exe" --pen 0 --confirm-hardware-inhibited
```

## 许可、状态和停止

命令带 `command_id` 和 `transaction_id`。同一工作进程内，同 ID 同载荷复用已登记结果，载荷不同则拒绝。客户端通信超时或进程失联时报 `unknown`，保留原命令与事务 ID，设备动作不会自动重发。标刻等待和停止走独立的管道连接。许可到期或收到停止时，模拟工作进程结束等待并停止启动后续动作。SDK 诊断的调用结束后再关闭会话。

整层模拟的激光许可和 PIN20 完成反馈由任务 03 的模拟设备提供，任务 04 的外部触发路径继续使用假服务和模拟状态。Windows 界面可使用加工包几何绘制预览，SDK 位图用于诊断对照。实卡启动、笔参数下发、真实停止、IN4 一次触发和 OUT4/PIN20 的整工序闭环属于后续现场验收。多次点或对象调用产生的单次脉冲不能作为整项工序的完成证据。

## 开发机验收记录

2026-12-08 在 Windows 开发机完成解决方案构建和框架依赖的 x86 Release 发布。下列 SDK 调用均在隔离副本中执行，复核原始 `EZCAD.CFG` 和 `无标题.ezd` 文件哈希一致。

| 检查 | 结果 |
| --- | --- |
| 模拟 IPC | 3 个点阵动作、2 条开光扫描折线完成，同 ID 重发返回原结果，变更载荷被拒绝。模拟标刻阻塞时另一连接成功停止。许可过期和进程退出分别返回 `unknown`。 |
| 整层样包 | 软件启动、外部触发模拟均确认 10 个工序。注入许可撤销后停在首个点阵，已确认 1 个工序，当前点阵结果未知。 |
| 模板加载与笔号回读 | `Initial2(..., 1)`、`LoadEzdFile` 和 `GetPenParam` 返回 0。模板共 16 个对象，均无名称，索引读回笔号均为 0。两次独立诊断分别读取笔 0 和笔 1。笔 0 读回 200 mm/s、60%、100000 Hz、0.1 ms，笔 1 读回 500 mm/s、50%、20000 Hz、0.1 ms。 |
| 对象准备、预览与关闭 | 清空对象库，按点阵、一号折线、二号折线顺序建立三个对象，并成功回读不同笔号和边界。SDK 给点对象的正向边界增加约 0.000001 mm，容差仅用于诊断比较。两次均获得 320 × 240 的 `HBITMAP`，`DeleteObject` 成功，`lmc1_Close` 返回 0。 |
| 现场实际 LMCV4-FIBER | 待现场核对实际驱动、校正文件、正常初始化、`ReadPort` 和笔参数，并保留 JSON 报告。当前夹具、振镜工作距离和通光条件沿用预处理和现场验收。 |

两次发布版离线报告的命令 ID 为 `ca0ebe779b2e4977ab132792906d3dad` 和 `a19cf7926d1e496193d5fdd8fd08812e`。

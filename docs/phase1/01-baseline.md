# 任务 01 · 项目基线和工程骨架

2026-11-30 在 `D:\code\Processing` 建立上位机工程骨架。任务范围见[第一阶段实施安排](../上位机基本功能实施安排.md)和[上位机控制软件架构草案](../上位机控制软件架构草案.md)。

## 已确认的开发条件

| 项目 | 本次记录 |
| --- | --- |
| Windows 开发机 | 系统为 Windows x64。已安装 Visual Studio Community 2026、.NET SDK 10.0.300 和 10.0.301、.NET 桌面运行时 10.0.8 和 10.0.9，以及 Git 2.53.0.windows.2。 |
| LinuxCNC 服务 | 开发机可用 Python 3.14.5 启动服务入口。电控交接资料记载，现场工控机使用 Debian 13、LinuxCNC 2.9.10 和 PREEMPT_RT 实时内核。 |
| 预处理 | `D:\code\Preprocessing` 中的 C++ 程序已实现 STL 读取、切片和单尺度分区，可提供 `SliceResult`、`PartitionResult` 和 PPM 预览图，另有一个 WPF 界面骨架。实际加工轨迹与加工包导出仍待实现。任务 02 开始约定预处理和上位机之间的加工包格式。 |
| 激光开发资料 | `docs/` 保存 EZCAD3 用户手册。`docs/EZCAD3.0/` 保存开发者手册、C# 示例和开发库压缩包。核对包内的 PE 文件头，确认 `Ezcad3.exe` 3.0.0.1 和 `Ezcad3Kernel.dll` 1.0.0.1 都是 x64。`D:\code\EZCAD3.0\Ezcad3_Release` 有对应副本。 |
| 电控交接资料 | 已读 `E:\太空制造\电控\项目交接摘要.md` 和 `E:\太空制造\电控\工控机与板卡设置.md`，其中记录了管理网络和历次 HAL/INI 配置。 |

## 工程目录

| 路径 | 职责 |
| --- | --- |
| `Processing.slnx` | .NET 解决方案，可统一构建 Windows 端项目。 |
| `Directory.Build.props` | 设置 C# 项目共用的 .NET 目标框架和编译属性。 |
| `README.md` | 说明如何构建、启动和查找各项目。 |
| `src/Processing.App/` | WPF 上位机程序，后续在这里实现加工包导入、预览、操作和状态显示。 |
| `src/Processing.Core/` | 核心类库，用于实现加工包读取与校验、工序执行。 |
| `src/Processing.Devices.Laser/` | 激光设备适配项目。任务 05 在这里实现 SDK 诊断和调用。 |
| `src/Processing.Devices.LinuxCnc/` | Windows 端 LinuxCNC 通信项目。任务 04 在这里实现客户端。 |
| `src/Processing.Simulator/` | 可独立启动的模拟控制台。任务 03 接入工序执行和设备模拟。 |
| `services/linuxcnc-service/main.py` | LinuxCNC 本地服务的启动脚本。任务 04 实现通信协议并接入 LinuxCNC。 |
| `examples/jobs/README.md` | 说明示例加工包放在哪里。任务 02 补充通过校验和校验失败的样包。 |

Windows 端用 C# 和 .NET 10 开发。WPF 上位机和模拟控制台可分别启动，均编译为 x64。纯托管类库沿用默认的 `AnyCPU`。C# 项目使用 .NET SDK 自带组件，Python 服务入口使用标准库。任务 01 验证本地构建和启动。任务 05 在现场确认 SDK 可用后，再由激光适配器加载。

## 现场待核

- 架构草案记录的激光板卡型号为 LMCV4-FIBER，铭牌标有 REV 20170607 和版本 4.0.2，现场软件为 EZCAD3。任务 05 需在现场以只读方式核对软件安装目录，以及程序和 DLL 的版本、位数，再与候选开发库比较。SDK 能否识别实卡、能否兼容现有软硬件，以现场不出光诊断结果为准。
- 本次未连接工控机，本机资料仅包含历史配置。现场需以只读方式查阅实际启动用的 INI/HAL 原文件，并确认 LinuxCNC 的 Python 模块是否可用、管理网是否连通。
- 第二阶段现场核对引脚占用、信号极性、脉冲宽度、锁存行为、滑台输出和主轴反馈。第三阶段验证 XYZ/A 运动。

## 构建与启动验收

以下检查均在 Windows 开发机完成。复现步骤见[工程说明](../../README.md)。

| 检查 | 实际结果 |
| --- | --- |
| 解决方案构建 | 首次在 Codex 会话中按默认参数构建，返回退出码 1，日志未给出具体错误。改用 `dotnet build Processing.slnx --disable-build-servers -m:1`，禁用构建服务器并以单节点执行，复验通过。5 个项目全部构建成功，0 条警告、0 条错误。 |
| 上位机 | 启动生成的 `Processing.App.exe` 后，主窗口显示标题“Processing 上位机”。关闭窗口后，进程以退出码 0 结束。 |
| 模拟控制台 | 执行 `dotnet run --project src/Processing.Simulator --no-build`，控制台显示任务 01 的启动提示，进程以退出码 0 结束。 |
| Python 服务 | 执行 `python services/linuxcnc-service/main.py`，控制台显示服务骨架的启动提示，进程以退出码 0 结束。 |
| 可执行文件位数 | 核对 `Processing.App.exe` 和 `Processing.Simulator.exe` 的 PE 文件头，确认两者都是 x64。 |

## 任务 02 入口

在 `src/Processing.Core/` 定义加工包的数据结构，实现读取和校验。在 `examples/jobs/` 手写可通过校验的样包和代表性的错误样包，并在 `docs/phase1/02-job-format.md` 记录格式。以架构草案中的 `manifest.json` 和分层文件为起点，明确版本、单位、坐标系、执行顺序、标识、资源路径、超时和反馈字段。任务要求与示例见[实施安排的任务 02](../上位机基本功能实施安排.md#任务-02加工包契约与校验器)和[架构草案第 5 节](../上位机控制软件架构草案.md#5-软件架构与预处理输入)。

预处理的 `PartitionResult` 按层保存模型坐标系中的正方形分区，坐标用整数微米表示。设计加工包格式时，需要写清如何换算成毫米、如何把模型坐标转换为工件坐标，以及切片 Z 与加工层表面 Z 如何对应。记录轨迹、点阵和机床输出各字段在预处理中的来源，并注明哪些字段还待实现。

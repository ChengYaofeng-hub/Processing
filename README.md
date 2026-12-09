# Processing 上位机

本工程包含层片加工的 Windows 上位机和工控机上的 LinuxCNC 本地服务。第一阶段已提供加工包校验和工序模拟的命令行入口。

## 构建与启动

构建需要 64 位 .NET 10 SDK。LinuxCNC 本地服务需要 Python 3。在工程根目录打开 PowerShell，执行以下命令构建解决方案。

```powershell
dotnet build Processing.slnx --disable-build-servers -m:1
```

用下列命令生成第一阶段 Release 发布目录，并复测已发布的程序。发布目录自带运行说明和样包。

```powershell
.\scripts\Publish-Phase1.ps1
python -X utf8 .\scripts\test_phase1.py .\dist\phase1
```

现场只读快照、验收记录和第二阶段静止轴手写模板见 [任务 07 集成验收](docs/phase1/07-acceptance.md)。

在开发机启动 LinuxCNC 假服务，再在另一终端启动上位机。在面板连接默认回环地址，即可模拟 XYZ 点动、修改进给倍率并查看 I/O。

```powershell
python services/linuxcnc-service/main.py --mode mock
```

```powershell
.\src\Processing.App\bin\Debug\net10.0-windows\Processing.App.exe
```

打开「加工与模拟」可导入、预览并运行样包。选择「LinuxCNC 设备」可连接任务 04 服务。上位机操作与状态显示见[任务 06 操作界面](docs/phase1/06-ui.md)，现场通信见[任务 04 通信协议](docs/phase1/04-linuxcnc-protocol.md)。

## 校验加工包

构建后，在工程根目录使用独立的机器配置文件校验样包。

```powershell
dotnet run --project src/Processing.Simulator --no-build -- validate-job examples/jobs/valid-multi-window examples/jobs/machine-01.json
```

加工包 0.4 版分别提供 CNC 的 G54 坐标和激光软件使用的坐标。上位机按各设备的工作范围检查，并保留预处理提供的目标、顶点和顺序。校验通过时按层打印操作 ID，失败时报告资源文件、字段或铣削程序行号。数据契约见[加工包格式](docs/phase1/02-job-format.md)，错误样例见[样包说明](examples/jobs/README.md)。

## 模拟运行整层

```powershell
dotnet run --project src/Processing.Simulator --no-build -- simulate-job examples/jobs/valid-multi-window examples/jobs/machine-01.json examples/engine/machine-01.simulation.json
```

第三个文件提供可调的安全高度、避让位置、料堆余量和笔参数。暂停、恢复和故障注入命令见[任务 03 工序引擎](docs/phase1/03-engine.md)。

加入 `--laser-worker <工作进程.exe>` 可让整层模拟通过本机管道调用独立的 x86 激光进程。构建、部署和 EZCAD2 离线及现场只读诊断见[任务 05 激光适配](docs/phase1/05-laser-sdk.md)。

## 目录与入口

| 路径 | 职责与入口 |
| --- | --- |
| `src/Processing.App/` | Windows 上位机界面。`App.xaml` 指定首次打开的窗口 `MainWindow.xaml`。 |
| `src/Processing.Core/Jobs/` | 任务 02，加工包数据模型和导入校验。 |
| `src/Processing.Core/Engine/` | 任务 03，工序拆解、执行配置、状态、运行记录和模拟设备。 |
| `src/Processing.Devices.Laser/` | 任务 05，供 x64 应用使用的激光适配器、本机通信和数据协议。 |
| `src/Processing.Devices.Laser.Worker/` | 任务 05，Windows x86 激光工作进程、模拟标刻和 EZCAD2 SDK 诊断。 |
| `src/Processing.Devices.LinuxCnc/` | Windows 端的客户端，用于连接工控机上的 LinuxCNC 服务。 |
| `src/Processing.Simulator/` | 模拟控制台，从 `Program.cs` 启动。 |
| `services/linuxcnc-service/` | 工控机上的 Python 服务，从 `main.py` 启动。 |
| `examples/jobs/` | 加工包样例的存放位置。 |
| `examples/engine/` | 模拟执行配置及完整运行记录。 |

加工包读取从 `Processing.Core.Jobs.JobPackageReader.Load` 进入。任务 03 从 `Processing.Core.Engine.ProcessEngine.RunAsync` 执行校验后的工序。开发环境见[任务 01 基线](docs/phase1/01-baseline.md)，模拟命令、可调参数和设备接口见[任务 03 工序引擎](docs/phase1/03-engine.md)。

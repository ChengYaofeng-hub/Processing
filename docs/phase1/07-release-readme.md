# Processing 第一阶段发布包与现场启动说明

本发布包用于部署到现场的 **Windows 上位机**和 **LinuxCNC 工控机**。第一阶段支持在上位机运行加工模拟，并通过现场只读服务查看工控机状态和已核对的 I/O。

| 部署到哪里 | 从发布包复制什么 | 所需软件 |
| --- | --- | --- |
| Windows 上位机 | 复制整个 `phase1` 目录，例如放到 `D:\Processing\phase1`。保留 `windows/`、`examples/` 和其它子目录。 | 启动界面需要 **.NET Desktop Runtime 10（x64）**。连接工控机还需 OpenSSH 客户端。 |
| LinuxCNC 工控机 | 复制 `linuxcnc-service/` 整个子目录，例如放到 `~/processing/linuxcnc-service/`。 | 沿用现有 LinuxCNC 和 SSH 服务。使用能加载 `linuxcnc` 模块的 Python 3.10 或更高版本。 |

## 1. 在 Windows 上位机启动界面

安装 x64 桌面运行时后，从发布包双击 `windows\app\Processing.App.exe`，或在发布包根目录打开 PowerShell 执行以下命令。

```powershell
.\windows\app\Processing.App.exe
```

打开「加工与模拟」，点「载入样包」，再点「开始新模拟」。默认模拟使用进程内设备，单独启动界面和跑样包只需要 x64 桌面运行时。

如需选用独立 x86 激光模拟进程，加装 **.NET Runtime 10（x86）**。在「模拟参数… → 模拟设备」选择发布包的 `windows\laser-worker\Processing.Devices.Laser.Worker.exe`，并保留该目录内的配套文件。

## 2. 在 LinuxCNC 工控机启动只读服务

启动现场正在使用的 LinuxCNC 配置，然后在工控机终端运行以下命令。`--ini` 后是现场配置的示例路径，按实际启动的 INI 修改。如果已有逐项核对的 HAL 只读映射，可用 `--signal-map` 指定映射文件。

```bash
python3 ~/processing/linuxcnc-service/main.py --mode read_only --ini ~/linuxcnc/configs/zhulong-v2-bringup/zhulong-v2-bringup.ini
```

## 3. 从 Windows 上位机连接工控机

在上位机另开 PowerShell，建立 SSH 转发并保持这个终端打开。`LinuxCNC-ipc` 是现场记录中的 SSH 别名，未配置别名时可用现场账号与地址，例如 `cnc@172.22.50.2`。

```powershell
ssh -N -o ExitOnForwardFailure=yes -L 127.0.0.1:8765:127.0.0.1:8765 LinuxCNC-ipc
```

回到上位机的「LinuxCNC 设备」页，连接 `http://127.0.0.1:8765/`。确认页面显示「现场只读」且控制器已连接。没有配好的信号会显示「未映射」。如需导出只读快照，可在发布包根目录执行以下命令。 [现场快照和待核项](docs/phase1/07-acceptance.md#现场只读与交接)

```powershell
.\windows\console\Processing.Simulator.exe cnc-snapshot http://127.0.0.1:8765/ | Set-Content -Encoding utf8 cnc-field-snapshot.json
```

现场激光保持「实卡未验证」。确认独立禁光方式后，再安排 LMCV4-FIBER 实卡初始化和回读。 [第二阶段静止轴核对表](examples/phase2-static/README.md)

## 可选 · Windows 本机模拟与验收

需要单独测试「LinuxCNC 设备」页时，可在 Windows 本机启动假服务。此项及下方的验收脚本需要 **Python 3.10 或更高版本**。如现场 SSH 转发占用了 `8765`，下例用 `8766` 区分两种连接。

```powershell
python linuxcnc-service/main.py --mode mock --port 8766
```

在设备页连接 `http://127.0.0.1:8766/`，确认显示「模拟」。整层命令行复测和自动验收也可以在发布包根目录执行。使用独立激光进程时需要 x86 运行时。

```powershell
$sim = ".\windows\console\Processing.Simulator.exe"
$worker = ".\windows\laser-worker\Processing.Devices.Laser.Worker.exe"
& $sim validate-job examples/jobs/valid-multi-window examples/jobs/machine-01.json
& $sim simulate-job examples/jobs/valid-multi-window examples/jobs/machine-01.json examples/engine/machine-01.simulation.json --laser-worker $worker
python -X utf8 scripts/test_phase1.py . --records retest-01
```

验收脚本使用随机回环端口。每次复测选新的记录目录，其中包含 `summary.json`、工序日志和 HTTP 事务记录。有桌面值守时可选填 EZCAD2 目录和 `.ezd` 模板复测 SDK 演示模式。 [任务 07 验收说明](docs/phase1/07-acceptance.md)

发布信息和文件校验清单见发布包根目录的 `release.json` 和 `SHA256SUMS.txt`。

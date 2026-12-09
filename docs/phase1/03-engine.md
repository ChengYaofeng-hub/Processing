# 任务 03 · 工序引擎与模拟设备

## 目录和入口

| 位置 | 职责 |
| --- | --- |
| `src/Processing.Core/Jobs/` | 任务 02。`JobPackageReader.Load()` 读包、校验资源和坐标范围，返回 `JobPackage`。 |
| `src/Processing.Core/Engine/` | 任务 03。`ProcessEngine.RunAsync()` 消费 `JobPackage.Layers[].Steps`，拆解工序、调设备接口、校验反馈、维护库存和运行状态。 |
| `src/Processing.Core/Engine/Simulation/` | `SimulatedCell` 实现 `IEngineDevices`，模拟 LinuxCNC、滑台、阀、主轴和激光。 |
| `src/Processing.Simulator/Engine/` | `SimulationConsole.RunAsync()` 将命令行参数、配置、模拟设备和日志接到引擎。 |

从工程根目录构建并模拟样包。

```powershell
dotnet build Processing.slnx --disable-build-servers -m:1
dotnet run --project src/Processing.Simulator --no-build -- simulate-job examples/jobs/valid-multi-window examples/jobs/machine-01.json examples/engine/machine-01.simulation.json
```

现有 `validate-job` 入口可单独执行任务 02 的校验。

## 提供给界面的参数与状态

校验用的 `machine-01.json` 定义加工包的范围和标识。执行配置 [machine-01.simulation.json](../../examples/engine/machine-01.simulation.json) 另行传入，二者使用同一个 `machine_profile_id`。样例数值用于模拟。

| 配置或状态 | 坐标和用途 |
| --- | --- |
| `MotionSettings.MachineX/Y/Z` | G53 各轴上下限。引擎在接入已标定的运动目标时仍按机床行程校验。 |
| `MotionSettings.SafeZMachineMm`、`ScanAvoidanceMachineXYMm`、`ParkMachineMm` | G53 下可独立调整的安全高度、扫描前压盘避让位和铣削后停靠位。 |
| `MotionSettings.WorkOriginMachineMm` | 加工区域的 G54 原点在 G53 中的位置。用于检查行程与模拟位置反馈。包里的压紧与铣削指令仍使用 G54 原数值。 |
| `MotionSettings.PressZOffsetMm`、`ScanZOffsetMm` | 加到每层 `LayerSurfaceZMm` 的 G54 Z 偏置，分别用于压紧和扫描焦点。 |
| `StockSettings` | 每个料堆的 G53 取料 XY、初始剩余片数、实测顶面 Z、片厚、取料偏置和吸附等待时间。 |
| `RunCheckpoint.Stocks` | 每个料堆当前的剩余片数和顶面 Z。确认取走一片后，片数减一，顶面下降一片厚度，后续料堆高度以此求取。 |
| `LaserSettings.Pens` | 按 `pen_ref` 保存功率、速度、频率和点时间。笔号来自任务 02 的校验配置，提交设备时把参数和已校验的笔引用一起带上。 |
| `LaserSettings.StartMode`、`RequirePin20` | 软件启动或外部触发，以及是否要求本次 PIN20 完成事件。外部触发固定需要新完成事件。 |
| `DefaultSpindleRpm` | 没有显式主轴启动步骤时的模拟目标转速。 |

界面可以先把输入绑定到自己的编辑模型，再构造 `EngineSettings`。`Load()` 和 `Save()` 用于查看和保存配置文件，`Validate(job)` 可在确认前检查配置与包是否匹配。每次创建 `ProcessEngine` 时使用一份固定的配置快照。编辑后的运动和笔参数在下一次新运行应用。已有运行可以在启动前或已确认的暂停边界调用 `UpdateStockReading(stockId, new StockReading(片数, 顶面Z))` 校正库存，调整会写入运行记录和日志。界面可从 `Checkpoint` 读取当前状态，并用日志回调接收进展。

## 工序拆解

- `ExecuteWindowMotionAsync()` 根据 `WindowMotionStep.Kind` 区分首次上料和换窗。首次上料走安全 Z、料堆 XY、取料 Z、吸附等待和取片确认，再到窗口压紧。后续窗口先升到安全 Z，再换 XY 并下压。确认压紧和轴静止后才允许点阵。
- `ExecuteLaserAsync()` 按包顺序提交点阵和扫描数据。模拟流程在首次点阵完成后释放取料负压，再换窗。整层点阵完成后按配置移到 Y 正向避让位，进入扫描。软件启动直接执行已准备的事务，外部触发在就绪和许可成立后发出一次模拟脉冲。
- `ExecuteMillAsync()` 检查滑台抬升、激光许可释放和主轴无故障。按模拟目标转速启动主轴并确认到速，铣削结束后停主轴，抬到安全 Z，移到停靠位。
- 通用的输出、等待、主轴、人工确认和运动步骤也经过 `IEngineDevices`。等待同时有时长和反馈时，两项都须完成。压紧目标用包中的 G54 坐标，点阵与扫描使用已读入的激光坐标和点序。

## 设备接口与状态

`IEngineDevices` 提供状态查询、`SendAsync(DeviceRequest, ...)` 和受控停止。`DeviceAction` 的类型标识设备动作和载荷，后续 LinuxCNC 与激光适配可按类型接线。当前通过 `SimulatedCell` 执行。单个运动的已确认回复表示目标已到达，引擎另核对静止反馈。命令记录包括运行 ID、操作 ID 和命令 ID。模拟设备按 `CommandId` 保存原结果，重复请求返回该结果。

激光以工序 ID 关联准备、许可、加工和完成反馈。工序执行期间检查轴静止、主轴状态、Z 故障、需要时的压紧状态及许可。成功需要同一事务的 SDK 完成，配置要求 PIN20 时还需要本次新事件。外触发完成后再做复位。日志分开记录命令提交、模拟反馈、确认完成和结果未知。

每道工序有独立超时。暂停在边界生效。控制台按 Ctrl+C 或界面取消 `RunAsync()` 的令牌可请求停止。检测到失败、超时或失联时暂停推进工序并请求设备停止。停止反馈和当前工序的完成结果分别记录。

## 运行记录与恢复

| 选项 | 说明 |
| --- | --- |
| `--checkpoint <文件>` | 保存运行 ID、包与配置指纹、已完成位置、待核对工序、料堆余量和模拟设备快照。运行中独占写入，保存时原子替换记录。 |
| `--resume` | 同时给出 `--checkpoint`，从同一包和配置的已确认边界继续。完整运行的记录只返回已有结果。 |
| `--pause-after <操作ID>` | 在指定工序确认完成后暂停，适合验证恢复。 |
| `--stop-at <操作ID>` | 在指定工序提交首条模拟命令时请求停止，适合验证中断。 |
| `--fault <名称>` | 注入 `PressUnconfirmed`、`ZAxisFault`、`SpindleFault`、`SpindleNotAtSpeed`、`MachineDisconnected`、`LaserDisconnected`、`LaserMissingSdkFeedback`、`LaserMissingPin20`、`LaserStalePin20`、`LaserPermitRevoked` 或 `DuplicateRequest`。 |
| `--log <新文件>` | 将控制台的结构化运行事件同时写入文本记录。 |

引擎在发送动作前记录当前工序，在收到规定反馈后提交下一工序编号。重启时若记录里留有活动工序，运行保持待核对状态。核对包括实际完成情况和料堆余量。确认边界可以用 `--resume` 接续，活动工序的人工处置留给后续界面。模拟设备快照仅供模拟恢复使用。

验证 PIN20 缺失或过期反馈时，可在执行配置副本中打开 `require_pin20` 或使用 `external_trigger`。验证超时可以在加工包的临时副本中缩短对应工序的 `timeout_ms`。

## 验收记录

- 解决方案的 5 个项目构建通过，0 警告、0 错误。任务 02 的校验命令仍能读取样包。
- 软件启动与外触发分别完成 1 层、2 片、3 个窗口，共 10 个工序。外触发产生 4 次脉冲，覆盖 3 次点阵和 1 次扫描。软件启动、取片、到速、停止及返停靠位的完整记录见 [normal-run.log](../../examples/engine/normal-run.log)。
- 压紧未确认、Z 轴和主轴故障、主轴未到速、服务或激光失联、许可撤销、SDK 反馈缺失以及 PIN20 缺失或过期均阻止推进。重复的主轴、激光及触发请求返回原结果，外触发仍只有 4 次。
- 在首窗压紧后暂停，从另一进程读取记录并完成余下 9 个工序，首个料堆维持已确认扣减的数量。工序内停止及重启后的活动工序保留待核对，恢复时未提交新动作。
- 修改安全高度、加工区域原点、避让位、料堆顶面和余量、笔功率与转速后重新运行，验证了对应动作和取片结果。另验证了暂停时通过 `UpdateStockReading()` 校正料堆后继续运行，以及超限配置被阻止。

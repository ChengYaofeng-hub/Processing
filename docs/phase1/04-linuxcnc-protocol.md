# 任务 04 · LinuxCNC 通信与手动面板

| 目录 | 入口 |
| --- | --- |
| `services/linuxcnc-service/` | `main.py` 启动工控机回环服务。`protocol.py` 处理请求及命令记录，`readonly.py` 读取 LinuxCNC，`mock.py` 提供假设备，`signals.py` 定义端子目录。 |
| `src/Processing.Devices.LinuxCnc/` | `LinuxCncClient` 是 Windows 客户端，`Protocol/` 定义状态、命令和事务模型。 |
| `src/Processing.App/LinuxCnc/` | `LinuxCncPanel` 显示机床状态、模拟手动控制和输入输出列表。 |

## 开发机运行

在工程根目录启动假服务。在另一个终端构建并启动 WPF 上位机，面板连接 `http://127.0.0.1:8765/`。

```powershell
python services/linuxcnc-service/main.py --mode mock
```

```powershell
dotnet build Processing.slnx --disable-build-servers -m:1
.\src\Processing.App\bin\Debug\net10.0-windows\Processing.App.exe
```

输入步距和点动速度，再点按 X、Y、Z 的正负方向按钮。每次按下提交一个增量命令。倍率框使用百分比，点按“应用”后可看到状态回读的当前倍率。模拟行程每轴为 −100 至 100 mm，单次步距最大 10 mm，速度范围为 1 至 1200 mm/min，进给倍率范围为 0 至 200%。这些数值用于离线模拟。

## Windows 上位机与工控机连接

按《工控机与板卡设置》§1.2–1.3，Windows 上位机管理口为 `172.22.50.1/24`，工控机管理口 LAN2 `enp2s0` 为 `172.22.50.2/24`。工控机 LAN1 留给烛龙运动网络。Windows 端通过已有 OpenSSH 管理链路转发服务，工控机服务监听 `127.0.0.1`。现场模式读取机床状态及已核对的 HAL 映射，现场写命令在协议层返回 `read_only`。 [工控机与板卡设置](<E:/太空制造/电控/工控机与板卡设置.md:36>)

在工控机上把 `services/linuxcnc-service/` 完整放到 `~/processing/linuxcnc-service/` 后，由能读取 LinuxCNC 会话的工控机账户运行。INI 路径以现场启动配置为准。

```bash
python3 ~/processing/linuxcnc-service/main.py --mode read_only --ini ~/linuxcnc/configs/zhulong-v2-bringup/zhulong-v2-bringup.ini
```

在 Windows 上位机保持下面的 SSH 转发窗口打开，面板使用默认回环地址。Windows 本地端口被占用时，可以同时修改 `-L` 的第一个端口和面板地址。没有 SSH 别名时使用报告中的 `cnc@172.22.50.2`。

```powershell
ssh -N -o ExitOnForwardFailure=yes -L 127.0.0.1:8765:127.0.0.1:8765 LinuxCNC-ipc
```

`linuxcnc.stat().poll()` 提供机床轴坐标、关节回零和当前倍率。坐标按 `linear_units` 转为毫米，`feedrate` 按 `1.0 = 100%` 显示。面板显示 G53 XYZ，状态模型另有当前工件坐标系索引。 [LinuxCNC 2.9 Python 接口](https://linuxcnc.org/docs/2.9/html/config/python-interface.html#_linuxcnc_stat_attributes)

## 输入输出状态

状态目录包含扩展板 `IN0–IN7`、`OT0–OT15`、主板 `PIN20–PIN24` 及主轴模拟量给定，共 30 条。每条提供 `name`、`terminal`、`label`、`direction`、`kind`、`quality`、`value` 和 `hal_pin`。`value` 支持布尔、数字及 `null`。`quality` 区分 `simulated`、`observed`、`unmapped` 和 `unavailable`。未知值显示为 `—`。

现场服务可传 `--signal-map <映射文件>`。文件根字段为 `signals`，其键取语义名，每项填写字符串 `pin` 和布尔 `invert`。`invert` 用于数字信号的有效极性。`spindle_speed_setpoint` 显示所映射引脚的原始数值，物理单位由现场配置确认。端子分配来源是架构草案第 4 节，填入现场映射前按现行 HAL 核对名称和极性。没有映射时，面板保留端子目录并标为未映射。引脚快照来自固定的 `halcmd -s show pin`。 [LinuxCNC 2.9 halcmd 手册](https://linuxcnc.org/docs/2.9/html/man/man1/halcmd.1.html)

## 协议 v1

| 请求 | 作用 |
| --- | --- |
| `GET /api/v1/health` | 查询版本、`service_id`、模式、能力和激光启动方式。 |
| `GET /api/v1/status` | 获取机床位置与倍率、端子行、当前激光事务及采样时间。服务在线和控制器在线分别判断。 |
| `GET /api/v1/signals/{name}` | 查询单个语义信号。未知信号返回 `unknown_signal`，未映射返回 `signal_unmapped`。 |
| `POST /api/v1/commands` | 提交包含 `service_id`、`command_id`、`name` 和 `parameters` 的 JSON，请求使用定长 `application/json`。 |
| `GET /api/v1/commands/{id}` | 查询当前服务实例保存的命令结果。 |
| `GET /api/v1/laser/{id}` | 查询模拟事务状态、许可期限、脉冲数和反馈关联。 |

结果带 `status`、`code`、`message`、`from_simulation`、`duplicate` 和记录时间。`applied` 表示模拟动作已应用。相同 ID 和载荷返回原结果，同 ID 换载荷或使用旧实例 ID 得到 409。结果保留在当前服务进程。提交超时时按原 ID 查询，WPF 提供“查询最近命令”。

| 模拟命令 | 参数 |
| --- | --- |
| `jog_increment` | `axis` 为 `x`、`y` 或 `z`，`distance_mm` 的符号表示方向，`velocity_mm_per_min` 为点动速度。 |
| `set_feed_override` | `percent` 为进给倍率百分比。 |
| `set_output` | `signal` 为 `vacuum` 或 `positive_pressure_1` 至 `positive_pressure_3`，`value` 为布尔值。 |
| `stop`、`reset_outputs` | 空对象。停止撤销模拟许可并复位模拟输出。 |
| `prepare_laser`、`reset_laser_feedback` | `transaction_id`，分别登记就绪和复位完成输入。 |
| `grant_laser_permit` | `transaction_id`、`ttl_ms` 和 `require_press`。 |
| `trigger_laser`、`release_laser_permit` | `transaction_id`，分别提交一次外触发和释放许可。 |

默认 `--laser-mode software`，模拟准备和许可。指定 `--laser-mode external_trigger` 时，按准备、PIN20 复位、许可、一次脉冲、本次新完成、释放许可及结束复位推进。`feedback_for` 须匹配当前事务。`--mock-fault` 可注入 `disconnected`、`press_unconfirmed`、`interlock_revoked`、`stale_feedback` 和 `missing_feedback`。任务 05 可使用 `LinuxCncClient` 查询许可及事务，任务 03 当前使用原模拟设备执行。

## 开发机验收

- 5 个项目构建通过，0 警告、0 错误。
- Windows C# 客户端通过 HTTP 提交模拟 X 点动，再次提交同 ID 后 X 仍为 1.25 mm。回读进给倍率 85%、OT8 有效和 30 条状态。还验证了并发去重、ID 冲突、旧实例拒绝及未知或未映射信号。
- 打开 WPF 面板后，从界面提交 X+、Y−、Z+，假设备回读为 `1、−1、1 mm`。应用 72% 进给倍率后界面显示 72%，I/O 表显示 30 行。切换到只读服务后，点动和应用倍率按钮均为禁用状态。
- 软件启动路径的触发请求被拒绝，停止撤销许可并清零模拟输出。外触发正常事务只发一次脉冲，旧反馈和缺失反馈最终超时，许可撤销返回 `revoked`。
- 只读后端使用 LinuxCNC 状态和 HAL 输出替身验证了单位换算、倍率、极性及未映射状态。开发机无 LinuxCNC 模块时，服务报告控制器断连，写入请求返回 `read_only`。现场 INI、HAL 和实际连通性留待使用 Windows 上位机与工控机现场验收。

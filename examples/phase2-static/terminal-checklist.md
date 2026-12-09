# 静止轴 OT/PIN 核对表

候选名称来自架构草案与 2026-11-30 电控交接。按现行 HAL 回读核实名称及使用中的信号网络。每项留档物理端子、电平、HAL 原始值和语义值，以及空闲、有效、复位、断线或失电状态。短脉冲另记测量来源、宽度与锁存复位。记录操作者、时间、INI/HAL 版本和证据文件。

| 端子 | 上位机语义 | HAL 候选 | 现场核对 | 记录 |
| --- | --- | --- | --- | --- |
| OT0 | `laser_start_pulse` | `hm2_7i92.0.7i69.0.0.output-00` | 软件模式基线。外触发模式核对经光耦到卡侧 IN4 的单次事件 | 待填 |
| OT1 | `spindle_reset` | `hm2_7i92.0.7i69.0.0.output-01` | 有效电平、复位条件与恢复 | 待填 |
| OT2 | `spindle_500rpm_mode` | `hm2_7i92.0.7i69.0.0.output-02` | 有效电平及与 0–10 V 给定的优先关系 | 待填 |
| OT3 | `spindle_direction` | `hm2_7i92.0.7i69.0.0.output-03` | 正反转对应关系和失电状态 | 待填 |
| OT4 | `spindle_run_command` | `hm2_7i92.0.7i69.0.0.output-04` | 启停指令、许可与反馈的对应关系 | 待填 |
| OT8 | `vacuum` | `hm2_7i92.0.7i69.0.0.output-08` | 负压对应负载、恢复与失电状态 | 待填 |
| OT9 | `positive_pressure_1` | `hm2_7i92.0.7i69.0.0.output-09` | 正压 1 对应负载、恢复与失电状态 | 待填 |
| OT10 | `positive_pressure_2` | `hm2_7i92.0.7i69.0.0.output-10` | 正压 2 对应负载、恢复与失电状态 | 待填 |
| OT11 | `positive_pressure_3` | `hm2_7i92.0.7i69.0.0.output-11` | 正压 3 对应负载、恢复与失电状态 | 待填 |
| PIN20 | `laser_done` | `hm2_7i92.0.gpio.020.in` 或 `.in-not` | OUT4 经光耦的有效极性、本次完成、锁存和复位 | 待填 |
| PIN21 | `spindle_fault` | `hm2_7i92.0.gpio.021.in` 或 `.in-not` | 常闭链路及断开、断线、恢复所对应的故障语义 | 待填 |
| PIN22 | `spindle_running` | `hm2_7i92.0.gpio.022.in` 或 `.in-not` | run 与实际主轴启停、停稳的对应关系 | 待填 |
| PIN23 | `spindle_at_speed` | `hm2_7i92.0.gpio.023.in` 或 `.in-not` | coin 与本次给定、实际到速、等待超时的对应关系 | 待填 |
| PIN24 | `z_axis_fault` | `hm2_7i92.0.gpio.024.in` 或 `.in-not` | 回读用户已写的配置，记录故障、断线和联锁响应 | 待填 |
| 0–10 V | `spindle_speed_setpoint` | 现行 PWM 或模拟量 HAL 路径 | 使能、量程、比例及与实际速度的关系 | 待填 |
| 卡侧 IN4 | 来自 OT0 的激光开始输入 | 在卡侧记录接线与配置 | 区分卡侧 IN4 和 LinuxCNC 扩展板 IN4。核对极性、事件采集、停止后取消 | 待填 |
| 卡侧 OUT4 | 到 PIN20 的激光完成输出 | 在卡侧记录接线与配置 | 核对唯一产生方、整项工序归属、脉宽、基线与复位 | 待填 |

实际 `motion.digital-out-NN` / `motion.digital-in-NN` 对应编号以现场运行网络为准。选择 `.in-not` 或在只读映射中设置 `invert` 时，以语义真值核对结果并保留所选做法。

历史记录已分别观察到开始和结束信号翻转。JP8 报告为 TTL。主轴给定曾在 0/3500/7000 rpm 测到约 0/4.97/9.73 V。上述记录作为复测来源，当前映射、整工序闭环和实际转速仍待核实。

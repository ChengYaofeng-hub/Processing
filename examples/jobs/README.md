# 示例加工包

`valid-multi-window` 是 0.4 版的一层加工包。第一片使用 `foil-10mm`，有两个点阵窗口。第二片使用 `foil-15mm`，有一个点阵窗口。三个窗口均省略 `motion.steps`，用 `motion.type` 区分首次上料并压紧和后续换窗并压紧。两片完成后，依次移开压盘、扫描、抬升滑台、铣削。具体动作顺序及可调避让位置见[任务 02 格式说明](../../docs/phase1/02-job-format.md#运动段拆解与可调位置)。

样包根目录包含 `manifest.json`，其中的相对路径指向各层资源。`machine-01.json` 放在样包外，提供 CNC 与激光的工作范围及工艺标识。压紧坐标使用 G54，点阵和扫描顶点使用激光软件坐标。样包和配置中的参数仅供模拟。

## 本地校验

在解决方案根目录构建后，校验合法样包。

```powershell
dotnet run --project src/Processing.Simulator --no-build -- validate-job examples/jobs/valid-multi-window examples/jobs/machine-01.json
```

将命令中的 `valid-multi-window` 替换为下列目录，即可检查相应的错误。

| 目录 | 预期定位 | 预置错误 |
| --- | --- | --- |
| `invalid-missing-file` | 清单的 `operations[0].sheet` | 引用的 `layers/0000/sheet-01.json` 缺失。 |
| `invalid-relative-path` | 清单的 `operations[0].sheet` | 路径包含 `..`，指向样包外的资源。 |
| `invalid-unknown-pen` | 片材的 `windows[0].tack.pen_ref` | 配置中没有 `unregistered-pen`。 |
| `invalid-missing-press` | 片材的 `windows[0].motion.steps` | 用于检查旧包兼容性，首个窗口显式给出的序列缺少 `lower_to_press_z`。 |
| `invalid-repeat-pick` | 片材的 `windows[1].motion.type` | 后续窗口再次声明 `pick_place_press`。 |
| `invalid-duplicate-id` | 片材的 `windows[0].tack.operation_id` | 点阵重复使用当前窗口的动作 ID。 |
| `invalid-out-of-bounds` | 片材的 `windows[0].press_xy_mm` | 压紧位置的 X 为 100.1 mm，超过配置中的 100 mm 上界。 |

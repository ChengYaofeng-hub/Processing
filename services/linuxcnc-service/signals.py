"""上位机看到的语义信号和端子目录。HAL 名称由现场映射提供。"""

import json
import math
import re
import subprocess
from pathlib import Path


OUTPUT_NAMES = {
    0: ("laser_start_pulse", "激光开始脉冲"),
    1: ("spindle_reset", "主轴复位"),
    2: ("spindle_500rpm_mode", "主轴分中转速"),
    3: ("spindle_direction", "主轴转向"),
    4: ("spindle_run_command", "主轴启停指令"),
    8: ("vacuum", "负压"),
    9: ("positive_pressure_1", "正压 1"),
    10: ("positive_pressure_2", "正压 2"),
    11: ("positive_pressure_3", "正压 3"),
}

INPUT_NAMES = (
    ("laser_done", "激光完成"), ("spindle_fault", "主轴故障"),
    ("spindle_running", "主轴运行"), ("spindle_at_speed", "主轴到速"), ("z_axis_fault", "Z 轴故障"),
)

# 方向从设备对外端子看。目录中未分配的端子仍可出现在状态界面。
def _catalog() -> tuple:
    rows = [(f"expansion_in_{i:02d}", f"IN{i}", "扩展板输入", "input", "bit") for i in range(8)]
    for index in range(16):
        name, label = OUTPUT_NAMES.get(index, (f"expansion_out_{index:02d}", "扩展板输出"))
        rows.append((name, f"OT{index}", label, "output", "bit"))
    rows.extend((name, f"PIN{i}", label, "input", "bit") for i, (name, label) in enumerate(INPUT_NAMES, 20))
    rows.append(("spindle_speed_setpoint", "0–10 V", "主轴速度给定", "output", "number"))
    return tuple(rows)


CATALOG = _catalog()
SIGNAL_TYPES = {name: kind for name, _, _, _, kind in CATALOG}
HAL_NAME = re.compile(r"[A-Za-z0-9_][A-Za-z0-9_.-]{0,95}\Z")


def load_map(path: Path | None) -> dict:
    if path is None:
        return {}
    data = json.loads(path.read_text(encoding="utf-8-sig"))
    if not isinstance(data, dict) or set(data) != {"signals"} or not isinstance(data["signals"], dict):
        raise ValueError("映射文件须包含 signals 对象。")
    for name, entry in data["signals"].items():
        if (name not in SIGNAL_TYPES or not isinstance(entry, dict) or set(entry) != {"pin", "invert"}
                or not isinstance(entry["pin"], str) or not HAL_NAME.fullmatch(entry["pin"])
                or type(entry["invert"]) is not bool or entry["invert"] and SIGNAL_TYPES[name] != "bit"):
            raise ValueError(f"语义信号 {name} 的 HAL 映射或极性无效。")
    return data["signals"]


def parse_pin_listing(text: str) -> dict:
    pins = {}
    for line in text.splitlines():
        words = line.split()
        if len(words) < 5 or words[2] not in {"IN", "OUT", "IO"}:
            continue
        _, pin_type, _, raw, name = words[:5]
        if pin_type == "bit" and raw.lower() in {"true", "false", "0", "1"}:
            pins[name] = raw.lower() in {"true", "1"}
        elif pin_type in {"float", "s32", "u32", "s64", "u64"}:
            try:
                value = float(raw)
            except ValueError:
                continue
            if math.isfinite(value):
                pins[name] = value
    return pins


def read_hal_pins() -> dict:
    result = subprocess.run(["halcmd", "-s", "show", "pin"], capture_output=True,
                            text=True, encoding="utf-8", errors="replace", timeout=0.75, check=True)
    return parse_pin_listing(result.stdout)


def signal_rows(mapping: dict, values: dict, simulated: bool = False) -> list[dict]:
    rows = []
    for name, terminal, label, direction, kind in CATALOG:
        pin = None
        if simulated:
            value = values.get(name)
            quality = "simulated" if value is not None else "unmapped"
        elif name in mapping:
            entry = mapping[name]
            pin = entry["pin"]
            value = values.get(pin)
            if kind == "bit" and type(value) is bool:
                value = value != entry["invert"]
            elif kind != "number" or type(value) not in {int, float}:
                value = None
            quality = "observed" if value is not None else "unavailable"
        else:
            value, quality = None, "unmapped"
        rows.append(dict(name=name, terminal=terminal, label=label, direction=direction,
                         kind=kind, quality=quality, value=value, hal_pin=pin))
    return rows

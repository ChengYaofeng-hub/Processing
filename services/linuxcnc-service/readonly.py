"""运行在工控机上的 LinuxCNC 状态读取后端。"""

import math
import subprocess
from pathlib import Path

from signals import read_hal_pins, signal_rows


def machine_status(**changes) -> dict:
    state = dict(connected=False, enabled=None, estop=None, stationary=None,
                 mode=None, active_work_offset=None, feed_override_percent=None,
                 feed_override_enabled=None, position_mm=None, homed_joints=None, detail=None)
    state.update(changes)
    return state


class ReadOnlyBackend:
    mode = "read_only"
    capabilities = {"jog_increment": False, "feed_override": False, "command": False}
    laser_mode = None

    def __init__(self, mapping: dict, ini: Path | None):
        self.mapping = mapping
        self.ini = ini
        self.module = None
        self.stat = None

    def snapshot(self) -> dict:
        pins = {}
        try:
            if self.module is None:
                import linuxcnc

                if self.ini is not None:
                    nml = linuxcnc.ini(str(self.ini)).find("EMC", "NML_FILE")
                    if nml:
                        linuxcnc.nmlfile = str(self.ini.parent / nml)
                self.module = linuxcnc
            if self.stat is None:
                self.stat = self.module.stat()

            self.stat.poll()
            stat, linuxcnc = self.stat, self.module
            scale = stat.linear_units
            if not math.isfinite(scale) or scale <= 0:
                raise ValueError("LinuxCNC 线性单位无效。")
            axes = {axis: self._finite(stat.actual_position[i] / scale) if stat.axis_mask & (1 << i) else None
                    for i, axis in enumerate("xyz")}
            state = machine_status(connected=True, enabled=bool(stat.enabled), estop=bool(stat.estop),
                                   stationary=bool(stat.inpos), position_mm=axes,
                                   mode={linuxcnc.MODE_MANUAL: "manual", linuxcnc.MODE_AUTO: "auto",
                                         linuxcnc.MODE_MDI: "mdi"}.get(stat.task_mode),
                                   active_work_offset=stat.g5x_index,
                                   homed_joints=[bool(value) for value in stat.homed[:stat.joints]],
                                   feed_override_percent=self._finite(stat.feedrate * 100),
                                   feed_override_enabled=bool(stat.feed_override_enabled))
        except (ImportError, RuntimeError, OSError, ValueError, AttributeError) as error:
            self.stat = None
            state = machine_status(detail=f"无法读取 LinuxCNC 状态。{error}")
        except Exception as error:
            # LinuxCNC 的扩展模块有独立异常类型，其他异常保留现场诊断信息。
            if self.module is None or not isinstance(error, self.module.error):
                raise
            self.stat = None
            state = machine_status(detail=f"LinuxCNC 状态通道暂不可用。{error}")

        if state["connected"] and self.mapping:
            try:
                pins = read_hal_pins()
            except (OSError, subprocess.SubprocessError) as error:
                state["detail"] = f"HAL 状态暂不可用。{error}"
        return {"machine": state, "signals": signal_rows(self.mapping, pins), "laser": None}

    @staticmethod
    def _finite(value):
        return value if math.isfinite(value) else None

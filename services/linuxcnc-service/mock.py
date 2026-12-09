"""离线模拟设备，按语义命令更新位置、I/O 和激光许可。"""

import math
import re
from datetime import datetime, timedelta, timezone
from time import monotonic

from readonly import machine_status
from signals import INPUT_NAMES, OUTPUT_NAMES, signal_rows


ID = re.compile(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,95}\Z")
VALVE_OUTPUTS = {name for number, (name, _) in OUTPUT_NAMES.items() if number in {8, 9, 10, 11}}
LASER_COMMANDS = {"prepare_laser", "reset_laser_feedback", "grant_laser_permit", "trigger_laser", "release_laser_permit"}
COMMANDS = {"jog_increment", "set_feed_override", "set_output", "stop", "reset_outputs"} | LASER_COMMANDS


class Rejected(Exception):
    def __init__(self, code: str, message: str):
        super().__init__(message)
        self.code = code


def number(value, minimum, maximum, field):
    if type(value) not in {int, float} or not minimum <= value <= maximum or not math.isfinite(value):
        raise Rejected("invalid_parameter", f"{field} 应在 [{minimum}, {maximum}] 内。")
    return value


def only(params, *keys):
    if set(params) != set(keys):
        raise Rejected("invalid_parameter", "命令参数应为 " + ("、".join(keys) or "空对象") + "。")


class MockBackend:
    mode = "mock"
    capabilities = {"jog_increment": True, "feed_override": True, "command": True}

    def __init__(self, laser_mode: str, fault: str):
        self.laser_mode = laser_mode
        self.fault = fault
        self.positions = dict(x=0.0, y=0.0, z=0.0)
        self.feed_override = 100.0
        self.signals = {name: False for name, _ in INPUT_NAMES}
        self.signals.update({name: False for name, _ in OUTPUT_NAMES.values()})
        self.signals["spindle_speed_setpoint"] = 0.0
        self.transactions = {}
        self.active_id = None
        self.feedback_for = None

    def snapshot(self) -> dict:
        self.advance()
        connected = self.fault != "disconnected"
        if connected:
            state = machine_status(connected=True, enabled=True, estop=False, stationary=True, mode="manual",
                                   active_work_offset=1, position_mm=self.positions.copy(), homed_joints=[True, True, True],
                                   feed_override_percent=self.feed_override, feed_override_enabled=True)
            rows = signal_rows({}, self.signals, simulated=True)
        else:
            state = machine_status(detail="模拟 LinuxCNC 已断连。")
            rows = signal_rows({}, {})
        return {"machine": state, "signals": rows, "laser": self.transaction(self.active_id)}

    def transaction(self, transaction_id: str | None):
        tx = self.transactions.get(transaction_id)
        if tx is None:
            return None
        return {
            "transaction_id": transaction_id, "mode": self.laser_mode, "status": tx["status"],
            "permit_valid": tx["status"] in {"permitted", "triggered", "completed"},
            "expires_at": tx["expires_at"], "pulse_count": tx["pulse_count"],
            "pin20_high": self.signals["laser_done"], "feedback_for": tx["feedback_for"],
        }

    def advance(self) -> None:
        if self.active_id is None:
            return
        tx = self.transactions[self.active_id]
        now = monotonic()
        if tx["status"] not in {"permitted", "triggered", "completed"}:
            return
        if now >= tx["deadline"] or self.fault == "interlock_revoked" and now >= tx["revoke_at"]:
            tx["status"] = "expired" if now >= tx["deadline"] else "revoked"
            self.signals["laser_start_pulse"] = False
            self.active_id = None
        elif tx["status"] == "triggered" and now >= tx["pulse_end"]:
            self.signals["laser_start_pulse"] = False
            if self.fault != "missing_feedback":
                self.signals["laser_done"] = True
                self.feedback_for = "previous-transaction" if self.fault == "stale_feedback" else self.active_id
                tx["feedback_for"] = self.feedback_for
                if self.feedback_for == self.active_id:
                    tx["status"] = "completed"

    def execute(self, name: str, params: dict) -> str:
        self.advance()
        if self.fault == "disconnected":
            raise Rejected("controller_unavailable", "模拟控制器未连接。")
        if name in LASER_COMMANDS:
            return self._laser_command(name, params)
        if name == "stop":
            only(params)
            if self.active_id is not None:
                self.transactions[self.active_id]["status"] = "stopped"
                self.active_id = None
            self._reset_outputs()
            return "模拟停止已确认，许可已撤销。"
        if self.active_id is not None:
            raise Rejected("laser_active", "激光事务占用控制通道。")

        if name == "jog_increment":
            only(params, "axis", "distance_mm", "velocity_mm_per_min")
            axis = params["axis"]
            if not isinstance(axis, str) or axis not in self.positions:
                raise Rejected("invalid_parameter", "点动轴须为 x、y 或 z。")
            distance = number(params["distance_mm"], -10, 10, "步距 mm")
            number(params["velocity_mm_per_min"], 1, 1200, "点动速度 mm/min")
            if distance == 0:
                raise Rejected("invalid_parameter", "点动步距须大于零或小于零。")
            target = self.positions[axis] + distance
            if not -100 <= target <= 100:
                raise Rejected("axis_limit", "目标超出模拟轴行程。")
            self.positions[axis] = target
            return f"模拟 {axis.upper()} 已到 {target:g} mm。"
        if name == "set_feed_override":
            only(params, "percent")
            self.feed_override = number(params["percent"], 0, 200, "进给倍率百分比")
            return f"模拟进给倍率已设为 {self.feed_override:g}%。"
        if name == "set_output":
            only(params, "signal", "value")
            signal, value = params["signal"], params["value"]
            if not isinstance(signal, str) or signal not in VALVE_OUTPUTS:
                raise Rejected("unknown_output", "此语义输出无通用写入映射。")
            if type(value) is not bool:
                raise Rejected("invalid_parameter", "数字输出值应为布尔值。")
            self.signals[signal] = value
            return "模拟阀输出已确认。"
        if name == "reset_outputs":
            only(params)
            self._reset_outputs()
            return "模拟输出已清零。"
        raise Rejected("unknown_command", "未知命令。")

    def _reset_outputs(self) -> None:
        for name, _ in OUTPUT_NAMES.values():
            self.signals[name] = False
        self.signals["spindle_speed_setpoint"] = 0.0
        self._reset_feedback()

    def _reset_feedback(self) -> None:
        self.signals["laser_done"] = False
        self.feedback_for = None

    def _laser_command(self, name: str, params: dict) -> str:
        only(params, *(["transaction_id", "ttl_ms", "require_press"] if name == "grant_laser_permit" else ["transaction_id"]))
        transaction_id = params["transaction_id"]
        if not isinstance(transaction_id, str) or not ID.fullmatch(transaction_id):
            raise Rejected("invalid_parameter", "激光事务 ID 格式无效。")
        if name == "prepare_laser":
            if transaction_id in self.transactions or self.active_id is not None:
                raise Rejected("laser_active", "激光事务已存在或控制通道正被占用。")
            self.transactions[transaction_id] = dict(status="prepared", expires_at=None, pulse_count=0,
                                                     reset=False, feedback_for=None)
            self.active_id = transaction_id
            return "模拟激光已就绪。"

        tx = self.transactions.get(transaction_id)
        if tx is None:
            raise Rejected("unknown_transaction", "找不到激光事务。")
        if name == "reset_laser_feedback" and (self.active_id == transaction_id and tx["status"] == "prepared"
                                                or self.active_id is None and tx["status"] == "released"):
            self._reset_feedback()
            tx["reset"] = True
            return "模拟 PIN20 已复位。"
        if self.active_id != transaction_id:
            raise Rejected("invalid_laser_state", "激光事务已结束或已撤销。")

        if name == "grant_laser_permit" and tx["status"] == "prepared":
            if type(params["require_press"]) is not bool:
                raise Rejected("invalid_parameter", "require_press 应为布尔值。")
            ttl = number(params["ttl_ms"], 50, 120000, "许可有效期 ms")
            if (self.signals["z_axis_fault"] or self.signals["spindle_fault"] or self.signals["spindle_running"]
                    or params["require_press"] and self.fault == "press_unconfirmed"):
                raise Rejected("interlock", "请求许可时有故障、主轴运行或压紧未确认。")
            now = monotonic()
            tx.update(status="permitted", deadline=now + ttl / 1000, revoke_at=now + 0.05,
                      expires_at=(datetime.now(timezone.utc) + timedelta(milliseconds=ttl)).isoformat())
            return "模拟许可已发放。"
        if (name == "trigger_laser" and self.laser_mode == "external_trigger" and tx["status"] == "permitted"
                and tx["reset"] and not self.signals["laser_done"] and tx["pulse_count"] == 0):
            self.signals["laser_start_pulse"] = True
            tx.update(status="triggered", pulse_count=1, pulse_end=monotonic() + 0.08)
            return "一次模拟脉冲已发出，等待该事务的新完成。"
        if name == "release_laser_permit" and (tx["status"] == "completed" or
                                                self.laser_mode == "software" and tx["status"] == "permitted"):
            self.active_id = None
            tx["status"] = "released"
            return "模拟许可已释放。"
        raise Rejected("invalid_laser_state", "当前模式或事务状态不接受此激光命令。")

"""复测已发布的第一阶段软件并保存逐项证据。只访问本机模拟服务与 SDK 测试模式。"""

import argparse
import ctypes
import hashlib
import json
import re
import shutil
import subprocess
import sys
import tempfile
import time
from contextlib import contextmanager
from ctypes import wintypes
from datetime import datetime, timezone
from pathlib import Path
from urllib.error import HTTPError
from urllib.request import ProxyHandler, Request, build_opener


FIRST_TACK = "L0-S1-W1-tack"


def require(condition, detail):
    if not condition:
        raise AssertionError(detail)


def write_json(path, data):
    path.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def file_hash(path):
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(block)
    return digest.hexdigest()


class Acceptance:
    def __init__(self, release, records):
        self.release = release
        self.records = records
        self.console = release / "windows/console/Processing.Simulator.exe"
        self.worker = release / "windows/laser-worker/Processing.Devices.Laser.Worker.exe"
        self.app = release / "windows/app/Processing.App.exe"
        self.job = release / "examples/jobs/valid-multi-window"
        self.profile = release / "examples/jobs/machine-01.json"
        self.config = release / "examples/engine/machine-01.simulation.json"
        self.results = []

    def case(self, name, action):
        try:
            detail = action()
            result = {"case": name, "status": "pass", "detail": detail}
        except Exception as error:
            result = {"case": name, "status": "fail", "detail": str(error)}
        self.results.append(result)
        print(f"{result['status']} {name} {result['detail']}", flush=True)
        return result["status"] == "pass"

    def skip(self, name, detail):
        self.results.append({"case": name, "status": "unverified", "detail": detail})
        print(f"unverified {name} {detail}", flush=True)

    def finish(self):
        write_json(self.records / "summary.json", {
            "checked_at_utc": datetime.now(timezone.utc).isoformat(),
            "release": str(self.release),
            "results": self.results
        })
        return int(any(result["status"] == "fail" for result in self.results))

    def command(self, name, *args, expected_exit=0):
        output = self.records / f"{name}.out"
        error = self.records / f"{name}.err"
        # 用文件保留部分输出。工作进程意外滞留时，继承的管道不会阻塞读取。
        with output.open("wb") as stdout, error.open("wb") as stderr:
            run = subprocess.run([str(self.console), *map(str, args)], cwd=self.release,
                                 stdout=stdout, stderr=stderr, timeout=50)
        if error.stat().st_size == 0:
            error.unlink()
        require(run.returncode == expected_exit, f"{name} 返回 {run.returncode}，预期 {expected_exit}。见输出文件。")
        return output.read_text(encoding="utf-8", errors="replace")

    def release_files(self):
        hashes = self.release / "SHA256SUMS.txt"
        entries = {}
        for line in hashes.read_text(encoding="utf-8-sig").splitlines():
            digest, relative = line.split("  ", 1)
            path = (self.release / relative).resolve()
            require(path.is_relative_to(self.release) and path.is_file() and path not in entries,
                    f"发布清单路径无效 {relative}")
            require(file_hash(path) == digest, f"发布文件哈希不匹配 {relative}")
            entries[path] = digest
        for path, machine in ((self.app, 0x8664), (self.console, 0x8664), (self.worker, 0x014c)):
            require(path in entries, f"发布缺少 {path.name}")
            with path.open("rb") as stream:
                require(stream.read(2) == b"MZ", f"{path.name} 缺少 PE 文件头")
                stream.seek(0x3c)
                stream.seek(int.from_bytes(stream.read(4), "little"))
                require(stream.read(4) == b"PE\0\0" and int.from_bytes(stream.read(2), "little") == machine,
                        f"{path.name} 的 PE 位数不符")
        return f"验证 {len(entries)} 个发布文件，主程序和控制台 x64、激光进程 x86。"

    def valid_job(self):
        stdout = self.command("validate-job", "validate-job", self.job, self.profile)
        require("10 个步骤" in stdout, "样包展开的工序数不符。")
        invalid = self.release / "examples/jobs/invalid-out-of-bounds"
        self.command("reject-out-of-bounds", "validate-job", invalid, self.profile, expected_exit=1)
        return "一层样包展开 10 个工序，超界样包拒绝。"

    def static_template(self):
        path = self.release / "examples/phase2-static/static-checklist.json"
        template = json.loads(path.read_text(encoding="utf-8"))
        allowed = {"io", "wait", "assert", "laser_verify", "spindle_verify"}
        require(template["execution"] == "manual_review" and template["axes_policy"] == "xyz_a_stationary" and
                template["field_authorization"] is None and {row["kind"] for row in template["checks"]} == allowed and
                all(row["result"] is None for row in template["checks"]), "静止轴模板的项目类型或默认状态不符。")
        self.command("static-template-is-not-job", "validate-job", path.parent, self.profile, expected_exit=1)
        return f"{len(template['checks'])} 项人工检查，XYZ/A 静止，常规加工包入口未接收此目录。"

    def simulate(self, name, *, config=None, job=None, options=(), expected_exit=0, x86=False):
        log = self.records / f"{name}.log"
        checkpoint = self.records / f"{name}.checkpoint.json"
        extra = ("--laser-worker", self.worker) if x86 else ()
        self.command(name, "simulate-job", job or self.job, self.profile, config or self.config,
                     "--log", log, "--checkpoint", checkpoint, *extra, *options, expected_exit=expected_exit)
        return log.read_text(encoding="utf-8"), json.loads(checkpoint.read_text(encoding="utf-8"))

    def full_layer(self, mode):
        config = self.config
        if mode == "external_trigger":
            settings = json.loads(config.read_text(encoding="utf-8-sig"))
            settings["laser"]["start_mode"] = mode
            config = self.records / "external-settings.json"
            write_json(config, settings)
        log, checkpoint = self.simulate(f"layer-{mode}", config=config, x86=True)
        require(checkpoint["status"] == "completed" and checkpoint["next_step_index"] == 10,
                "完整样包未确认 10 个工序。")
        phases = [[line.rsplit(" ", 1)[-1] for line in log.splitlines() if f"[{phase}]" in line]
                  for phase in ("激光许可有效", "激光加工中", "激光模拟完成")]
        require(len(phases[0]) == len(set(phases[0])) == 4 and phases[0] == phases[1] == phases[2],
                "激光工序未做到同一事务一次授权、一次运行、一次完成。")
        expected_pulses = 4 if mode == "external_trigger" else 0
        require(log.count("外触发一次") == expected_pulses and log.count("全部模拟标刻动作完成") == 4,
                "外触发次数或 x86 模拟结果不匹配。")
        return f"已确认 10 个工序，4 个激光事务各授权并运行一次，OT0 模拟脉冲 {expected_pulses} 次。"

    def worker_check(self):
        stdout = self.command("laser-worker-check", "laser-worker-check", self.worker)
        replies = [json.loads(line) for line in stdout.splitlines()]
        states = {(row["command_id"], row["state"], row["duplicate"]) for row in replies}
        require({("run-tack", "completed", True), ("run-stop", "stopped", False),
                 ("run-expire", "unknown", False), ("run-disconnect", "unknown", False)} <= states,
                "停止、到期、断连和重放未返回预期状态。")
        return "独立连接停止、许可到期、运行时退出、重放原结果均已复现。"

    def make_timeout_fixture(self):
        fixture = self.records / "short-timeout-job"
        shutil.copytree(self.job, fixture)
        for relative, modify in (
            ("layers/0000/sheet-01.json", lambda root: root["windows"][0]["tack"].update(timeout_ms=1800)),
            ("manifest.json", lambda root: next(op for op in root["layers"][0]["operations"]
                                               if op["type"] == "mill").update(timeout_ms=1800)),
        ):
            path = fixture / relative
            data = json.loads(path.read_text(encoding="utf-8-sig"))
            modify(data)
            write_json(path, data)
        return fixture

    def fault_case(self, fault, status, detail, *, fixture=None, operation=None, external=False):
        config = self.records / "external-settings.json" if external else self.config
        log, checkpoint = self.simulate(f"fault-{fault}", config=config, job=fixture, x86=True,
                                        options=("--fault", fault), expected_exit=1)
        require(checkpoint["status"] == status and checkpoint["requires_review"] and detail in log,
                f"{fault} 的状态或原因不符。")
        if operation is not None:
            require(checkpoint["active_operation_id"] == operation, f"{fault} 推进到了非预期工序。")
        require("[模拟停止反馈]" in log, f"{fault} 缺少独立停止反馈。")
        return f"{status}，{detail}，保留工序 {checkpoint['active_operation_id']}。"

    def stop_during_step(self):
        log, checkpoint = self.simulate("manual-stop", options=("--stop-at", FIRST_TACK), x86=True, expected_exit=1)
        require(checkpoint["status"] == "stopped" and checkpoint["requires_review"] and
                checkpoint["active_operation_id"] == FIRST_TACK and checkpoint["next_step_index"] == 1 and
                "[请求停止]" in log and "[模拟停止反馈]" in log, "工序内停止未保留待核对状态。")
        return "首个点阵停止，停止反馈与工序结果分别记录，已确认边界仍为 1。"

    def duplicate(self):
        log, checkpoint = self.simulate("duplicate-request", options=("--fault", "DuplicateRequest"), x86=True)
        require(checkpoint["next_step_index"] == 10 and "[重复请求]" in log and
                log.count("[激光模拟完成]") == 4, "重复命令影响完成状态。")
        return "引擎重放命令返回原结果，4 个激光事务只各完成一次。"

    def sdk_preflight(self):
        reply = json.loads(self.command("sdk-preflight", "laser-diagnose", "sdk-test", self.worker, expected_exit=1))
        report = reply["report"]
        require(reply["state"] == "failed" and not report["calls"] and "EzCad2.exe" in report["problem"],
                "配套目录缺失时未在调用 SDK 之前失败。")
        return "缺少 EZCAD2 配套目录，诊断有明确失败结果，未调用 Initial2。"

    def sdk_busy(self):
        with sdk_mutex():
            reply = json.loads(self.command("sdk-busy", "laser-diagnose", "sdk-test", self.worker, expected_exit=1))
        report = reply["report"]
        require(reply["state"] == "failed" and not report["calls"] and "已有激光 SDK 诊断在运行" in report["problem"],
                "占用时未拒绝第二次 SDK 会话。")
        return "同一 SDK 会话互斥，占用时拒绝装载。"

    def sdk_test(self, source, template):
        with tempfile.TemporaryDirectory(prefix="sdk-offline-", dir=self.records) as work:
            scratch = Path(work).resolve()
            require(scratch.parent == self.records, "隔离副本路径无效。")
            shutil.copytree(source, scratch, dirs_exist_ok=True)
            for path in self.worker.parent.iterdir():
                if path.is_file():
                    shutil.copy2(path, scratch)
            local_template = scratch / "diagnostic-template.ezd"
            shutil.copy2(template, local_template)
            result = json.loads(self.command("sdk-test", "laser-diagnose", "sdk-test", scratch / self.worker.name,
                                             "--template", local_template))
        report = result["report"]
        calls = {call["name"]: call["return_code"] for call in report["calls"]}
        require(result["state"] == "completed" and report["complete"] and report["input_word"] is None and
                calls.get("lmc1_Initial2") == calls.get("lmc1_LoadEzdFile") == calls.get("lmc1_Close") == 0 and
                report["preview"]["released"], "离线 SDK 未完成装载、初始化、预览或关闭。")
        return "使用隔离副本调用 Initial2(..., 1)，完成模板加载、位图释放和 SDK 关闭。"

    def cnc_software(self):
        with MockService(self, "cnc-software", "--mode", "mock") as api:
            first = api.get("status")
            tx = {"transaction_id": "software-01"}
            api.apply("prepare_laser", **tx)
            api.apply("grant_laser_permit", **tx, ttl_ms=4000, require_press=True)
            granted = api.transaction(tx)
            require(granted["permit_valid"] and granted["pulse_count"] == 0, "软件许可状态不符。")
            require(api.submit("trigger_laser", **tx)["code"] == "invalid_laser_state", "软件启动接受了 OT0 触发。")
            api.apply("release_laser_permit", **tx)
            ended = api.transaction(tx)
            last = api.get("status")
            require(ended["status"] == "released" and not ended["permit_valid"] and
                    ended["pulse_count"] == 0 and not signal(last, "laser_start_pulse"), "软件路径出现 OT0 脉冲。")
            require(first["machine"]["position_mm"] == last["machine"]["position_mm"], "假服务测试改变了机床位置。")
            self.command("cnc-snapshot-mock", "cnc-snapshot", api.address, "--mock")
        return "假服务软件模式许可及释放通过，OT0 禁用，发布控制台成功读取回环状态。"

    def cnc_external(self):
        with MockService(self, "cnc-external", "--mode", "mock", "--laser-mode", "external_trigger") as api:
            for index in (1, 2):
                tx = {"transaction_id": f"external-{index:02}"}
                tag = f"start-{index}"
                api.apply("prepare_laser", **tx)
                require(api.transaction(tx)["status"] == "prepared", "未取得就绪状态。")
                require(api.submit("trigger_laser", **tx)["status"] == "rejected", "未许可触发被接受。")
                api.apply("reset_laser_feedback", **tx)
                require(not api.transaction(tx)["pin20_high"], "触发前 PIN20 未复位。")
                api.apply("grant_laser_permit", **tx, ttl_ms=4000, require_press=True)
                require(api.transaction(tx)["permit_valid"], "外触发许可未生效。")
                api.apply("trigger_laser", command_id=tag, **tx)
                require(api.apply("trigger_laser", command_id=tag, **tx)["duplicate"], "同 ID 未复用触发结果。")
                require(api.submit("trigger_laser", **tx)["status"] == "rejected", "同事务接受第二次触发。")
                completed = api.wait_transaction(tx, "completed")
                require(completed["pulse_count"] == 1 and completed["pin20_high"] and
                        completed["feedback_for"] == tx["transaction_id"], "完成信号未关联本次事务。")
                api.apply("release_laser_permit", **tx)
                api.apply("reset_laser_feedback", **tx)
                ended = api.transaction(tx)
                require(ended["status"] == "released" and not ended["permit_valid"] and not ended["pin20_high"],
                        "结束未撤销许可或未复位 PIN20。")
        return "两笔独立事务完成就绪、许可、一次脉冲、本次反馈和结束复位。"

    def cnc_feedback_fault(self, fault):
        with MockService(self, f"cnc-{fault}", "--mode", "mock", "--laser-mode", "external_trigger",
                         "--mock-fault", fault) as api:
            tx = {"transaction_id": "fault-01"}
            api.apply("prepare_laser", **tx)
            api.apply("reset_laser_feedback", **tx)
            api.apply("grant_laser_permit", **tx, ttl_ms=1000, require_press=True)
            api.apply("trigger_laser", **tx)
            status = "revoked" if fault == "interlock_revoked" else "expired"
            ended = api.wait_transaction(tx, status)
            require(not ended["permit_valid"] and ended["pulse_count"] == 1 and
                    ended["feedback_for"] != tx["transaction_id"], "异常事务出现有效完成。")
            if fault == "stale_feedback":
                require(ended["feedback_for"] == "previous-transaction", "未观察到旧事件。")
            api.apply("stop")
            current = api.get("status")
            require(not signal(current, "laser_start_pulse") and not signal(current, "laser_done"),
                    "模拟停止后信号未复位。")
        return f"事务为 {status}，未将旧反馈、缺失反馈或撤销当作完成。"

    def cnc_read_only(self):
        with MockService(self, "cnc-read-only", "--mode", "read_only") as api:
            status = api.get("status")
            require(not status["machine"]["connected"] and not any(status["capabilities"].values()),
                    "开发机只读服务处于意外状态。")
            require(api.submit("stop")["code"] == "read_only", "开发机只读端接受写命令。")
            stdout = self.command("cnc-snapshot-read-only", "cnc-snapshot", api.address, expected_exit=1)
            report = json.loads(stdout)
            require(report["status"]["mode"] == "read_only" and report["signal_qualities"] == {"unmapped": 30},
                    "未正确区分服务在线、控制器断连和未映射。")
        return "开发机服务在线，控制器不可用，30 条端子未映射，只读端拒绝命令。"


class MockService:
    def __init__(self, acceptance, name, *args):
        self.log = acceptance.records / f"{name}.http.jsonl"
        self.output = acceptance.records / f"{name}.service.txt"
        self.args = [sys.executable, "-B", "-X", "utf8", str(acceptance.release / "linuxcnc-service/main.py"),
                     "--port", "0", *args]
        self.opener = build_opener(ProxyHandler({}))
        self.counter = 0

    def __enter__(self):
        with self.output.open("wb") as log:
            self.process = subprocess.Popen(self.args, stdin=subprocess.DEVNULL, stdout=log, stderr=subprocess.STDOUT)
        try:
            deadline = time.monotonic() + 6
            while time.monotonic() < deadline and self.process.poll() is None:
                match = re.search(r"http://127\.0\.0\.1:\d+/", self.output.read_text(encoding="utf-8", errors="replace"))
                if match:
                    self.address = match.group()
                    self.service_id = self.get("health")["service_id"]
                    return self
                time.sleep(0.04)
            raise RuntimeError(f"回环服务未启动。查看 {self.output.name}。")
        except BaseException:
            self.__exit__()
            raise

    def __exit__(self, *_):
        if self.process.poll() is None:
            self.process.terminate()
            self.process.wait(timeout=5)

    def get(self, path):
        return self.request(path)

    def submit(self, name, command_id=None, **params):
        self.counter += 1
        body = dict(service_id=self.service_id, command_id=command_id or f"cmd-{self.counter:02}",
                    name=name, parameters=params)
        return self.request("commands", body)["result"]

    def apply(self, name, **params):
        result = self.submit(name, **params)
        require(result["status"] == "applied", f"{name} 被拒绝。{result['message']}")
        return result

    def transaction(self, params):
        return self.get("laser/" + params["transaction_id"])["transaction"]

    def wait_transaction(self, params, status):
        deadline = time.monotonic() + 4
        while time.monotonic() < deadline:
            transaction = self.transaction(params)
            if transaction["status"] == status:
                return transaction
            time.sleep(0.05)
        raise AssertionError(f"事务未到达 {status}。最后状态 {transaction['status']}。")

    def request(self, path, body=None):
        request = Request(self.address + "api/v1/" + path)
        if body is not None:
            request.data = json.dumps(body).encode("utf-8")
            request.add_header("Content-Type", "application/json")
        try:
            with self.opener.open(request, timeout=3) as response:
                status, document = response.status, json.load(response)
        except HTTPError as error:
            with error:
                status, document = error.code, json.load(error)
        with self.log.open("a", encoding="utf-8") as stream:
            stream.write(json.dumps(dict(path=path, request=body, http=status, response=document),
                                    ensure_ascii=False) + "\n")
        require(status == 200, f"{path} 返回 HTTP {status}。")
        return document


def signal(status, name):
    return next(item["value"] for item in status["signals"] if item["name"] == name)


@contextmanager
def sdk_mutex():
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.CreateMutexW.argtypes = (ctypes.c_void_p, wintypes.BOOL, wintypes.LPCWSTR)
    kernel.CreateMutexW.restype = wintypes.HANDLE
    kernel.WaitForSingleObject.argtypes = (wintypes.HANDLE, wintypes.DWORD)
    kernel.WaitForSingleObject.restype = wintypes.DWORD
    kernel.ReleaseMutex.argtypes = (wintypes.HANDLE,)
    kernel.CloseHandle.argtypes = (wintypes.HANDLE,)
    handle = kernel.CreateMutexW(None, False, r"Global\Processing.Ezcad2.Sdk")
    if not handle:
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        require(kernel.WaitForSingleObject(handle, 0) in (0, 0x80), "SDK 会话当前已有其他持有者。")
        try:
            yield
        finally:
            kernel.ReleaseMutex(handle)
    finally:
        kernel.CloseHandle(handle)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("release", type=Path)
    parser.add_argument("--records", type=Path, help="新建结果目录，默认使用发布目录内的 records")
    parser.add_argument("--sdk-directory", type=Path, help="选填 EZCAD2 目录，用于有人值守的隔离副本离线复测")
    parser.add_argument("--sdk-template", type=Path, help="选填测试模式使用的 .ezd")
    args = parser.parse_args()
    if sys.platform != "win32" or bool(args.sdk_directory) != bool(args.sdk_template):
        parser.error("在 Windows 运行。离线 SDK 目录和模板须同时指定。")
    release = args.release.resolve()
    records = (args.records or release / "records").resolve()
    records.mkdir(parents=True)
    checks = Acceptance(release, records)
    if not checks.case("release-files", checks.release_files):
        return checks.finish()
    checks.case("job-validation", checks.valid_job)
    checks.case("static-template", checks.static_template)
    checks.case("software-layer", lambda: checks.full_layer("software"))
    checks.case("external-layer", lambda: checks.full_layer("external_trigger"))
    checks.case("x86-worker", checks.worker_check)
    fixture = checks.make_timeout_fixture()
    for fault, status, detail, operation, external in (
        ("LaserMissingSdkFeedback", "unknown", "工序超时", FIRST_TACK, False),
        ("LaserStalePin20", "unknown", "工序超时", FIRST_TACK, True),
        ("LaserPermitRevoked", "unknown", "许可已撤销", FIRST_TACK, False),
        ("SpindleFault", "failed", "主轴故障", "L0-mill", False),
        ("SpindleNotAtSpeed", "unknown", "工序超时", "L0-mill", False),
        ("ZAxisFault", "failed", "Z 轴故障", "L0-S1-W1-motion", False),
    ):
        checks.case(fault, lambda: checks.fault_case(fault, status, detail, fixture=fixture,
                                                     operation=operation, external=external))
    checks.case("manual-stop", checks.stop_during_step)
    checks.case("duplicate-request", checks.duplicate)
    checks.case("linuxcnc-software", checks.cnc_software)
    checks.case("linuxcnc-external", checks.cnc_external)
    for fault in ("stale_feedback", "missing_feedback", "interlock_revoked"):
        checks.case("linuxcnc-" + fault, lambda: checks.cnc_feedback_fault(fault))
    checks.case("linuxcnc-read-only", checks.cnc_read_only)
    checks.case("sdk-preflight", checks.sdk_preflight)
    checks.case("sdk-busy", checks.sdk_busy)
    if args.sdk_directory:
        checks.case("sdk-test", lambda: checks.sdk_test(args.sdk_directory, args.sdk_template))
    else:
        checks.skip("sdk-test", "未提供用于离线复制的 SDK 和模板。")
    checks.skip("field-linuxcnc", "需现场上位机和工控机取得当前只读快照。")
    checks.skip("field-lmc", "待独立禁光方式确认后进行现场诊断。")
    return checks.finish()


if __name__ == "__main__":
    raise SystemExit(main())

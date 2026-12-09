"""版本 1 的回环 HTTP 协议。命令处理和结果登记共用一把锁。"""

import json
import threading
from datetime import datetime, timezone
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from uuid import uuid4

from mock import COMMANDS, ID, Rejected


VERSION = 1
BASE = "/api/v1/"
MAX_BODY_BYTES = 8192
MAX_COMMANDS = 16384


def timestamp() -> str:
    return datetime.now(timezone.utc).isoformat()


class ProtocolFailure(Exception):
    def __init__(self, status: int, code: str, message: str):
        super().__init__(message)
        self.status, self.code = status, code


class ControllerService:
    def __init__(self, backend):
        self.backend = backend
        self.service_id = uuid4().hex
        self.lock = threading.RLock()
        self.commands = {}

    def header(self) -> dict:
        return {"protocol_version": VERSION, "service_id": self.service_id}

    def metadata(self) -> dict:
        return {**self.header(), "mode": self.backend.mode, "laser_mode": self.backend.laser_mode,
                "capabilities": self.backend.capabilities}

    def status(self) -> dict:
        with self.lock:
            return {**self.metadata(), **self.backend.snapshot(), "sampled_at": timestamp()}

    def submit(self, body) -> dict:
        if not isinstance(body, dict) or set(body) != {"service_id", "command_id", "name", "parameters"}:
            raise ProtocolFailure(400, "invalid_command", "命令请求字段不完整。")
        command_id, name, params = body["command_id"], body["name"], body["parameters"]
        if (not isinstance(command_id, str) or not ID.fullmatch(command_id) or
                not isinstance(name, str) or not isinstance(params, dict)):
            raise ProtocolFailure(400, "invalid_command", "命令 ID、名称或参数对象无效。")
        if body["service_id"] != self.service_id:
            raise ProtocolFailure(409, "service_changed", "服务实例已变更。请读取当前状态并核对原命令结果。")

        fingerprint = json.dumps([name, params], sort_keys=True, allow_nan=False)
        with self.lock:
            previous = self.commands.get(command_id)
            if previous is not None:
                previous_fingerprint, result = previous
                if previous_fingerprint != fingerprint:
                    raise ProtocolFailure(409, "command_conflict", "同一命令 ID 已用于其它命令。")
                return {**self.header(), "result": {**result, "duplicate": True}}
            if len(self.commands) >= MAX_COMMANDS:
                raise ProtocolFailure(503, "ledger_full", "当前服务实例的命令记录已满。")

            try:
                if name not in COMMANDS:
                    raise Rejected("unknown_command", "未知命令。")
                if not self.backend.capabilities["command"]:
                    raise Rejected("read_only", "现场服务处于只读模式。")
                message = self.backend.execute(name, params)
                status, code = "applied", "ok"
            except Rejected as rejection:
                status, code, message = "rejected", rejection.code, str(rejection)
            result = dict(command_id=command_id, name=name, status=status, code=code, message=message,
                          from_simulation=self.backend.mode == "mock", duplicate=False, recorded_at=timestamp())
            self.commands[command_id] = (fingerprint, result)
            return {**self.header(), "result": result}

    def query(self, resource: str, resource_id: str) -> dict:
        if not ID.fullmatch(resource_id):
            raise ProtocolFailure(400, "invalid_id", "资源 ID 格式无效。")
        with self.lock:
            if resource == "commands" and resource_id in self.commands:
                return {**self.header(), "result": self.commands[resource_id][1]}
            if resource == "signals":
                signal = next((item for item in self.backend.snapshot()["signals"] if item["name"] == resource_id), None)
                if signal is None:
                    raise ProtocolFailure(404, "unknown_signal", "这个语义信号未登记。")
                if signal["quality"] == "unmapped":
                    raise ProtocolFailure(404, "signal_unmapped", "这个信号尚无已核对的读取映射。")
                return {**self.header(), "signal": signal}
            if resource == "laser" and self.backend.mode == "mock":
                self.backend.advance()
                tx = self.backend.transaction(resource_id)
                if tx is not None:
                    return {**self.header(), "transaction": tx}
        raise ProtocolFailure(404, "not_found", "当前服务实例没有这项记录。")


class LocalHttpServer(ThreadingHTTPServer):
    daemon_threads = True

    def __init__(self, port: int, service: ControllerService):
        self.service = service
        super().__init__(("127.0.0.1", port), RequestHandler)

    def get_request(self):
        connection, address = super().get_request()
        connection.settimeout(3)
        return connection, address


class RequestHandler(BaseHTTPRequestHandler):
    def do_GET(self) -> None:
        self._handle(self._get)

    def do_POST(self) -> None:
        self._handle(self._post)

    def _handle(self, dispatch) -> None:
        service = self.server.service
        try:
            host = self.headers.get("Host", "")
            # 只接受回环目标。Windows 端实际端口可由 SSH 转发重映射。
            if (not host.startswith("127.0.0.1:") or not host.removeprefix("127.0.0.1:").isdigit()
                    or self.headers.get("Origin") is not None):
                raise ProtocolFailure(403, "local_only", "仅接受回环客户端请求。")
            self._reply(200, dispatch(service))
        except ProtocolFailure as error:
            self._reply(error.status, {**service.header(), "code": error.code, "message": str(error)})
        except (UnicodeError, ValueError, RecursionError):
            self._reply(400, {**service.header(), "code": "invalid_json", "message": "JSON 请求无效。"})
        except (TimeoutError, BrokenPipeError, ConnectionResetError):
            return

    def _get(self, service: ControllerService) -> dict:
        if self.path == BASE + "health":
            return service.metadata()
        if self.path == BASE + "status":
            return service.status()
        for resource in ("commands", "signals", "laser"):
            prefix = BASE + resource + "/"
            if self.path.startswith(prefix):
                return service.query(resource, self.path.removeprefix(prefix))
        raise ProtocolFailure(404, "not_found", "未知协议路径。")

    def _post(self, service: ControllerService) -> dict:
        if self.path != BASE + "commands":
            raise ProtocolFailure(404, "not_found", "未知协议路径。")
        if self.headers.get_content_type() != "application/json" or self.headers.get("Transfer-Encoding"):
            raise ProtocolFailure(415, "unsupported_body", "命令请求需要定长 application/json。")
        raw_length = self.headers.get("Content-Length", "")
        if not raw_length.isdecimal() or len(raw_length) > 5 or not 0 < int(raw_length) <= MAX_BODY_BYTES:
            raise ProtocolFailure(400, "invalid_length", "命令请求长度无效。")
        return service.submit(json.loads(self.rfile.read(int(raw_length)).decode("utf-8")))

    def _reply(self, status: int, value: dict) -> None:
        payload = json.dumps(value, ensure_ascii=False, allow_nan=False).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(payload)))
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        self.wfile.write(payload)

    def log_message(self, format: str, *args) -> None:
        # 状态轮询不逐条打印，避免淹没服务启动和诊断输出。
        pass

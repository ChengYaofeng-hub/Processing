"""启动工控机上的 LinuxCNC 回环通信服务。"""

import argparse
import sys
from pathlib import Path

from mock import MockBackend
from protocol import ControllerService, LocalHttpServer
from readonly import ReadOnlyBackend
from signals import load_map


def main() -> int:
    parser = argparse.ArgumentParser(description="LinuxCNC 回环通信服务")
    parser.add_argument("--mode", choices=("mock", "read_only"), help="显式选择模拟或现场只读")
    parser.add_argument("--port", type=int, default=8765, help="回环端口，0 表示自动分配")
    parser.add_argument("--ini", type=Path, help="选填，现场 INI 路径，用于读取 NML_FILE")
    parser.add_argument("--signal-map", type=Path, help="选填，现场已核对的只读 HAL 映射 JSON")
    parser.add_argument("--laser-mode", choices=("software", "external_trigger"))
    parser.add_argument("--mock-fault", choices=("disconnected", "press_unconfirmed", "interlock_revoked",
                                                 "stale_feedback", "missing_feedback"))
    options = parser.parse_args()
    if options.mode is None:
        parser.print_help()
        return 0
    if not 0 <= options.port <= 65535:
        parser.error("端口须在 0 至 65535 范围内。")
    if options.mode == "read_only" and (options.laser_mode or options.mock_fault):
        parser.error("激光模式和故障选项仅供模拟使用。")
    if options.mode == "mock" and (options.ini or options.signal_map):
        parser.error("现场 INI 和信号映射用于只读模式。")
    if options.ini is not None and not options.ini.is_file():
        parser.error("指定的现场 INI 文件不存在。")

    try:
        backend = MockBackend(options.laser_mode or "software", options.mock_fault) if options.mode == "mock" else (
            ReadOnlyBackend(load_map(options.signal_map), options.ini.resolve() if options.ini else None)
        )
        with LocalHttpServer(options.port, ControllerService(backend)) as server:
            print(f"LinuxCNC 回环服务 {options.mode} http://127.0.0.1:{server.server_port}/", flush=True)
            server.serve_forever()
    except KeyboardInterrupt:
        return 0
    except (OSError, ValueError) as error:
        print(f"LinuxCNC 服务启动失败。{error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

"""Windows에서 검증된 전용 콘솔에만 Ctrl+C를 보낸다."""

import ctypes
import sys
import time


def main():
    launcher, batch, java = map(int, sys.argv[1:])
    api = ctypes.windll.kernel32
    api.FreeConsole()
    if not api.AttachConsole(launcher):
        return 1
    try:
        clients = (ctypes.c_ulong * 8)()
        count = api.GetConsoleProcessList(clients, len(clients))
        if count != 4 or set(clients[:count]) != {api.GetCurrentProcessId(), launcher, batch, java}:
            return 2
        if not api.SetConsoleCtrlHandler(None, 1) or not api.GenerateConsoleCtrlEvent(0, 0):
            return 3
        time.sleep(1)
        return 0
    finally:
        api.FreeConsole()


if __name__ == "__main__":
    sys.exit(main())

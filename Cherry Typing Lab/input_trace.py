"""Short, explicitly armed keyboard traces for the local typing lab."""

import ctypes as c
from ctypes import wintypes as w
import json
import math
import re
import threading
import time


TRACE_SECONDS = 25
LEASE_SECONDS = 2
MAX_EVENTS = 3500
WM_INPUT = 0x00FF
WM_CLOSE = 0x0010
WM_DESTROY = 0x0002
RID_INPUT = 0x10000003
RIDI_DEVICENAME = 0x20000007
RIDEV_INPUTSINK = 0x00000100
WNDPROC = c.WINFUNCTYPE(c.c_ssize_t, w.HWND, w.UINT, w.WPARAM, w.LPARAM)
SCAN_CODES = {
    **dict(zip(range(0x10, 0x1A), ("KeyQ", "KeyW", "KeyE", "KeyR", "KeyT", "KeyY", "KeyU", "KeyI", "KeyO", "KeyP"))),
    **dict(zip(range(0x1E, 0x27), ("KeyA", "KeyS", "KeyD", "KeyF", "KeyG", "KeyH", "KeyJ", "KeyK", "KeyL"))),
    **dict(zip(range(0x2C, 0x33), ("KeyZ", "KeyX", "KeyC", "KeyV", "KeyB", "KeyN", "KeyM"))),
    0x0E: "Backspace", 0x0F: "Tab", 0x1C: "Enter", 0x1D: "ControlLeft",
    0x27: "Semicolon", 0x2A: "ShiftLeft", 0x36: "ShiftRight", 0x38: "AltLeft", 0x39: "Space", 0x43: "F9",
}
EXTENDED_CODES = {
    0x53: "Delete", 0x1D: "ControlRight", 0x38: "AltRight", 0x1C: "NumpadEnter",
}
TRACE_CODES = frozenset(SCAN_CODES.values()) | frozenset(EXTENDED_CODES.values())
INPUT_TYPES = frozenset(("insertText", "deleteContentBackward", "deleteContentForward",
                         "insertLineBreak", "insertCompositionText"))
MODEL_EDITS = frozenset(("correction", "completion"))


def clock_ms():
    return time.perf_counter() * 1000


class WindowClass(c.Structure):
    _fields_ = [
        ("style", w.UINT), ("proc", WNDPROC), ("class_extra", c.c_int),
        ("window_extra", c.c_int), ("instance", w.HINSTANCE), ("icon", w.HANDLE),
        ("cursor", w.HANDLE), ("background", w.HANDLE), ("menu", w.LPCWSTR),
        ("name", w.LPCWSTR),
    ]


class RawInputDevice(c.Structure):
    _fields_ = [("page", w.USHORT), ("usage", w.USHORT), ("flags", w.DWORD), ("target", w.HWND)]


class RawInputHeader(c.Structure):
    _fields_ = [("type", w.DWORD), ("size", w.DWORD), ("device", w.HANDLE), ("parameter", w.WPARAM)]


class RawKeyboard(c.Structure):
    _fields_ = [("scan", w.USHORT), ("flags", w.USHORT), ("reserved", w.USHORT),
                ("virtual_key", w.USHORT), ("message", w.UINT), ("extra", w.ULONG)]


class KeyboardPacket(c.Structure):
    _fields_ = [("header", RawInputHeader), ("keyboard", RawKeyboard)]


user32 = c.WinDLL("user32", use_last_error=True)
kernel32 = c.WinDLL("kernel32", use_last_error=True)


def windows_api(library, name, result, *arguments):
    function = getattr(library, name)
    function.argtypes = arguments
    function.restype = result
    return function


foreground_window = windows_api(user32, "GetForegroundWindow", w.HWND)
module_handle = windows_api(kernel32, "GetModuleHandleW", w.HMODULE, w.LPCWSTR)
register_class = windows_api(user32, "RegisterClassW", w.ATOM, c.POINTER(WindowClass))
unregister_class = windows_api(user32, "UnregisterClassW", w.BOOL, w.LPCWSTR, w.HINSTANCE)
create_window = windows_api(user32, "CreateWindowExW", w.HWND, w.DWORD, w.LPCWSTR, w.LPCWSTR,
                            w.DWORD, c.c_int, c.c_int, c.c_int, c.c_int,
                            w.HWND, w.HMENU, w.HINSTANCE, c.c_void_p)
destroy_window = windows_api(user32, "DestroyWindow", w.BOOL, w.HWND)
default_proc = windows_api(user32, "DefWindowProcW", c.c_ssize_t, w.HWND, w.UINT, w.WPARAM, w.LPARAM)
register_raw = windows_api(user32, "RegisterRawInputDevices", w.BOOL,
                           c.POINTER(RawInputDevice), w.UINT, w.UINT)
read_raw = windows_api(user32, "GetRawInputData", w.UINT, w.HANDLE, w.UINT, c.c_void_p,
                       c.POINTER(w.UINT), w.UINT)
device_info = windows_api(user32, "GetRawInputDeviceInfoW", w.UINT, w.HANDLE, w.UINT,
                          c.c_void_p, c.POINTER(w.UINT))
get_message = windows_api(user32, "GetMessageW", w.BOOL, c.POINTER(w.MSG), w.HWND, w.UINT, w.UINT)
dispatch_message = windows_api(user32, "DispatchMessageW", c.c_ssize_t, c.POINTER(w.MSG))
post_message = windows_api(user32, "PostMessageW", w.BOOL, w.HWND, w.UINT, w.WPARAM, w.LPARAM)
post_quit = windows_api(user32, "PostQuitMessage", None, c.c_int)


class RawWindow:
    def __init__(self, trace):
        self.trace = trace
        self.window = None
        self.ready = threading.Event()
        self.error = None
        self.sources = {}
        self.thread = threading.Thread(target=self.run, name="CHERRY raw input trace", daemon=True)

    def start(self):
        self.thread.start()
        if not self.ready.wait(2):
            raise OSError("The raw keyboard listener did not start.")
        if self.error:
            raise self.error

    def close(self):
        if self.window:
            post_message(self.window, WM_CLOSE, 0, 0)
        self.thread.join(timeout=2)

    def source(self, handle):
        if handle not in self.sources:
            name = c.create_unicode_buffer(512)
            size = w.UINT(len(name))
            found = device_info(handle, RIDI_DEVICENAME, name, c.byref(size))
            path = name.value.lower() if found != 0xFFFFFFFF else ""
            collection = re.search(r"&col([0-9a-f]{2})", path)
            self.sources[handle] = (collection[1] if collection else "keyboard") if "vid_046a&pid_01b2" in path else None
        return self.sources[handle]

    def receive(self, raw_handle, received):
        if not self.trace.in_scope():
            return
        packet = KeyboardPacket()
        size = w.UINT(c.sizeof(packet))
        copied = read_raw(raw_handle, RID_INPUT, c.byref(packet), c.byref(size), c.sizeof(RawInputHeader))
        if copied < c.sizeof(KeyboardPacket) or copied == 0xFFFFFFFF or packet.header.type != 1:
            return
        keyboard = packet.keyboard
        code = (EXTENDED_CODES if keyboard.flags & 2 else SCAN_CODES).get(keyboard.scan)
        source = self.source(packet.header.device) if code else None
        if source and code:
            self.trace.record("raw", received, event="up" if keyboard.flags & 1 else "down",
                              code=code, scan=keyboard.scan, flags=keyboard.flags, collection=source)

    def run(self):
        @WNDPROC
        def procedure(window, message, wp, lp):
            if message == WM_INPUT:
                self.receive(lp, clock_ms())
            elif message == WM_CLOSE:
                destroy_window(window)
                return 0
            elif message == WM_DESTROY:
                post_quit(0)
                return 0
            return default_proc(window, message, wp, lp)

        instance = module_handle(None)
        name = f"CherryTypingTrace_{threading.get_ident()}"
        registered = False
        try:
            cls = WindowClass(proc=procedure, instance=instance, name=name)
            if not register_class(c.byref(cls)):
                raise c.WinError(c.get_last_error())
            registered = True
            self.window = create_window(0, name, "", 0, 0, 0, 0, 0, c.c_void_p(-3), None, instance, None)
            if not self.window:
                raise c.WinError(c.get_last_error())
            device = RawInputDevice(1, 6, RIDEV_INPUTSINK, self.window)
            if not register_raw(c.byref(device), 1, c.sizeof(RawInputDevice)):
                raise c.WinError(c.get_last_error())
            self.ready.set()
            message = w.MSG()
            while get_message(c.byref(message), None, 0, 0) > 0:
                dispatch_message(c.byref(message))
        except OSError as error:
            self.error = error
        finally:
            if self.window:
                destroy_window(self.window)
                self.window = None
            if registered:
                unregister_class(name, instance)
            self.ready.set()


class InputTrace:
    def __init__(self, destination):
        self.destination = destination
        self.lock = threading.Lock()
        self.listener = None
        self.window = None
        self.started = 0
        self.expires = 0
        self.lease = 0
        self.events = []
        self.testing = False
        self.completed_test = None

    def start(self, testing=False):
        with self.lock:
            if self.listener:
                raise OSError("A keyboard trace is already running.")
            self.window = foreground_window()
            if not self.window:
                raise OSError("Focus the Typing Lab window before starting a trace.")
            now = time.monotonic()
            self.started = clock_ms()
            self.testing = testing
            self.completed_test = None
            self.expires = now + TRACE_SECONDS
            self.lease = now + LEASE_SECONDS
            self.events = []
            self.listener = RawWindow(self)
            listener = self.listener
        try:
            listener.start()
        except OSError:
            self.stop()
            raise

    def in_scope(self):
        return self.listener is not None and time.monotonic() < min(self.expires, self.lease) and (
            foreground_window() == self.window
        )

    def record(self, source, timestamp, **fields):
        with self.lock:
            if self.listener and time.monotonic() < min(self.expires, self.lease) and len(self.events) < MAX_EVENTS:
                self.events.append(dict(source=source, ms=round(timestamp - self.started, 3), **fields))

    def browser_events(self, events):
        with self.lock:
            now = time.monotonic()
            if not self.listener or now >= min(self.expires, self.lease) or foreground_window() != self.window:
                return False
            self.lease = now + LEASE_SECONDS
        for event in events:
            if not isinstance(event, dict):
                continue
            kind, code, timestamp = event.get("event"), event.get("code"), event.get("ms")
            if not isinstance(timestamp, (int, float)) or not math.isfinite(timestamp):
                continue
            if not self.started - 100 <= timestamp <= clock_ms() + 100:
                continue
            if (kind in ("down", "up") and isinstance(code, str) and code in TRACE_CODES) or (
                kind == "input" and isinstance(code, str) and code in INPUT_TYPES
            ) or (
                kind == "edit" and isinstance(code, str) and code in MODEL_EDITS
            ) or (
                kind == "marker" and code == "miss"
            ):
                self.record("browser", timestamp, event=kind, code=code, repeat=event.get("repeat") is True)
        return True

    def expire(self):
        if self.listener and time.monotonic() >= min(self.expires, self.lease):
            self.stop()

    def stop(self):
        with self.lock:
            listener = self.listener
            if listener is None:
                return False
            self.listener = None
            self.window = None
            events = sorted(self.events, key=lambda event: event["ms"])
            testing = self.testing
            if testing:
                self.completed_test = dict(started=self.started, events=events)
        listener.close()
        if not testing:
            self.destination.write_text(json.dumps({"events": events}, indent=2), encoding="utf-8")
        return True

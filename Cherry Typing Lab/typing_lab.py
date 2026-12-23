import ctypes as c
from ctypes import wintypes as w
import json
import re
import secrets
import subprocess
import threading
import time
import webbrowser
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from input_trace import InputTrace, clock_ms
from typing_test import PROMPT, build_report

k = c.WinDLL("kernel32", use_last_error=True)
class Overlapped(c.Structure):
    _fields_ = [("internal", c.c_size_t), ("internal_high", c.c_size_t),
                ("offset", w.DWORD), ("offset_high", w.DWORD), ("event", w.HANDLE)]

def api(name, result, *arguments):
    fn = getattr(k, name)
    fn.restype = result
    fn.argtypes = arguments
    return fn

open_file = api("CreateFileW", w.HANDLE, w.LPCWSTR, w.DWORD, w.DWORD, c.c_void_p, w.DWORD, w.DWORD, w.HANDLE)
create_event = api("CreateEventW", w.HANDLE, c.c_void_p, w.BOOL, w.BOOL, w.LPCWSTR)
close = api("CloseHandle", w.BOOL, w.HANDLE)
read = api("ReadFile", w.BOOL, w.HANDLE, c.c_void_p, w.DWORD, c.POINTER(w.DWORD), c.POINTER(Overlapped))
write = api("WriteFile", w.BOOL, w.HANDLE, c.c_void_p, w.DWORD, c.POINTER(w.DWORD), c.POINTER(Overlapped))
result = api("GetOverlappedResult", w.BOOL, w.HANDLE, c.POINTER(Overlapped), c.POINTER(w.DWORD), w.BOOL)
wait = api("WaitForSingleObject", w.DWORD, w.HANDLE, w.DWORD)
cancel = api("CancelIoEx", w.BOOL, w.HANDLE, c.POINTER(Overlapped))

class Device:
    def __init__(self):
        interfaces = subprocess.check_output(
            ["pnputil", "/enum-interfaces", "/enabled", "/class",
             "{4D1E55B2-F16F-11CF-88CB-001111000030}"],
            creationflags=subprocess.CREATE_NO_WINDOW,
        ).decode("ascii", "ignore")
        paths = re.findall(r"\\\\\?\\HID#VID_046A&PID_01B2&Col04#[^\s]+", interfaces, re.I)
        if len(paths) != 1:
            raise OSError("Connect one CHERRY MX-LP 2.1 by USB.")
        path = paths[0]
        self.handle = open_file(path, 0xC0000000, 3, None, 3, 0x40000000, None)
        if self.handle == c.c_void_p(-1).value:
            raise c.WinError(c.get_last_error())

    def transfer(self, operation, payload, timeout=220, timing=None):
        buffer = (c.c_ubyte * len(payload)).from_buffer_copy(payload)
        transferred = w.DWORD()
        event = create_event(None, True, False, None)
        if not event:
            raise c.WinError(c.get_last_error())
        request = Overlapped(event=event)
        try:
            if not operation(self.handle, buffer, len(payload), c.byref(transferred), c.byref(request)):
                error = c.get_last_error()
                if error != 997:
                    raise c.WinError(error)
                waiting = clock_ms() if timing is not None else None
                wait_status = wait(event, timeout)
                if timing is not None:
                    timing.update(wait_status=wait_status, wait_ms=round(clock_ms() - waiting, 3))
                if wait_status != 0:
                    cancelling = clock_ms() if timing is not None else None
                    cancel(self.handle, c.byref(request))
                    completed = result(self.handle, c.byref(request), c.byref(transferred), True)
                    if timing is not None:
                        completion_error = None if completed else c.get_last_error()
                        timing.update(cancel_ms=round(clock_ms() - cancelling, 3),
                                      completion_error=completion_error)
                    return b""
                if not result(self.handle, c.byref(request), c.byref(transferred), False):
                    raise c.WinError(c.get_last_error())
            return bytes(buffer[:transferred.value])
        finally:
            close(event)

    def query(self, command, size=0, offset=0, payload=b"", *, traced=False):
        frame = bytearray(64)
        frame[0] = 4
        frame[3:7] = bytes([command, size, offset & 255, offset >> 8])
        frame[8:8+len(payload)] = payload
        # This CHERRY uses the vendor framing observed in CHERRY Utility.
        frame[7] = 0x55
        started = clock_ms()
        self.output_ms = None
        self.reply_ms = None
        self.reports_read = 0
        self.output_wait = {} if traced else None
        self.reply_waits = [] if traced else None
        try:
            written = self.transfer(write, frame, timing=self.output_wait)
        finally:
            self.output_ms = round(clock_ms() - started, 3)
        if not written:
            raise TimeoutError("USB write timed out")
        waiting = clock_ms()
        try:
            for _ in range(8):
                timing = {} if traced else None
                if traced:
                    self.reply_waits.append(timing)
                reply = self.transfer(read, bytes(64), timing=timing)
                if not reply:
                    return None
                self.reports_read += 1
                if len(reply) == len(frame) and reply[:4] == frame[:4] and reply[5:7] == frame[5:7]:
                    return reply
            return None
        finally:
            self.reply_ms = round(clock_ms() - waiting, 3)



ROOT = Path(__file__).resolve().parent
TABLE_SIZE = 378
LETTER_USAGES = frozenset(range(4, 30)) | {0x33}
RANK_COLORS = (bytes((255, 25, 82)), bytes((140, 50, 255)), bytes((6, 100, 170)))
OFF = bytes(3)
DIM_BACKGROUND = bytes((6, 4, 8))
PREVIEW_SECONDS = 8
LIVE_INTERVAL = 0.1
LIVE_TIMEOUT = 2
LIVE_WRITE_BUDGET = 3
COMPARE_SECONDS = 7
FIXED_KEYS = (20, 22, 7)
BACKUP = ROOT / ".lighting-preview-backup.json"
LOCK = threading.Lock()
ASSETS = {
    "/": ("index.html", "text/html; charset=utf-8"),
    "/prediction.js": ("prediction.js", "text/javascript; charset=utf-8"),
    "/keyboard.wasm": ("keyboard.wasm", "application/wasm"),
    "/model.bin": ("model.bin", "application/octet-stream"),
    "/words.bin": ("words.bin", "application/octet-stream"),
    "/guard.bin": ("guard.bin", "application/octet-stream"),
}


class Lighting:
    def __init__(self, trace=None):
        self.device = None
        self.mapping = {}
        self.trace = trace

    def trace_state(self, event, **fields):
        if self.trace and self.trace.listener:
            self.trace.record("lighting", clock_ms(), event=event, **fields)

    def request(self, command, size=0, offset=0, payload=b""):
        expected = (0x55, 0xFF) if command in (1, 2, 6, 0x0B) else (0x55,)
        attempts = 3 if command in (3, 5, 7, 0x0A) else 1
        for attempt in range(attempts):
            if attempt:
                time.sleep(0.01)
            if self.trace and self.trace.listener:
                started = clock_ms()
                reply = None
                try:
                    reply = self.device.query(command, size, offset, payload, traced=True)
                finally:
                    self.trace.record("led", started, command=f"{command:02x}", offset=offset,
                                      bytes=size, attempt=attempt+1, duration_ms=round(clock_ms() - started, 3),
                                      acknowledged=bool(reply and reply[7] in expected),
                                      output_ms=self.device.output_ms, reply_ms=self.device.reply_ms,
                                      reports_read=self.device.reports_read, output_wait=self.device.output_wait,
                                      reply_waits=self.device.reply_waits)
            else:
                reply = self.device.query(command, size, offset, payload)
            if reply and reply[7] in expected:
                return reply[8:8+size]
        raise OSError("The keyboard did not acknowledge the lighting command.")

    def connect(self):
        self.device = Device()
        if self.request(3, 8)[:2] != b"\xaa\x55":
            raise OSError("This CHERRY controller did not return the expected capabilities.")
        table = bytearray()
        for offset in range(0, TABLE_SIZE, 55):
            table.extend(self.request(7, min(55, TABLE_SIZE-offset), offset))
        self.mapping = {
            table[offset + 2]: offset
            for offset in range(0, TABLE_SIZE, 3)
            if table[offset:offset+2] == b"\x20\x00" and table[offset+2] in LETTER_USAGES
        }
        if self.mapping.keys() != LETTER_USAGES:
            raise OSError("The CHERRY key table does not contain all 26 letter positions.")

    def read_colors(self):
        return b"".join(self.request(0x0A, min(55, TABLE_SIZE-offset), offset)
                        for offset in range(0, TABLE_SIZE, 55))

    # The controller shows new colors at once. About 350 ms after the last write it
    # compares them with its stored profile and saves any difference, and saving stops
    # the key scan for 100 to 200 ms. Keep writing (see hold) while the colors differ,
    # and put the original back before stopping, so there is never anything to save.
    def set_colors(self, header, colors):
        for offset in range(0, TABLE_SIZE, 55):
            chunk = colors[offset:offset+55]
            self.request(0x0B, len(chunk), offset, chunk)
        self.request(6, len(header), 1, header)
        if self.request(5, 8, 1) != header or self.read_colors() != colors:
            raise OSError("The keyboard did not return the expected lighting settings.")

    def restore(self):
        backup = json.loads(BACKUP.read_text(encoding="utf-8"))
        header, colors = bytes.fromhex(backup["header"]), bytes.fromhex(backup["colors"])
        if len(header) != 8 or len(colors) != TABLE_SIZE:
            raise ValueError("The lighting backup is incomplete.")
        if self.request(5, 1, 0) != b"\x00":
            raise OSError("Run the demo with the CHERRY's first lighting profile selected.")
        if self.request(5, 8, 1) != header or self.read_colors() != colors:
            self.set_colors(header, colors)
        BACKUP.unlink()

    def save_original(self):
        if self.request(5, 1, 0) != b"\x00":
            raise OSError("Run the demo with the CHERRY's first lighting profile selected.")
        if BACKUP.exists():
            self.restore()
        header = self.request(5, 8, 1)
        backup = BACKUP.with_suffix(".tmp")
        backup.write_text(json.dumps({"header": header.hex(), "colors": self.read_colors().hex()}),
                          encoding="utf-8")
        backup.replace(BACKUP)
        return header

    def hold(self, frame):
        """Postpone the save by rewriting a color that is already showing."""
        offset = self.mapping[4]
        self.request(0x0B, 3, offset, bytes(frame[offset:offset+3]))

    def prediction_frame(self, usages, background=OFF):
        frame = bytearray(TABLE_SIZE)
        if background != OFF:
            for offset in self.mapping.values():
                frame[offset:offset+3] = background
        for usage, color in zip(usages, RANK_COLORS):
            if usage is not None:
                offset = self.mapping[usage]
                frame[offset:offset+3] = color
        return frame

    def set_prediction(self, usages, original_header, background=OFF):
        # Mode 8 is the CHERRY Utility Custom preset. Byte 4 selects its color bank.
        header = bytes((8, 4, original_header[2], original_header[3], 0)) + original_header[5:8]
        self.set_colors(header, self.prediction_frame(usages, background))

    def write_color(self, offset, color):
        try:
            self.request(0x0B, len(color), offset, color)
        except OSError:
            # A missing reply does not tell us whether the write took effect.
            self.trace_state("readback_start", offset=offset)
            applied = self.request(0x0A, len(color), offset) == color
            self.trace_state("readback_result", offset=offset, applied=applied)
            if not applied:
                self.request(0x0B, len(color), offset, color)

    def update_colors(self, previous, frame, match_diagnostic=False):
        # Match the diagnostic: each output report changes exactly one LED.
        changed = []
        for offset in range(0, TABLE_SIZE, 3):
            color = frame[offset:offset+3]
            if color != previous[offset:offset+3]:
                changed.append(offset)
        if match_diagnostic:
            # The diagnostic always sends three color writes and two reads.
            # Pad only during an explicit comparison run.
            unchanged = [offset for offset in range(0, TABLE_SIZE, 3)
                         if any(frame[offset:offset+3]) and offset not in changed]
            padding = unchanged or [0]
            changed.extend(padding[i % len(padding)] for i in range(3 - len(changed)))
        for offset in changed:
            self.write_color(offset, frame[offset:offset+3])
        if match_diagnostic:
            self.request(0x0A, 3, changed[0])
            self.request(0x0A, 3, changed[-1])

    def disconnect(self):
        if self.device:
            close(self.device.handle)
            self.device = None

    def preview(self, usages, seconds=PREVIEW_SECONDS):
        try:
            self.connect()
            header = self.save_original()
            try:
                self.set_prediction(usages, header)
                frame = self.prediction_frame(usages)
                until = time.monotonic() + seconds
                while time.monotonic() < until:
                    self.hold(frame)
                    time.sleep(LIVE_INTERVAL)
            finally:
                self.release()
        finally:
            self.disconnect()

    def release(self):
        """Restore over the open connection; reconnecting takes long enough to trigger a save."""
        try:
            if self.device and BACKUP.exists():
                self.restore()
        except (OSError, ValueError):
            self.trace_state("restore_failed", attempt=0)
        finally:
            self.disconnect()
        self.recover()

    def recover(self):
        if not BACKUP.exists():
            return
        for attempt in range(3):
            self.trace_state("restore_start", attempt=attempt+1)
            try:
                self.connect()
                self.restore()
                self.trace_state("restore_done")
                return
            except OSError:
                self.trace_state("restore_failed", attempt=attempt+1)
                if attempt == 2:
                    raise
                time.sleep(0.25)
            finally:
                self.disconnect()


class LiveLighting:
    def __init__(self, lighting):
        self.lighting = lighting
        self.frame = None
        self.slots = (None,) * len(RANK_COLORS)
        self.background = DIM_BACKGROUND

    def update(self, keys, match_diagnostic=False):
        if set(keys) == set(self.slots) - {None}:
            if match_diagnostic and self.frame is not None:
                self.lighting.update_colors(self.frame, self.frame, True)
            return
        retained = [key if key in keys else None for key in self.slots]
        incoming = iter([key for key in keys if key not in retained])
        slots = tuple(key if key is not None else next(incoming, None) for key in retained)
        try:
            if self.frame is None:
                self.lighting.trace_state("live_start")
                self.lighting.connect()
                header = self.lighting.save_original()
                self.lighting.set_prediction(slots, header, self.background)
                self.frame = self.lighting.prediction_frame(slots, self.background)
            else:
                # Move a color as a pair so a partial update never leaves
                # more than three keys lit. The next tick continues from
                # the colors actually applied, using the newest prediction.
                limited = list(self.slots)
                writes_left = LIVE_WRITE_BUDGET
                for rank, (old, new) in enumerate(zip(self.slots, slots)):
                    if old == new:
                        continue
                    cost = int(old is not None) + int(new is not None)
                    if cost <= writes_left:
                        limited[rank] = new
                        writes_left -= cost
                slots = tuple(limited)
                frame = self.lighting.prediction_frame(slots, self.background)
                self.lighting.update_colors(self.frame, frame, match_diagnostic)
                self.frame = frame
            self.slots = slots
        except (OSError, ValueError):
            self.lighting.trace_state("live_failed")
            self.stop()
            raise

    def fixed_colors(self, flip):
        if self.frame is None:
            self.update(FIXED_KEYS)
        frame = self.lighting.prediction_frame(FIXED_KEYS, self.background)
        color = bytes((140, 0, 0) if flip else (0, 60, 160))
        for key in FIXED_KEYS:
            offset = self.lighting.mapping[key]
            frame[offset:offset+3] = color
        self.lighting.update_colors(self.frame, frame, True)
        self.frame = frame

    def restore_rank_colors(self):
        if self.frame is not None:
            frame = self.lighting.prediction_frame(self.slots, self.background)
            self.lighting.update_colors(self.frame, frame, True)
            self.frame = frame

    def stop(self):
        self.frame = None
        self.slots = (None,) * len(RANK_COLORS)
        self.background = DIM_BACKGROUND
        self.lighting.release()

    def hold(self):
        if self.frame is None:
            return
        try:
            self.lighting.hold(self.frame)
        except OSError:
            self.lighting.trace_state("live_failed")
            self.stop()
            raise


class LightingQueue:
    def __init__(self, live):
        self.live = live
        self.lock = threading.Lock()
        self.finished = threading.Event()
        self.keys = ()
        self.expires = 0
        self.error = ""
        self.failures = 0
        self.retry_after = 0
        self.phase = ""
        self.phase_start = 0
        self.phase_ticks = 0
        self.thread = threading.Thread(target=self.run)

    def enqueue(self, keys):
        with self.lock:
            if self.error and keys:
                error = self.error
                self.error = ""
                raise OSError(error)
            self.keys = tuple(keys)
            self.expires = time.monotonic() + LIVE_TIMEOUT if keys else 0
            if not keys:
                self.error = ""
                self.failures = 0
                self.retry_after = 0
                self.phase = ""

    def keepalive(self):
        with self.lock:
            if self.error:
                error = self.error
                self.error = ""
                raise OSError(error)
            if not self.keys:
                return False
            self.expires = time.monotonic() + LIVE_TIMEOUT
            return True

    def active(self):
        with self.lock:
            return bool(self.keys) or self.live.frame is not None or self.phase in ("prepare", "fixed", "predictions")

    def compare(self):
        with self.lock:
            self.phase = "prepare"
            self.phase_start = 0
            self.phase_ticks = 0
            self.error = ""
            self.failures = 0
            self.retry_after = 0

    def comparison_status(self):
        with self.lock:
            return {"phase": self.phase, "ticks": self.phase_ticks}

    def comparison_tick(self, phase, keys, now):
        if phase == "prepare":
            self.live.stop()
            self.live.background = OFF
            self.live.update(FIXED_KEYS)
            with self.lock:
                if self.phase == phase:
                    self.phase = "fixed"
                    self.phase_start = time.monotonic()
        elif now - self.phase_start >= COMPARE_SECONDS:
            if phase == "fixed":
                self.live.restore_rank_colors()
            else:
                # The matched test uses a black background. Resume the
                # normal dim background with a fresh lighting session.
                self.live.stop()
            with self.lock:
                if self.phase == phase:
                    self.phase = "predictions" if phase == "fixed" else "finished"
                    self.phase_start = time.monotonic()
                    self.phase_ticks = 0
        else:
            if phase == "fixed":
                self.live.fixed_colors(self.phase_ticks % 2 == 0)
            else:
                self.live.update(keys or FIXED_KEYS, match_diagnostic=True)
            with self.lock:
                if self.phase == phase:
                    self.phase_ticks += 1

    def run(self):
        try:
            while not self.finished.is_set():
                start = time.perf_counter()
                if LOCK.acquire(blocking=False):
                    try:
                        with self.lock:
                            now = time.monotonic()
                            if now >= self.expires:
                                self.keys = ()
                            keys = self.keys
                            phase = self.phase
                            can_write = now >= self.retry_after
                        if can_write:
                            if phase in ("prepare", "fixed", "predictions"):
                                self.comparison_tick(phase, keys, now)
                            elif keys:
                                self.live.update(keys)
                                self.live.hold()
                            elif self.live.frame is not None:
                                self.live.lighting.trace_state("live_idle")
                                self.live.stop()
                            with self.lock:
                                self.failures = 0
                    except (OSError, ValueError) as error:
                        with self.lock:
                            self.failures += 1
                            self.retry_after = time.monotonic() + 0.35
                            if self.phase in ("prepare", "fixed", "predictions"):
                                self.phase = "failed"
                            if self.failures >= 3 or self.phase == "failed":
                                self.keys = ()
                                self.error = str(error)
                    finally:
                        LOCK.release()
                while (delay := start + LIVE_INTERVAL - time.perf_counter()) > 0:
                    if self.finished.wait(delay):
                        break
        finally:
            with LOCK:
                if self.live.frame is not None:
                    self.live.stop()

    def close(self):
        self.finished.set()
        self.thread.join()


class LabServer(ThreadingHTTPServer):
    daemon_threads = True

    def __init__(self):
        super().__init__(("127.0.0.1", 0), Handler)
        self.timeout = 0.25
        self.origin = f"http://127.0.0.1:{self.server_port}"
        self.token = secrets.token_urlsafe(24)
        self.trace = InputTrace(ROOT / "typing-trace.json")
        self.lighting = Lighting(self.trace)
        self.stream = LightingQueue(LiveLighting(self.lighting))
        self.last_request = time.monotonic()


class Handler(BaseHTTPRequestHandler):
    def log_message(self, fmt, *args):
        pass

    def respond(self, code, data, mime):
        self.send_response(code)
        self.send_header("Content-Type", mime)
        self.send_header("Content-Length", str(len(data)))
        self.send_header("Cache-Control", "no-store")
        self.send_header("X-Content-Type-Options", "nosniff")
        self.send_header("Content-Security-Policy",
                         "default-src 'none'; script-src 'unsafe-inline' 'wasm-unsafe-eval'; "
                         "style-src 'unsafe-inline'; connect-src 'self'; worker-src 'self'; "
                         "frame-ancestors 'none'")
        self.end_headers()
        self.wfile.write(data)

    def valid_host(self):
        return self.headers.get("Host") == f"127.0.0.1:{self.server.server_port}"

    def do_GET(self):
        if self.valid_host() and self.path == "/compare-status":
            state = json.dumps(self.server.stream.comparison_status()).encode()
            self.respond(200, state, "application/json")
            return
        if not self.valid_host() or self.path not in ASSETS:
            self.send_error(404)
            return
        name, mime = ASSETS[self.path]
        data = (ROOT / name).read_bytes()
        if name == "index.html":
            data = data.replace(b"LOCAL_SESSION_TOKEN", self.server.token.encode("ascii"))
        self.server.last_request = time.monotonic()
        self.respond(200, data, mime)

    def do_POST(self):
        server = self.server
        if (not self.valid_host() or self.headers.get("Origin") != server.origin
                or self.headers.get("X-Lighting-Token") != server.token):
            self.send_error(403)
            return
        if self.path in ("/trace/start", "/trace/clock", "/trace/events", "/trace/stop"):
            self.handle_trace()
            return
        if self.path not in ("/lights", "/live", "/live-keepalive", "/compare"):
            self.send_error(404)
            return
        try:
            length = int(self.headers.get("Content-Length", "0"))
            if not 2 <= length <= 32:
                raise ValueError()
            keys = json.loads(self.rfile.read(length))
            if (not isinstance(keys, list) or len(keys) > 3
                    or (self.path == "/lights" and not keys)
                    or (self.path in ("/live-keepalive", "/compare") and keys)
                    or any(type(key) is not int or key not in LETTER_USAGES for key in keys)
                    or len(set(keys)) != len(keys)):
                raise ValueError()
        except (ValueError, TypeError):
            self.send_error(400)
            return
        server.last_request = time.monotonic()
        if self.path != "/lights":
            try:
                if self.path == "/live-keepalive":
                    status = 200 if server.stream.keepalive() else 204
                elif self.path == "/compare":
                    server.stream.compare()
                    status = 200
                else:
                    server.stream.enqueue(keys)
                    status = 200
                self.respond(status, b"", "text/plain")
            except OSError as error:
                self.respond(503, str(error).encode(), "text/plain; charset=utf-8")
            return
        if not LOCK.acquire(blocking=False):
            self.respond(409, b"A keyboard preview is already running.", "text/plain")
            return
        try:
            if server.stream.active():
                status, message = 409, "Switch off Live LEDs before starting a preview."
            else:
                server.lighting.preview(keys)
                status, message = 200, "Preview finished. Your lighting settings were restored."
        except (OSError, ValueError) as error:
            message = str(error)
            status = 503
        finally:
            LOCK.release()
        self.respond(status, message.encode("utf-8"), "text/plain; charset=utf-8")

    def handle_trace(self):
        trace = self.server.trace
        try:
            length = int(self.headers.get("Content-Length", "0"))
            if not 2 <= length <= 16384:
                raise ValueError()
            events = json.loads(self.rfile.read(length))
            is_test_result = self.path == "/trace/stop" and isinstance(events, dict)
            if not is_test_result and (not isinstance(events, list) or len(events) > 160):
                raise ValueError()
            if self.path == "/trace/start":
                testing = events == ["test"]
                trace.start(testing)
                result = {"recording": True}
                if testing:
                    result["prompt"] = PROMPT * 3
            elif self.path == "/trace/stop":
                trace.stop()
                result = {"recording": False}
                if is_test_result:
                    if not trace.completed_test:
                        raise OSError("No typing test trace was captured.")
                    result["report"] = build_report(events, trace.completed_test, ROOT)
            elif self.path == "/trace/events":
                result = {"recording": trace.browser_events(events)}
            else:
                result = {"ms": clock_ms()}
        except ValueError:
            self.send_error(400)
            return
        except OSError as error:
            self.respond(503, str(error).encode(), "text/plain; charset=utf-8")
            return
        self.respond(200, json.dumps(result).encode(), "application/json")


def main():
    with LabServer() as server:
        print(server.origin, flush=True)
        try:
            server.lighting.recover()
        except (OSError, ValueError):
            pass
        server.stream.thread.start()
        webbrowser.open(server.origin)
        try:
            while time.monotonic() - server.last_request < 900 or LOCK.locked():
                server.handle_request()
                server.trace.expire()
        finally:
            server.trace.stop()
            server.stream.close()


if __name__ == "__main__":
    main()


"""Local equivalent of Lumo's three MX-LP 2.1 RAM-color frame tests."""

import time
import webbrowser

from typing_lab import Device, Handler, LabServer, LOCK, close

TEST_PAGE = """<!doctype html>
<meta charset="utf-8"><title>CHERRY MX-LP 2.1 live RGB check</title>
<style>
body { max-width: 660px; margin: 14vh auto; padding: 18px; font: 18px system-ui; background: #171018; color: #fff1f6; }
h1 { margin-bottom: 12px; }
button { font: inherit; padding: 12px 18px; background: #581a38; border-radius: 8px; border: 1px solid #fd83aa; color: white; }
#status { font-weight: 650; }
</style>
<h1>CHERRY MX-LP 2.1 live RGB check</h1>
<p>Keep the keyboard connected by USB. Watch the physical keys during the test. The requested color changes from red to green to blue as each frame length is tested.</p>
<button id="start">Run 18-second live test</button>
<p id="status">Ready</p>
<script>
const button = document.querySelector("button");
const status = document.getElementById("status");
button.onclick = async () => {
    button.disabled = true;
    const timer = setInterval(async () => {
        try {
            const response = await fetch("/phase");
            const phase = await response.text();
            if (button.disabled && phase) status.textContent = phase;
        } catch { }
    }, 160);
    try {
        status.textContent = "Connecting to your keyboard…";
        const response = await fetch("/run", {method:"POST", headers:{"X-Lighting-Token":"LOCAL_SESSION_TOKEN"}});
        status.textContent = await response.text();
    } finally {
        clearInterval(timer);
        button.disabled = false;
    }
};
</script>"""


def send_frame(device, size, color):
    frame = color * (size // 3)
    for offset in range(0, size, 56):
        chunk = frame[offset:offset+56]
        report = bytearray(64)
        report[0] = 4
        report[3] = 0x12
        report[4] = len(chunk)
        report[5:7] = offset.to_bytes(2, "little")
        report[8:8+len(chunk)] = chunk
        report[1:3] = sum(report[3:]).to_bytes(2, "little")
        if not device.transfer(device.write_operation, report):
            raise OSError("The keyboard did not accept the output report.")
        reply = device.transfer(device.read_operation, bytes(64), 300)
        if not reply or reply[3:7] != report[3:7] or reply[7] in (0xFE, 0xFF):
            raise OSError("The keyboard rejected the RAM-only test packet.")


class ProbeHandler(Handler):
    def do_GET(self):
        if not self.valid_host():
            self.send_error(403)
        elif self.path == "/":
            page = TEST_PAGE.replace("LOCAL_SESSION_TOKEN", self.server.token)
            self.respond(200, page.encode(), "text/html; charset=utf-8")
        elif self.path == "/phase":
            self.respond(200, self.server.phase.encode(), "text/plain; charset=utf-8")
        else:
            self.send_error(404)

    def do_POST(self):
        server = self.server
        if (not self.valid_host() or self.path != "/run"
                or self.headers.get("Origin") != server.origin
                or self.headers.get("X-Lighting-Token") != server.token):
            self.send_error(403)
            return
        if not LOCK.acquire(blocking=False):
            self.respond(409, b"The test is already running.", "text/plain")
            return
        try:
            from typing_lab import read, write
            device = Device()
            device.read_operation = read
            device.write_operation = write
            try:
                for size in (306, 384, 510):
                    for name, color in zip(("red", "green", "blue"),
                                           (b"\x60\0\0", b"\0\x60\0", b"\0\0\x60")):
                        server.phase = f"{size} bytes · requesting {name}"
                        print(server.phase, flush=True)
                        until = time.monotonic() + 2
                        while time.monotonic() < until:
                            send_frame(device, size, color)
                            time.sleep(0.10)
                message = "Finished. Which frame length visibly changed the physical LEDs?"
                code = 200
            finally:
                close(device.handle)
        except OSError as error:
            message = str(error)
            code = 503
        finally:
            server.phase = ""
            server.last_request = time.monotonic()
            LOCK.release()
        self.respond(code, message.encode(), "text/plain; charset=utf-8")


if __name__ == "__main__":
    with LabServer() as server:
        server.RequestHandlerClass = ProbeHandler
        server.phase = ""
        print(server.origin, flush=True)
        webbrowser.open(server.origin)
        while time.monotonic() - server.last_request < 600 or LOCK.locked():
            server.handle_request()

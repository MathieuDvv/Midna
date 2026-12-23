"""Compare MX-LP 2.1 USB traffic and color operations while the user types."""

import json
import time
import webbrowser

from typing_lab import BACKUP, LOCK, LabServer, Handler

STAGE_SECONDS = 7
INTERVAL = 0.1
STAGES = (
    ("baseline", "Baseline · no keyboard traffic"),
    ("read", "USB read traffic · colors unchanged"),
    ("echo", "USB color-command traffic · colors unchanged"),
    ("same", "Direct writes · saving the same colors"),
    ("direct", "Direct writes · changing three colors"),
    ("commit", "Profile transactions · changing three colors"),
)
PAGE = """<!doctype html>
<html lang="en"><meta charset="utf-8"><title>CHERRY typing interruption test</title>
<style>
:root { color-scheme: dark; font: 16px system-ui; color: #f5ebef; background: #191219; }
body { margin: 8vh auto; width: min(94%, 820px); }
h1 { margin-bottom: 8px; }
p { line-height: 1.5; color: #cabbc4; }
button,textarea { font: inherit; color: inherit; background: #291d29; border: 1px solid #67485d; border-radius: 8px; padding: 10px 14px; }
textarea { width: 100%; box-sizing: border-box; margin-top: 15px; }
textarea:focus { outline: 2px solid #fa8db4; }
#stage { color: #ff9fbd; font-weight: 650; min-height: 1.5em; }
ul { padding-left: 1.3em; line-height: 1.65; }
</style>
<h1>CHERRY typing interruption test</h1>
<p>Click Start and type at a steady pace through all six steps. Use a short repeating sequence like <strong>asdf jkl</strong>. This page records timing and key counts locally, without reading or storing what you type.</p>
<button id="start">Start comparison</button>
<p id="stage">Ready. The test takes about 45 seconds.</p>
<textarea id="typing" rows="4" spellcheck="false" autocomplete="off" placeholder="Type here during the comparison"></textarea>
<ul id="results"></ul>
<script>
const start = document.getElementById("start");
const input = document.getElementById("typing");
const stage = document.getElementById("stage");
const results = document.getElementById("results");
let current = "";
let running = false;
let statusPending = false;
let intervals = new Map();
const headers = {"X-Lighting-Token":"LOCAL_SESSION_TOKEN","Content-Type":"application/json"};
function post(path, keepalive=false) {
  return fetch(path,{method:"POST",headers,body:"{}",keepalive});
}
input.addEventListener("keydown", event => {
  if (!running || !current || event.repeat || event.isComposing || event.key.length !== 1) return;
  const sample = intervals.get(current) ?? {count:0,last:0,gaps:[],queued:[]};
  if (sample.last) sample.gaps.push(event.timeStamp - sample.last);
  sample.last = event.timeStamp;
  sample.queued.push(Math.max(0, performance.now() - event.timeStamp));
  sample.count++;
  intervals.set(current,sample);
});
function p95(values) {
  if (!values.length) return null;
  const sorted = values.slice().sort((a,b)=>a-b);
  return Math.round(sorted[Math.ceil(sorted.length * .95)-1]);
}
function report(serverResults) {
  const rows = serverResults.map(row => {
    const client = intervals.get(row.id);
    const li = document.createElement("li");
    const gap = p95(client?.gaps ?? []);
    const queue = p95(client?.queued ?? []);
    const stalls = client?.gaps.filter(value => value >= 250).length ?? 0;
    li.textContent = row.name + " · " + (client
      ? client.count + " keys · p95 gap " + (gap ?? "—") + " ms · " + stalls + " gaps of 250 ms or longer · browser queue " + queue + " ms"
      : "no typing samples") + (row.usb_ms ? " · p95 USB cycle " + row.usb_ms + " ms" : "");
    results.append(li);
    return {...row, keys:client?.count ?? 0, gap_ms:gap, queue_ms:queue, stalls};
  });
  void fetch("/diagnostic-result",{method:"POST",headers,body:JSON.stringify(rows)}).catch(()=>{});
}
async function status() {
  if (!running || statusPending) return;
  statusPending = true;
  try {
    const info = await (await fetch("/diagnostic-status")).json();
    if (running) {
      current = info.id;
      stage.textContent = info.name;
    }
  } catch { }
  finally { statusPending = false; }
}
start.onclick = async () => {
  start.disabled = true;
  input.value = "";
  input.focus();
  running = true;
  current = "";
  intervals = new Map();
  results.replaceChildren();
  stage.textContent = "Connecting…";
  const timer = setInterval(status, 100);
  try {
    const response = await post("/diagnostic-run");
    const info = await response.json();
    stage.textContent = info.message;
    report(info.results);
  } catch { stage.textContent = "The test service disconnected."; }
  finally {
    clearInterval(timer);
    running = false;
    current = "";
    start.disabled = false;
  }
};
document.addEventListener("visibilitychange", () => {
  if (running && document.hidden) post("/diagnostic-cancel",true).catch(()=>{});
});
</script>"""


def cycle(lighting, mode, colors, flip):
    # All traffic phases send five vendor reports per cycle, excluding read-back
    # responses, which use the same 64-byte USB endpoint.
    slots = sorted(lighting.mapping[key] for key in (20, 22, 7))
    if mode == "read":
        for offset in (*slots, slots[0], slots[-1]):
            lighting.request(0x0A, 3, offset)
        return
    if mode == "echo":
        for offset in (*slots, slots[0], slots[-1]):
            lighting.request(0x12, 3, offset, b"\x60\0\0")
        return
    colors_to_send = [
        colors[offset:offset+3] if mode == "same"
        else bytes((140, 0, 0) if flip else (0, 60, 160))
        for offset in slots
    ]
    if mode == "commit":
        lighting.request(1)
    try:
        for offset, color in zip(slots, colors_to_send):
            lighting.request(0x0B, 3, offset, color)
    finally:
        if mode == "commit":
            lighting.request(2)
    if mode != "commit":
        for offset in (slots[0], slots[-1]):
            lighting.request(0x0A, 3, offset)


def run(server):
    lighting = server.lighting
    if BACKUP.exists():
        raise OSError("Turn off Live LEDs in the main demo before starting the comparison.")
    hardware_configured = False
    try:
        for mode, name in STAGES:
            if server.stop_requested:
                break
            if mode == "read":
                lighting.connect()
            elif mode == "same":
                header = lighting.save_original()
                hardware_configured = True
                lighting.set_prediction((20, 22, 7), header)
                colors = lighting.prediction_frame((20, 22, 7))
            server.phase = (mode, name)
            start = time.perf_counter()
            timings = []
            flip = False
            while not server.stop_requested:
                frame_start = time.perf_counter()
                if frame_start - start >= STAGE_SECONDS:
                    break
                if mode != "baseline":
                    cycle(lighting, mode, colors if hardware_configured else None, flip)
                    timings.append((time.perf_counter() - frame_start) * 1000)
                flip = not flip
                time.sleep(max(0, INTERVAL - (time.perf_counter() - frame_start)))
            p95 = sorted(timings)[int((len(timings)-1)*.95)] if timings else 0
            server.results.append({"id":mode,"name":name,"usb_ms":round(p95,1)})
    finally:
        server.phase = ("", "Restoring your keyboard lighting…")
        lighting.disconnect()
        if hardware_configured:
            lighting.recover()
    return "Stopped and restored lighting." if server.stop_requested else "Complete. The original lighting was restored."


class DiagnosticHandler(Handler):
    def json_response(self, value, code=200):
        self.respond(code, json.dumps(value).encode(), "application/json")

    def do_GET(self):
        if not self.valid_host():
            self.send_error(403)
        elif self.path == "/":
            page = PAGE.replace("LOCAL_SESSION_TOKEN", self.server.token)
            self.respond(200, page.encode(), "text/html; charset=utf-8")
        elif self.path == "/diagnostic-status":
            phase, name = self.server.phase
            self.json_response({"id":phase,"name":name})
        elif self.path == "/diagnostic-result":
            self.json_response({"results":self.server.client_results})
        else:
            self.send_error(404)

    def do_POST(self):
        server = self.server
        if (not self.valid_host() or self.headers.get("Origin") != server.origin
                or self.headers.get("X-Lighting-Token") != server.token):
            self.send_error(403)
            return
        if self.path == "/diagnostic-cancel":
            server.stop_requested = True
            self.json_response({"message":"Stopping"})
            return
        if self.path == "/diagnostic-result":
            try:
                length = int(self.headers.get("Content-Length", "0"))
                if not 2 <= length <= 4096:
                    raise ValueError()
                rows = json.loads(self.rfile.read(length))
                if not isinstance(rows, list) or len(rows) > len(STAGES):
                    raise ValueError()
                server.client_results = rows
            except ValueError:
                self.send_error(400)
                return
            self.json_response({"message":"Local timing report ready"})
            return
        if self.path != "/diagnostic-run" or not LOCK.acquire(blocking=False):
            self.json_response({"message":"A comparison is already running.","results":[]},409)
            return
        server.stop_requested = False
        server.results = []
        server.client_results = []
        server.phase = ("", "Starting…")
        try:
            message = run(server)
            status = 200
        except (OSError,ValueError) as error:
            message = str(error)
            status = 503
        finally:
            server.phase = ("", message)
            server.last_request = time.monotonic()
            LOCK.release()
        self.json_response({"message":message,"results":server.results},status)


if __name__ == "__main__":
    with LabServer() as server:
        server.RequestHandlerClass = DiagnosticHandler
        server.phase = ("","Ready")
        server.stop_requested = False
        server.results = []
        server.client_results = []
        webbrowser.open(server.origin)
        while time.monotonic() - server.last_request < 900 or LOCK.locked():
            server.handle_request()

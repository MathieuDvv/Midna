"""Align a fixed typing prompt and correlate discrepancies with local traces."""

import json
import math
import re
import statistics


PROMPT = ("quiet rivers carry the silver light through a small town "
          "suppr supper surprise across the green field "
          "quick fingers press fresh letters as bright colors follow "
          "summer rain keeps the windows cool "
          "address success still rushing past the trees "
          "jump back just before the next turn and keep going ")


def align(expected, observed):
    """Find the cheapest edit path to any prefix of the prompt."""
    expected = expected[:len(observed) + 32]
    width = len(expected) + 1
    costs = [list(range(width))]
    for i, character in enumerate(observed, 1):
        previous = costs[-1]
        row = [i]
        for j, target in enumerate(expected, 1):
            row.append(min(previous[j] + 1, row[j - 1] + 1,
                           previous[j - 1] + (character != target)))
        costs.append(row)
    i = len(observed)
    j = min(range(width), key=lambda k: (costs[i][k], abs(k - i)))
    changes = []
    while i or j:
        if i and j and costs[i][j] == costs[i - 1][j - 1] + (observed[i - 1] != expected[j - 1]):
            i, j = i - 1, j - 1
            if observed[i] != expected[j]:
                changes.append(("Different character", i, expected[j], observed[i]))
        elif j and costs[i][j] == costs[i][j - 1] + 1:
            j -= 1
            changes.append(("Skipped prompt character", i, expected[j], ""))
        else:
            i -= 1
            changes.append(("Extra character", i, "", observed[i]))
    return changes[::-1]


def valid_time(value):
    return type(value) in (int, float) and math.isfinite(value)


def build_report(test, trace, root):
    typed = test.get("typed")
    durations = test.get("positions")
    started, ended = test.get("started"), test.get("ended")
    if (not isinstance(typed, str) or not re.fullmatch(r"[a-z ]{0,420}", typed)
            or not isinstance(durations, list) or len(durations) != len(typed)
            or not valid_time(started) or not valid_time(ended) or not 0 <= ended - started <= 25000
            or any(not valid_time(ms) or not started - 100 <= ms <= ended + 100 for ms in durations)):
        raise ValueError("Invalid typing test data.")

    events = trace["events"]
    start = started - trace["started"]
    end = ended - trace["started"]
    positions = [t - trace["started"] for t in durations]
    slower = [event for event in events if event["source"] == "led"
              and (event["duration_ms"] >= 20 or not event["acknowledged"])]
    raw = [event for event in events if event["source"] == "raw" and event["event"] in ("down", "up")]
    browser = [event for event in events if event["source"] == "browser" and event["event"] in ("down", "up")]
    issues = []

    def add(kind, lo, hi=None, **details):
        hi = lo if hi is None else hi
        lo, hi = sorted((lo, hi))
        stalls = [round(event["ms"] - start) for event in slower
                  if event["ms"] < hi + 30 and event["ms"] + event["duration_ms"] > lo - 30]
        issues.append(dict(kind=kind, ms=round(lo - start), end_ms=round(hi - start), stalls=stalls, **details))

    unmatched = browser.copy()
    delays = []
    for event in raw:
        nearby = [(abs(other["ms"] - event["ms"]), i) for i, other in enumerate(unmatched)
                  if other["event"] == event["event"] and other["code"] == event["code"]
                  and abs(other["ms"] - event["ms"]) <= 45]
        if nearby:
            other = unmatched.pop(min(nearby)[1])
            if start + 45 < event["ms"] < end - 45:
                delays.append(other["ms"] - event["ms"])
        elif start + 45 < event["ms"] < end - 45:
            add("Windows only", event["ms"], expected=event["code"], actual=event["event"])
    for event in unmatched:
        if start + 45 < event["ms"] < end - 45:
            add("Browser only", event["ms"], expected=event["code"], actual=event["event"])

    changes = align(PROMPT * 3, typed)
    for kind, i, expected, actual in changes:
        if kind == "Skipped prompt character":
            lo = positions[i - 1] if i else start
            hi = positions[i] if i < len(positions) else end
        else:
            lo = hi = positions[i]
        add(kind, lo, hi, expected=expected, actual=actual)

    downs = [event["ms"] for event in raw if event["event"] == "down"
             and (event["code"].startswith("Key") or event["code"] == "Space")
             and start <= event["ms"] <= end]
    intervals = [b - a for a, b in zip(downs, downs[1:])]
    threshold = max(180, 2.5 * statistics.median(intervals)) if intervals else 180
    for a, b in zip(downs, downs[1:]):
        if b - a >= threshold:
            add("Gap between Windows keydowns", a, b)

    for event in slower:
        if event["ms"] <= end and event["ms"] + event["duration_ms"] >= start:
            add("Slow HID command", event["ms"], event["ms"] + event["duration_ms"],
                command=event["command"], output_ms=event["output_ms"],
                reply_ms=event["reply_ms"], acknowledged=event["acknowledged"])
    edits = 0
    for event in browser:
        if event["event"] == "down" and event["code"] == "Delete" and start <= event["ms"] <= end:
            add("Forward Delete pressed", event["ms"])
    for event in events:
        if event["source"] != "browser" or not start <= event["ms"] <= end:
            continue
        if event.get("event") == "input" and event["code"].startswith("delete"):
            edits += 1
            add("Text deleted", event["ms"], actual="Backspace" if event["code"].endswith("Backward") else "Delete")
        elif event.get("event") == "marker":
            add("Miss marked (F9)", event["ms"])
    report = dict(issues=sorted(issues, key=lambda issue: issue["ms"]), characters=len(typed),
                  wpm=round(len(typed) * 12000 / max(1000, ended - started)),
                  accuracy=round(100 * max(0, len(typed) - len(changes)) / len(typed), 1) if typed else 0,
                  corrections=edits, matched=len(delays), median_delivery_ms=round(statistics.median(delays), 2)
                  if delays else None, led_mode=test.get("live") is True)
    (root / "typing-test.json").write_text(json.dumps(dict(report=report, test=test, trace=trace), indent=2),
                                           encoding="utf-8")
    return report

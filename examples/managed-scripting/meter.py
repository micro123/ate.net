"""Alternate meter worker for the local protocol experiment."""

import json
import sys


def reply(kind: str, **fields: str | float) -> None:
    print(json.dumps({"Kind": kind, **fields}, allow_nan=False), flush=True)


def measure(method: str) -> float:
    query = {"measureVoltage": "MEAS:VOLT?", "measureCurrent": "MEAS:CURR?"}[method]
    reply("query", Query=query)
    answer = json.loads(input())
    if answer["Kind"] != "number":
        raise ValueError("Expected a simulated instrument reading")
    return float(answer["Value"])


if __name__ == "__main__":
    for line in sys.stdin:
        reply("reading", Value=measure(json.loads(line)["Kind"]))

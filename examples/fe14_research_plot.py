"""Paste this complete script into Research Studio and run it."""
import json
import math

days = list(range(1, 31))
returns = [0.001 + 0.012 * math.sin(day * 0.7) for day in days]
equity = []
benchmark = []
value = 100.0
for day, daily_return in zip(days, returns):
    value *= 1 + daily_return
    equity.append(round(value, 6))
    benchmark.append(round(100 * (1.0005 ** day), 6))

print("Research complete")
print(f"Final equity: {equity[-1]:.2f}")
print(f"Return: {equity[-1] / 100 - 1:.2%}")
print("@@QUANTDESK_PLOT_V1@@ " + json.dumps({
    "kind": "line",
    "title": "Illustrative equity versus benchmark",
    "xLabel": "Trading day",
    "yLabel": "Indexed value (100 start)",
    "x": [str(day) for day in days],
    "series": [
        {"name": "Strategy", "values": equity},
        {"name": "Benchmark", "values": benchmark},
    ],
}, allow_nan=False, separators=(",", ":")), flush=True)

"""Only run if the verified approved environment contains matplotlib."""
import base64
import io
import json
import math
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt

x = list(range(1, 31))
y = [100 + day * 0.2 + 2 * math.sin(day / 3) for day in x]
fig, ax = plt.subplots(figsize=(8, 4), dpi=100)
ax.plot(x, y, label="Illustrative price", color="#1565c0")
ax.set(xlabel="Day", ylabel="Value", title="Research price series")
ax.grid(alpha=0.25)
ax.legend()
fig.tight_layout()
buffer = io.BytesIO()
fig.savefig(buffer, format="png")
plt.close(fig)
data = buffer.getvalue()
if len(data) > 384 * 1024:
    raise ValueError("PNG exceeds QuantDesk preview limit")
print("@@QUANTDESK_PLOT_V1@@ " + json.dumps({
    "kind": "png",
    "title": "Matplotlib research chart",
    "base64": base64.b64encode(data).decode("ascii"),
}, separators=(",", ":")), flush=True)

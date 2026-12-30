import base64
import io
import json

import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt

PREFIX = "@@QUANTDESK_PLOT_V1@@ "


def emit(frame):
    print(PREFIX + json.dumps(frame, ensure_ascii=False, allow_nan=False), flush=True)


def emit_line(data):
    emit({
        "kind": "line",
        "title": "Equity comparison",
        "xLabel": "Trading day",
        "yLabel": "Portfolio value",
        "x": data["day"].astype(str).tolist(),
        "series": [
            {"name": "Strategy", "values": data["strategy"].tolist()},
            {"name": "Benchmark", "values": data["benchmark"].tolist()},
        ],
    })


def emit_table(data):
    csv_bytes = data.to_csv(index=False, float_format="%.6f").encode("utf-8")
    emit({
        "kind": "csv",
        "title": "Daily portfolio values",
        "base64": base64.b64encode(csv_bytes).decode("ascii"),
    })


def emit_png(data):
    style = {
        "figure.facecolor": "#09080d", "axes.facecolor": "#19141c",
        "axes.edgecolor": "#3d303b", "axes.labelcolor": "#f5efe9",
        "text.color": "#f5efe9", "xtick.color": "#bcb1ba",
        "ytick.color": "#bcb1ba", "grid.color": "#3d303b",
        "legend.facecolor": "#19141c", "legend.edgecolor": "#3d303b",
    }
    with plt.rc_context(style):
        fig, ax = plt.subplots(figsize=(10, 4.8), dpi=100)
        ax.plot(data["day"], data["strategy"], color="#dec18b", label="Strategy", lw=2)
        ax.plot(data["day"], data["benchmark"], color="#61aebf", label="Benchmark", lw=2)
        ax.set(title="QuantDesk | Synthetic equity comparison", xlabel="Trading day", ylabel="Portfolio value")
        ax.grid(alpha=.8)
        ax.legend()
        fig.tight_layout()
        buf = io.BytesIO()
        fig.savefig(buf, format="png", dpi=100)
        plt.close(fig)
    emit({"kind": "png", "title": "Matplotlib research report",
          "base64": base64.b64encode(buf.getvalue()).decode("ascii")})

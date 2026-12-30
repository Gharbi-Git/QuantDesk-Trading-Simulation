"""Run in Research Studio after FE15A approved environment activation."""
import base64
import io
import json
import os
from tempfile import TemporaryDirectory

import numpy as np
import pandas as pd
from sklearn.linear_model import LinearRegression
from sklearn.metrics import mean_squared_error

# Use the existing bounded writable scratch, not an arbitrary host path.
with TemporaryDirectory(prefix="quantdesk-mpl-", dir="/scratch") as cache:
    os.environ["MPLCONFIGDIR"] = cache
    import matplotlib
    matplotlib.use("Agg")
    import matplotlib.pyplot as plt

    days = np.arange(1, 101)
    prices = 100 + 0.10 * days + 2 * np.sin(days / 6)
    data = pd.DataFrame({"day": days, "price": prices})
    data["moving_average"] = data.price.rolling(20, min_periods=1).mean()

    train = data.iloc[:80]
    test = data.iloc[80:].copy()
    model = LinearRegression().fit(train[["day"]], train.price)
    test["prediction"] = model.predict(test[["day"]])
    rmse = float(np.sqrt(mean_squared_error(test.price, test.prediction)))

    print("FE15A QUANTITATIVE RESEARCH")
    print("Training observations:", len(train))
    print("Test observations:", len(test))
    print(f"Out-of-sample RMSE: {rmse:.6f}")
    print("NumPy:", np.__version__)
    print("pandas:", pd.__version__)
    print("Matplotlib:", matplotlib.__version__)

    fig, ax = plt.subplots(figsize=(10, 5), dpi=100)
    ax.plot(data.day, data.price, label="Synthetic price", linewidth=1.6)
    ax.plot(data.day, data.moving_average, label="20-day moving average")
    ax.plot(test.day, test.prediction, "--", label="Test-period prediction")
    ax.axvline(80, color="gray", linestyle=":", label="Training boundary")
    ax.set(title="Chronological train/test research", xlabel="Day", ylabel="Value")
    ax.legend()
    ax.grid(alpha=0.2)
    fig.tight_layout()
    output = io.BytesIO()
    fig.savefig(output, format="png")
    plt.close(fig)
    png = output.getvalue()
    if len(png) > 384 * 1024:
        raise ValueError("PNG exceeds plot preview limit")

    print("@@QUANTDESK_PLOT_V1@@ " + json.dumps({
        "kind": "png",
        "title": "Chronological train/test research",
        "base64": base64.b64encode(png).decode("ascii"),
    }, separators=(",", ":")), flush=True)

    print("@@QUANTDESK_PLOT_V1@@ " + json.dumps({
        "kind": "line",
        "title": "Out-of-sample price prediction",
        "xLabel": "Day",
        "yLabel": "Value",
        "x": [str(day) for day in test.day],
        "series": [
            {"name": "Observed", "values": test.price.tolist()},
            {"name": "Predicted", "values": test.prediction.tolist()},
        ],
    }, allow_nan=False, separators=(",", ":")), flush=True)

print("FE15A_RESEARCH_OK", flush=True)

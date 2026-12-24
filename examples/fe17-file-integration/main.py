"""Generate normal files; the upgraded sandbox bootstrap exports small results."""
from pathlib import Path
from importlib.util import find_spec

import pandas as pd
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt

from models.analytics import analyse

ROOT = Path(__file__).resolve().parent
OUTPUTS = Path("/outputs")


def main():
    data = pd.read_csv(ROOT / "data" / "prices.csv")
    result = analyse(data)
    print("PROJECT_CSV_READ_OK")
    print("PROJECT_MODULE_IMPORT_OK")

    folder = OUTPUTS / "research"
    folder.mkdir(exist_ok=True)
    csv = folder / "analytics.csv"
    result.to_csv(csv, index=False, float_format="%.8f")
    restored = pd.read_csv(csv)
    pd.testing.assert_frame_equal(result, restored, check_exact=False, atol=1e-8, rtol=1e-8)
    print("CSV_ROUNDTRIP_OK")

    if find_spec("pyarrow") is not None:
        parquet = folder / "analytics.parquet"
        result.to_parquet(parquet, engine="pyarrow", index=False)
        pd.testing.assert_frame_equal(result, pd.read_parquet(parquet, engine="pyarrow"))
        print("PARQUET_ROUNDTRIP_OK")
    else:
        print("PARQUET_NOT_AVAILABLE: Activate approved FE15B first.")

    fig, ax = plt.subplots(figsize=(7, 3.8), dpi=85)
    ax.plot(result.day, result.price, color="#ad8b5d", label="Synthetic close")
    ax.plot(result.day, result.moving_average, color="#3889a0", label="Moving average")
    ax.set(xlabel="Day", ylabel="Price", title="QuantDesk research example")
    ax.grid(alpha=.25)
    ax.legend()
    fig.tight_layout()
    fig.savefig(folder / "equity.png")
    plt.close(fig)

    print("Files:", ", ".join(path.name for path in sorted(folder.iterdir())))
    print("FE17_FILE_GENERATION_OK")


if __name__ == "__main__":
    main()

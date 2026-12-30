"""Select data/ in Explorer, then Copy to project for both exported files."""
from pathlib import Path
import pandas as pd
from quantdesk_files import open_parquet

ROOT = Path(__file__).resolve().parent
csv = ROOT / "data" / "analytics.csv"
parquet = ROOT / "data" / "analytics.parquet"

data = pd.read_csv(csv)
print("CSV_REUSE_OK", data.shape)

# Binary inputs are represented by an explicitly named .qdb64 source sidecar;
# PyArrow reads the decoded in-memory file, not the text encoding.
restored = pd.read_parquet(open_parquet(parquet), engine="pyarrow")
pd.testing.assert_frame_equal(data, restored, check_exact=False, atol=1e-8, rtol=1e-8)
print("PARQUET_REUSE_OK", restored.shape)
print("FE17_REUSE_OK")

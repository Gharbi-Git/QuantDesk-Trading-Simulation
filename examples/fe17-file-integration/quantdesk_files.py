"""Explicit reader for the text-only workspace's imported Parquet sidecars."""
import base64
from io import BytesIO
from pathlib import Path

MAX_BYTES = 1024 * 1024


def open_parquet(path: str | Path) -> BytesIO:
    """Read <name>.parquet.qdb64 or <name>.pqt.qdb64 into an in-memory buffer."""
    path = Path(path)
    if path.suffix.lower() not in (".parquet", ".pqt"):
        raise ValueError("Expected a .parquet or .pqt project path")
    sidecar = path.with_name(path.name + ".qdb64")
    limit = ((MAX_BYTES + 2) // 3) * 4
    with sidecar.open("rb") as stream:
        text = stream.read(limit + 2)
        if stream.read(1) or len(text) > limit + 1:
            raise ValueError("Imported Parquet exceeds its limit")
    if text.endswith(b"\n"):
        text = text[:-1]
    data = base64.b64decode(text, validate=True)
    if len(data) > MAX_BYTES or base64.b64encode(data) != text:
        raise ValueError("Invalid or oversized imported Parquet")
    if len(data) < 12 or data[:4] != b"PAR1" or data[-4:] != b"PAR1":
        raise ValueError("Invalid Parquet signature")
    footer = int.from_bytes(data[-8:-4], "little")
    if not 0 < footer <= len(data) - 12:
        raise ValueError("Invalid Parquet footer")
    return BytesIO(data)

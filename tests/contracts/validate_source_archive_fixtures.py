
import argparse
import hashlib
import json
import zipfile

from pathlib import Path


MAX_COMPRESSED_BYTES = 8 * 1024 * 1024
MAX_EXPANDED_BYTES = 32 * 1024 * 1024
MAX_FILE_BYTES = 2 * 1024 * 1024
MAX_MANIFEST_BYTES = 1024 * 1024
MAX_COMPRESSION_RATIO = 100
MAX_ENTRIES = 512


def require(condition, message):
    if not condition:
        raise ValueError(message)


def node(node_id, parent_id, name, kind):
    return {
        "id": node_id,
        "parentId": parent_id,
        "name": name,
        "kind": kind,
    }


FIXTURES = {
    "portable": {
        "nodes": [
            node("main", None, "main.py", "file"),
            node("models", None, "models", "folder"),
            node(
                "analysis",
                "models",
                "analyse_\u00e9.py",
                "file",
            ),
            node(
                "empty-folder",
                "models",
                "empty_folder",
                "folder",
            ),
            node(
                "empty-file",
                None,
                "empty.py",
                "file",
            ),
            node(
                "requirements",
                None,
                "requirements.txt",
                "file",
            ),
        ],
        "entries": {
            "source/main.py":
                b"print('QuantDesk')\n",

            "source/models/":
                b"",

            "source/models/analyse_\u00e9.py":
                (
                    "# Analyse financi\u00e8re \u2014 "
                    "\u0394, \u03c3, \u20ac\r\n"
                    "message = '\u4f60\u597d'\r\n"
                ).encode("utf-8"),

            "source/models/empty_folder/":
                b"",

            "source/empty.py":
                b"",

            "source/requirements.txt":
                b"numpy\n",
        },
    },

    "compressible": {
        "nodes": [
            node(
                "repetitive",
                None,
                "repetitive.py",
                "file",
            ),
        ],
        "entries": {
            "source/repetitive.py":
                b"x" * (128 * 1024),
        },
    },
}


def unique_json_object(pairs):
    result = {}

    for key, value in pairs:
        require(
            key not in result,
            f"Duplicate JSON property: {key}",
        )

        result[key] = value

    return result


def read_json(data):
    return json.loads(
        data,
        object_pairs_hook=unique_json_object,
    )


def validate_fixture(directory, name):
    expected = FIXTURES[name]

    archive_path = directory / f"{name}.zip"
    metadata_path = directory / f"{name}.json"

    metadata = read_json(
        metadata_path.read_text(encoding="utf-8")
    )

    archive_size = archive_path.stat().st_size

    require(
        0 < archive_size <= MAX_COMPRESSED_BYTES,
        f"{name}: invalid archive size",
    )

    raw = archive_path.read_bytes()

    digest = "sha256:" + hashlib.sha256(raw).hexdigest()

    require(
        metadata["formatVersion"] == "1.0",
        f"{name}: invalid metadata format version",
    )

    require(
        digest == metadata["digest"],
        f"{name}: SHA-256 mismatch",
    )

    require(
        len(raw) == metadata["compressedSizeBytes"],
        f"{name}: compressed size mismatch",
    )

    with zipfile.ZipFile(archive_path, "r") as archive:
        entries = archive.infolist()

        names = [entry.filename for entry in entries]

        require(
            0 < len(entries) <= MAX_ENTRIES,
            f"{name}: invalid entry count",
        )

        require(
            len(entries) == metadata["entryCount"],
            f"{name}: entry count mismatch",
        )

        require(
            len(names) == len(set(names)),
            f"{name}: duplicate entry names",
        )

        expected_names = {
            "manifest.json",
            *expected["entries"].keys(),
        }

        require(
            set(names) == expected_names,
            f"{name}: unexpected archive entry set",
        )

        expanded_size = sum(
            entry.file_size for entry in entries
        )

        require(
            expanded_size == metadata["uncompressedSizeBytes"],
            f"{name}: expanded size mismatch",
        )

        require(
            0 < expanded_size <= MAX_EXPANDED_BYTES,
            f"{name}: expanded size limit exceeded",
        )

        require(
            expanded_size <= len(raw) * MAX_COMPRESSION_RATIO,
            f"{name}: excessive compression ratio",
        )

        for entry in entries:
            limit = (
                MAX_MANIFEST_BYTES
                if entry.filename == "manifest.json"
                else MAX_FILE_BYTES
            )

            require(
                0 <= entry.file_size <= limit,
                f"{name}: entry size limit exceeded",
            )

            require(
                entry.compress_type in {
                    zipfile.ZIP_STORED,
                    zipfile.ZIP_DEFLATED,
                },
                f"{name}: unsupported compression method",
            )

            require(
                entry.external_attr == 0,
                f"{name}: unexpected external attributes",
            )

            require(
                not entry.comment and not entry.extra,
                f"{name}: unexpected ZIP metadata",
            )

            if entry.is_dir():
                require(
                    entry.file_size == 0,
                    f"{name}: nonempty directory",
                )

        require(
            not archive.comment,
            f"{name}: unexpected archive comment",
        )

        # Independent CRC verification.

        require(
            archive.testzip() is None,
            f"{name}: CRC verification failed",
        )

        manifest = read_json(
            archive.read("manifest.json").decode("utf-8")
        )

        require(
            set(manifest) == {"formatVersion", "nodes"},
            f"{name}: unexpected manifest properties",
        )

        require(
            manifest["formatVersion"] == "1.0",
            f"{name}: unsupported manifest version",
        )

        require(
            isinstance(manifest["nodes"], list),
            f"{name}: invalid manifest nodes",
        )

        expected_nodes = {
            item["id"]: item
            for item in expected["nodes"]
        }

        actual_nodes = {}

        for item in manifest["nodes"]:
            require(
                item["id"] not in actual_nodes,
                f"{name}: duplicate manifest node",
            )

            actual_nodes[item["id"]] = item

        require(
            actual_nodes == expected_nodes,
            f"{name}: workspace manifest mismatch",
        )

        for path, expected_bytes in expected["entries"].items():
            actual_bytes = archive.read(path)

            require(
                actual_bytes == expected_bytes,
                f"{name}: source content mismatch at {path}",
            )

    print(f"PASS {directory.name}/{name}")
    print(f"     Entries: {metadata['entryCount']}")
    print(f"     Compressed: {len(raw)} bytes")
    print(f"     Expanded: {expanded_size} bytes")
    print(f"     Digest: {digest}")

    return digest


def main():
    parser = argparse.ArgumentParser(
        description="Validate QuantDesk source archive fixtures."
    )

    parser.add_argument(
        "directories",
        nargs="+",
        type=Path,
    )

    args = parser.parse_args()

    results = {}

    for directory in args.directories:
        results[directory] = {}

        for name in FIXTURES:
            results[directory][name] = validate_fixture(
                directory,
                name,
            )

    print("\nArchive compatibility verification:")

    for name in FIXTURES:
        digests = {
            result[name]
            for result in results.values()
        }

        if len(results) == 1:
            print(f"  {name}: verified")

        elif len(digests) == 1:
            print(f"  {name}: byte-identical across runtimes")

        else:
            print(
                f"  {name}: different archive bytes, "
                "identical expected workspace"
            )

    print("\nAll source archive fixtures passed.")


if __name__ == "__main__":
    main()

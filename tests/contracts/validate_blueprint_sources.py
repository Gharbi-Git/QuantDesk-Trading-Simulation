
import ast
import json
import sys
from pathlib import Path


EXPECTED_PATHS = {
    "exploratory/research/explore.py",
    "exploratory/research/hypothesis.py",
    "modular/main.py",
    "modular/src/__init__.py",
    "experiment/experiments/experiment_001.py",
    "pipeline/pipeline.py",
    "pipeline/stages/prepare.py",
    "pipeline/stages/features.py",
    "pipeline/stages/fit.py",
    "pipeline/stages/evaluate.py",
}


def main() -> int:
    if len(sys.argv) != 2:
        print("Usage: validate_blueprint_sources.py <sources.json>")
        return 1

    path = Path(sys.argv[1])

    sources = json.loads(
        path.read_text(encoding="utf-8")
    )

    if not isinstance(sources, dict):
        raise ValueError("Expected a source dictionary.")

    if set(sources) != EXPECTED_PATHS:
        missing = EXPECTED_PATHS - set(sources)
        unexpected = set(sources) - EXPECTED_PATHS

        raise ValueError(
            f"Incorrect source paths. "
            f"Missing: {sorted(missing)}. "
            f"Unexpected: {sorted(unexpected)}."
        )

    for filename, source in sorted(sources.items()):
        if not isinstance(source, str):
            raise ValueError(
                f"{filename}: expected source text."
            )

        tree = ast.parse(
            source,
            filename=filename,
            mode="exec",
        )

        # Compile without executing generated code.
        compile(tree, filename, "exec")

        # The initial blueprint must contain only
        # a single module-level documentation string.

        if len(tree.body) != 1:
            raise ValueError(
                f"{filename}: unexpected executable statements."
            )

        statement = tree.body[0]

        if not (
            isinstance(statement, ast.Expr)
            and isinstance(statement.value, ast.Constant)
            and isinstance(statement.value.value, str)
        ):
            raise ValueError(
                f"{filename}: expected a module docstring."
            )

        if not ast.get_docstring(tree):
            raise ValueError(
                f"{filename}: missing documentation."
            )

        print(f"PASS {filename}")

    print(
        f"PASS: {len(sources)} Python blueprint files validated."
    )

    return 0


if __name__ == "__main__":
    raise SystemExit(main())

"""Run this entry point from QuantDesk using approved FE15A dependencies."""
from models.portfolio import portfolio, maximum_drawdown
from reporting.previews import emit_line, emit_table, emit_png


def main():
    data = portfolio()
    print("QUANTDESK | SYNTHETIC RESEARCH", flush=True)
    print(f"Observations: {len(data)}")
    print(f"Strategy return: {data.strategy.iloc[-1] / 100 - 1:.2%}")
    print(f"Benchmark return: {data.benchmark.iloc[-1] / 100 - 1:.2%}")
    print(f"Maximum drawdown: {maximum_drawdown(data.strategy):.2%}")
    emit_line(data)
    emit_table(data)
    emit_png(data)
    print("UX06_FE17A_MODULAR_PREVIEWS_OK", flush=True)


if __name__ == "__main__":
    main()

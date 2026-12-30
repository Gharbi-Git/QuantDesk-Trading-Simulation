"""QuantDesk research SDK. Importing it never performs network I/O."""
from .market import Client, OfflineMarket, MarketError

__version__ = "0.1.0"
# Isolated default: no endpoint, credentials, transport, or networking.
market = OfflineMarket()
__all__ = ["Client", "OfflineMarket", "MarketError", "market"]

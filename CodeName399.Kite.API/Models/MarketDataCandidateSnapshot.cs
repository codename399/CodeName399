using CodeName399.Kite.API.Models.Indicator;

namespace CodeName399.Kite.API.Models;

public sealed record MarketDataCandidate(string SymbolToken, string TradingSymbol, string Exchange);

public sealed record MarketDataCandidateSnapshot(MarketTick Tick, List<Candle> Candles, FootprintSnapshot? Footprint);

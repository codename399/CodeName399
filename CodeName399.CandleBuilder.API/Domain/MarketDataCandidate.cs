namespace CodeName399.CandleBuilder.API.Domain;

public sealed record MarketDataCandidate(string SymbolToken, string TradingSymbol, string Exchange);

public sealed record MarketDataCandidateSnapshot(MarketTick Tick, List<Candle> Candles, FootprintSnapshot? Footprint);

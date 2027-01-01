namespace CodeName399.CandleBuilder.API.Domain;

public sealed record CompletedMarketCandle(
    string SymbolToken,
    Candle Candle,
    List<Candle>? History = null);

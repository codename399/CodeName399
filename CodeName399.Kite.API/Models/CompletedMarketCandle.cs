using CodeName399.Kite.API.Models.Indicator;

namespace CodeName399.Kite.API.Models;

public sealed record CompletedMarketCandle(
    string SymbolToken,
    Candle Candle,
    List<Candle>? History = null);

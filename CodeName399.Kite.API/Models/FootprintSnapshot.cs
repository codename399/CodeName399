using CodeName399.Kite.API.Models.Indicator;

namespace CodeName399.Kite.API.Models;

public sealed record FootprintSnapshot
{
    public string SymbolToken { get; init; } = string.Empty;
    public string TradingSymbol { get; init; } = string.Empty;
    public string Exchange { get; init; } = string.Empty;
    public string DataMode { get; init; } = "ESTIMATED";
    public string EntryState { get; init; } = "WAIT";
    public string RejectionReason { get; init; } = string.Empty;
    public bool WebSocketConnected { get; init; }
    public bool DataFresh { get; init; }
    public bool DepthValid { get; init; }
    public bool SpreadValid { get; init; }
    public bool CrossedDepth { get; init; }
    public bool CurrentMinuteValid { get; init; }
    public bool FiveMinuteStructureBullish { get; init; }
    public DateTime? LatestExchangeTimeUtc { get; init; }
    public DateTime? LatestLocalReceiveTimeUtc { get; init; }
    public decimal Ltp { get; init; }
    public decimal Bid { get; init; }
    public decimal Ask { get; init; }
    public decimal Spread { get; init; }
    public decimal SpreadPercent { get; init; }
    public long LastTradedQuantity { get; init; }
    public long CumulativeDayVolume { get; init; }
    public long CumulativeVolumeBaseline { get; init; }
    public long CumulativeVolumeIncrement { get; init; }
    public bool CumulativeVolumeReset { get; init; }
    public FootprintMinuteAggregate? CurrentMinute { get; init; }
    public List<FootprintMinuteAggregate> CompletedMinutes { get; init; } = [];
    public List<CodeName399.Kite.API.Models.Indicator.Candle> FiveMinuteCandles { get; init; } = [];
    public CodeName399.Kite.API.Models.Indicator.Candle? LatestCompletedFiveMinuteCandle { get; init; }
    public decimal BidDepth { get; init; }
    public decimal AskDepth { get; init; }
    public decimal? DepthImbalance { get; init; }
    public decimal EstimatedBuyPressure { get; init; }
    public decimal EstimatedSellPressure { get; init; }
    public decimal? EstimatedDelta { get; init; }
    public decimal? EstimatedDeltaPercent { get; init; }
    public decimal? EstimatedCVD { get; init; }
    public decimal EstimatedPressureDeltaPercent { get; init; }
    public bool EstimatedDeltaAvailable { get; init; }
    public decimal? TickSize { get; init; }
    public decimal? AbsorptionZoneLow { get; init; }
    public decimal? AbsorptionZoneHigh { get; init; }
    public decimal AbsorptionScore { get; init; }
    public string AbsorptionState { get; init; } = "UNAVAILABLE";
    public decimal? EntryTriggerPrice { get; init; }
    public decimal? BreakoutReferenceHigh { get; init; }
    public string EntryTriggerState { get; init; } = "WAITING_FOR_TRIGGER";
}

public sealed record FootprintMinuteAggregate
{
    public DateTime Timestamp { get; init; }
    public bool IsComplete { get; init; }
    public decimal Open { get; init; }
    public decimal High { get; init; }
    public decimal Low { get; init; }
    public decimal Close { get; init; }
    public decimal Volume { get; init; }
    public long CumulativeVolumeBaseline { get; init; }
    public long CumulativeVolumeIncrement { get; init; }
    public decimal BidDepth { get; init; }
    public decimal AskDepth { get; init; }
    public decimal? DepthImbalance { get; init; }
    public decimal EstimatedBuyPressure { get; init; }
    public decimal EstimatedSellPressure { get; init; }
    public bool DataFresh { get; init; }
    public bool DepthValid { get; init; }
    public bool CurrentIntervalValid { get; init; }
    public string DataMode { get; init; } = "ESTIMATED";
}

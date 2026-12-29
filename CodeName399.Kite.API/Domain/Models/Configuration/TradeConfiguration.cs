namespace CodeName399.Kite.API.Models.Configuration
{
    using MongoDB.Bson;
    using MongoDB.Bson.Serialization.Attributes;
    using CodeName399.Kite.API.Models.Enum;
    using System;
    using System.Collections.Generic;

    [BsonIgnoreExtraElements]
    public class TradingConfiguration
    {
        public string Id { get; set; } = "DEFAULT";

        public bool EnableAutoTrading { get; set; } = false;
        public bool EnableNotification { get; set; } = true;
        /// <summary>When disabled, stop-loss alerts are sent at each one-minute candle close below the stop.</summary>
        public bool EnableStopLossExecution { get; set; } = false;
        /// <summary>After target achievement, trail the stop by the target-to-entry distance.</summary>
        public bool EnableTrailingStopLoss { get; set; } = false;
        public int MaxTrades { get; set; } = 1;
        /// <summary>Initial protective stop as a percentage below the actual entry reference price.</summary>
        public decimal StopLossPercent { get; set; } = 1.0m;
        public int ChargeCoverLowestPriceChangeCandles { get; set; } = 5;
        public decimal RequiredProfitPercent { get; set; } = 2.0m;
        public TimeSpan MarketOpenTime { get; set; } = new TimeSpan(9, 15, 0);
        public TimeSpan MarketCloseTime { get; set; } = new TimeSpan(15, 30, 0);
        /// <summary>Last time for new intraday entries: always 30 minutes before market close.</summary>
        public TimeSpan IntradayCutoffTime => MarketCloseTime - TimeSpan.FromMinutes(30);
        /// <summary>Exchange trading holidays. Dates are interpreted in the configured market timezone.</summary>
        public List<DateOnly> TradingHolidays { get; set; } = new();
        public List<string> ExcludedSymbols { get; set; } =
            new List<string> { "TATSILV-EQ", "AONEGOLD-EQ", "ACUTAAS-EQ", "IDEA-EQ" };
        /// <summary>Maximum LTP allowed for a stock to qualify for the top quote candidates.</summary>
        public decimal MinimumStockPrice { get; set; } = 15m;
        public int CandleBatchSize { get; set; } = 2;
        public int BatchDelay { get; set; } = 1;
        public int BuyBatchSize { get; set; } = 5;
        public int AutoSquareOffMinutes { get; set; } = 5;
        public string CandleInterval { get; set; } = "ONE_MINUTE";
        public DateOnly? LastDailySummarySent { get; set; } = null;
        public DateTime? InstrumentLoadedAt { get; set; } = null;
        public string MarketTimeZoneId { get; set; } = "Asia/Kolkata";
        public int WebSocketHeartbeatSeconds { get; set; } = 10;
        public int WebSocketPongTimeoutSeconds { get; set; } = 30;
        public int WebSocketRetryInitialSeconds { get; set; } = 10;
        public int WebSocketRetryMaxSeconds { get; set; } = 60;
        /// <summary>VWAP entry threshold mode. Disabled until explicitly configured for the instrument and timeframe.</summary>
        [BsonRepresentation(BsonType.String)]
        public VwapProximityMode EntryVwapProximityMode { get; set; } = VwapProximityMode.PERCENTAGE;
        /// <summary>Configured absolute price-distance threshold from session VWAP.</summary>
        public decimal? EntryVwapAbsoluteThreshold { get; set; } = 2.0m;
        /// <summary>Configured percentage-distance threshold from session VWAP.</summary>
        public decimal? EntryVwapPercentThreshold { get; set; } = 1.0m;
        /// <summary>Number of recent candles used to detect a sideways price range.</summary>
        public int EntrySidewaysLookbackCandles { get; set; } = 20;
        /// <summary>Maximum high-to-low price range percentage considered sideways.</summary>
        public decimal EntrySidewaysRangePercent { get; set; } = 1.0m;
        public List<string>? VisibleColumns { get; set; } = [];
        public bool AutoSquareOff { get; set; } = true;
        public decimal PaperTradingBalance { get; set; } = 100000m;
        public string ResearchDataVersion { get; set; } = "v1";
        public int MaxCandidates { get; set; } = 100;
        public RawMarketDataSettings RawMarketData { get; set; } = new();
    }

    public class RawMarketDataSettings
    {
        public bool Enabled { get; set; } = false;
        public string StoragePath { get; set; } = "RawMarketData";
        public int MaximumZipSizeMb { get; set; } = 100;
        public int RollOverAtPercent { get; set; } = 95;
        public bool RecordOnlyDuringMarketHours { get; set; } = true;
    }
}

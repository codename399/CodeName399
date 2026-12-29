using CodeName399.Kite.API.Models.Configuration;
using CodeName399.Kite.API.Models.Enum;

namespace CodeName399.Kite.API.Services;

public static class TradingConfigurationValidator
{
    public static void Validate(TradingConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        if (configuration.MarketOpenTime >= configuration.MarketCloseTime)
            throw new InvalidOperationException("MarketOpenTime must be earlier than MarketCloseTime.");

        if (configuration.StopLossPercent <= 0m || configuration.StopLossPercent >= 100m)
            throw new InvalidOperationException("StopLossPercent must be greater than 0 and less than 100.");

        var proximityMode = configuration.EntryVwapProximityMode;
        if (proximityMode == VwapProximityMode.ABSOLUTE)
        {
            if (configuration.EntryVwapAbsoluteThreshold is null || configuration.EntryVwapAbsoluteThreshold <= 0m)
                throw new InvalidOperationException("EntryVwapAbsoluteThreshold must be greater than 0 when ABSOLUTE mode is configured.");
        }
        else if (proximityMode == VwapProximityMode.PERCENTAGE)
        {
            if (configuration.EntryVwapPercentThreshold is null || configuration.EntryVwapPercentThreshold <= 0m || configuration.EntryVwapPercentThreshold >= 100m)
                throw new InvalidOperationException("EntryVwapPercentThreshold must be greater than 0 and less than 100 when PERCENTAGE mode is configured.");
        }
        else if (!Enum.IsDefined(proximityMode))
            throw new InvalidOperationException("EntryVwapProximityMode must be Disabled, Absolute, or Percentage.");

        if (configuration.EntrySidewaysLookbackCandles < 2)
            throw new InvalidOperationException("EntrySidewaysLookbackCandles must be at least 2.");

        if (configuration.EntrySidewaysRangePercent <= 0m || configuration.EntrySidewaysRangePercent >= 100m)
            throw new InvalidOperationException("EntrySidewaysRangePercent must be greater than 0 and less than 100.");

        if (!configuration.EnableStopLossExecution)
            return;

        if (configuration.MinimumStockPrice <= 0m)
            throw new InvalidOperationException("MinimumStockPrice must be greater than 0.");

        var raw = configuration.RawMarketData ?? new RawMarketDataSettings();
        if (string.IsNullOrWhiteSpace(raw.StoragePath)) throw new InvalidOperationException("RawMarketData.StoragePath is required.");
        if (raw.MaximumZipSizeMb <= 0) throw new InvalidOperationException("RawMarketData.MaximumZipSizeMb must be positive.");
        if (raw.RollOverAtPercent <= 0 || raw.RollOverAtPercent >= 100) throw new InvalidOperationException("RawMarketData.RollOverAtPercent must be between 1 and 99.");
    }
}

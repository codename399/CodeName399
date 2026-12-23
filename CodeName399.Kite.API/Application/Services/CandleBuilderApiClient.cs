using System.Globalization;
using System.Net.Http.Json;
using CodeName399.Kite.API.Models.Indicator;

namespace CodeName399.Kite.API.Application.Services;

public sealed class CandleBuilderApiClient
{
    public const string HttpClientName = "CandleBuilderApi";
    private readonly IHttpClientFactory _httpClientFactory;

    public CandleBuilderApiClient(IHttpClientFactory httpClientFactory)
    {
        _httpClientFactory = httpClientFactory;
    }

    public Task<List<Candle>> GetCompletedCandlesAsync(
        string symbolToken,
        DateTime candleCloseTime,
        CancellationToken cancellationToken = default) =>
        GetCandlesAsync(
            $"api/candles/{Uri.EscapeDataString(symbolToken)}/completed?candleCloseTime={FormatDateTime(candleCloseTime)}",
            cancellationToken);

    public Task<List<Candle>> GetAggregatedCandlesAsync(
        string symbolToken,
        DateTime candleCloseTime,
        TimeSpan interval,
        CancellationToken cancellationToken = default)
    {
        if (interval <= TimeSpan.Zero || interval.TotalMinutes % 1 != 0)
            throw new ArgumentOutOfRangeException(nameof(interval), "Candle interval must be a positive whole number of minutes.");

        var intervalMinutes = checked((int)interval.TotalMinutes);
        return GetCandlesAsync(
            $"api/candles/{Uri.EscapeDataString(symbolToken)}/aggregated?candleCloseTime={FormatDateTime(candleCloseTime)}&intervalMinutes={intervalMinutes.ToString(CultureInfo.InvariantCulture)}",
            cancellationToken);
    }

    private async Task<List<Candle>> GetCandlesAsync(string requestUri, CancellationToken cancellationToken)
    {
        using var client = _httpClientFactory.CreateClient(HttpClientName);
        var candles = await client.GetFromJsonAsync<List<Candle>>(requestUri, cancellationToken);
        return candles ?? throw new InvalidDataException("Candle Builder API returned an empty response body.");
    }

    private static string FormatDateTime(DateTime value) =>
        Uri.EscapeDataString(value.ToString("O", CultureInfo.InvariantCulture));
}

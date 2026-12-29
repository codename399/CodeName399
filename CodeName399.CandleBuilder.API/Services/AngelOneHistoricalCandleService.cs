using System.Globalization;
using System.Net;
using System.Text.Json;
using CodeName399.CandleBuilder.API.Domain;

namespace CodeName399.CandleBuilder.API.Services;

public sealed class AngelOneHistoricalCandleService
{
    private const string CandleDataUrl = "/rest/secure/angelbroking/historical/v1/getCandleData";
    private static readonly TimeSpan RequestSpacing = TimeSpan.FromSeconds(1.2);
    private static readonly TimeSpan RateLimitBackoff = TimeSpan.FromSeconds(5);
    private static readonly TimeZoneInfo IndianTimeZone = TimeZoneInfo.FindSystemTimeZoneById(
        OperatingSystem.IsWindows() ? "India Standard Time" : "Asia/Kolkata");

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly AngelOneSessionProvider _sessionProvider;
    private readonly ILogger<AngelOneHistoricalCandleService> _logger;
    private readonly SemaphoreSlim _requestGate = new(1, 1);
    private DateTime _nextRequestUtc;

    public AngelOneHistoricalCandleService(
        IHttpClientFactory httpClientFactory,
        AngelOneSessionProvider sessionProvider,
        ILogger<AngelOneHistoricalCandleService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _sessionProvider = sessionProvider;
        _logger = logger;
    }

    public async Task<List<Candle>> GetOneMinuteCandlesAsync(
        string symbolToken,
        string exchange,
        DateTime fromMarketTime,
        DateTime toMarketTime,
        CancellationToken cancellationToken)
    {
        await _requestGate.WaitAsync(cancellationToken);
        try
        {
            while (true)
            {
                var wait = _nextRequestUtc - DateTime.UtcNow;
                if (wait > TimeSpan.Zero)
                    await Task.Delay(wait, cancellationToken);

                try
                {
                    var candles = await SendRequestAsync(
                        symbolToken,
                        exchange,
                        fromMarketTime,
                        toMarketTime,
                        cancellationToken);
                    _nextRequestUtc = DateTime.UtcNow.Add(RequestSpacing);
                    _logger.LogInformation(
                        "Historical candles downloaded. Token={Token} Exchange={Exchange} From={From} To={To} Count={Count}",
                        symbolToken,
                        exchange,
                        fromMarketTime,
                        toMarketTime,
                        candles.Count);
                    return candles;
                }
                catch (HistoricalApiException ex) when (ex.IsRateLimited)
                {
                    _nextRequestUtc = DateTime.UtcNow.Add(RateLimitBackoff);
                    _logger.LogWarning(
                        "Angel One historical API rate limit reached. Token={Token} BackoffSeconds={BackoffSeconds}; retrying the same request.",
                        symbolToken,
                        RateLimitBackoff.TotalSeconds);
                    await Task.Delay(RateLimitBackoff, cancellationToken);
                }
            }
        }
        finally
        {
            _requestGate.Release();
        }
    }

    private async Task<List<Candle>> SendRequestAsync(
        string symbolToken,
        string exchange,
        DateTime fromMarketTime,
        DateTime toMarketTime,
        CancellationToken cancellationToken)
    {
        var client = _httpClientFactory.CreateClient("AngelOneHistoricalData");
        using var request = await _sessionProvider.CreateAuthenticatedRequestAsync(
            HttpMethod.Post,
            CandleDataUrl,
            cancellationToken);
        request.Content = System.Net.Http.Json.JsonContent.Create(new
        {
            exchange,
            symboltoken = symbolToken,
            interval = "ONE_MINUTE",
            fromdate = fromMarketTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            todate = toMarketTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
        });

        using var response = await client.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var isRateLimited = response.StatusCode == HttpStatusCode.TooManyRequests
                || IsRateLimitMessage(body);
            if (isRateLimited)
                throw new HistoricalApiException(body, true);

            throw new HttpRequestException(
                $"Angel One historical candle request failed with HTTP {(int)response.StatusCode} ({response.StatusCode}). Response={body}",
                null,
                response.StatusCode);
        }

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        if (!root.TryGetProperty("status", out var status) || status.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new InvalidDataException("Angel One historical candle response did not contain a valid status.");

        if (status.ValueKind == JsonValueKind.False)
        {
            var message = root.TryGetProperty("message", out var messageElement)
                ? messageElement.GetString() ?? body
                : body;
            if (IsRateLimitMessage(message))
                throw new HistoricalApiException(message, true);
            throw new InvalidOperationException($"Angel One historical candle request failed: {message}");
        }

        if (!root.TryGetProperty("data", out var data) || data.ValueKind == JsonValueKind.Null)
            return [];
        if (data.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Angel One historical candle response contained invalid candle data.");

        var candles = new List<Candle>();
        foreach (var row in data.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() < 6)
                throw new InvalidDataException("Angel One historical candle response contained an invalid candle row.");

            var timestampText = row[0].GetString();
            if (string.IsNullOrWhiteSpace(timestampText)
                || !DateTimeOffset.TryParse(timestampText, CultureInfo.InvariantCulture, DateTimeStyles.None, out var timestamp))
                throw new InvalidDataException("Angel One historical candle response contained an invalid timestamp.");

            var marketTimestamp = TimeZoneInfo.ConvertTime(timestamp, IndianTimeZone).DateTime;
            candles.Add(new Candle
            {
                Timestamp = DateTime.SpecifyKind(marketTimestamp, DateTimeKind.Unspecified),
                Open = ReadDecimal(row[1]),
                High = ReadDecimal(row[2]),
                Low = ReadDecimal(row[3]),
                Close = ReadDecimal(row[4]),
                Volume = ReadDecimal(row[5])
            });
        }

        return candles
            .Where(candle => candle.Open > 0m && candle.High >= candle.Low && candle.Close > 0m)
            .GroupBy(candle => candle.Timestamp)
            .Select(group => group.Last())
            .OrderBy(candle => candle.Timestamp)
            .ToList();
    }

    private static decimal ReadDecimal(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number))
            return number;
        if (value.ValueKind == JsonValueKind.String
            && decimal.TryParse(value.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out number))
            return number;
        throw new InvalidDataException("Angel One historical candle response contained an invalid numeric value.");
    }

    private static bool IsRateLimitMessage(string message) =>
        message.Contains("rate", StringComparison.OrdinalIgnoreCase)
        || message.Contains("exceeding access", StringComparison.OrdinalIgnoreCase);

    private sealed class HistoricalApiException(string message, bool isRateLimited) : Exception(message)
    {
        public bool IsRateLimited { get; } = isRateLimited;
    }
}

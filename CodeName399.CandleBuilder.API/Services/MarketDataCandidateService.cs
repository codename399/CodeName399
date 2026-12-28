using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using CodeName399.CandleBuilder.API.Domain;
using Microsoft.Extensions.Options;

namespace CodeName399.CandleBuilder.API.Services;

public sealed class MarketDataCandidateService
{
    private const string InstrumentUrl = "https://margincalculator.angelbroking.com/OpenAPI_File/files/OpenAPIScripMaster.json";
    private const string QuoteUrl = "/rest/secure/angelbroking/market/v1/quote/";
    private const decimal MinimumStockPrice = 20m;
    private const decimal MinimumCurrentTradedValue = 10_000_000m;
    private const decimal MaximumSpreadPercent = 0.15m;
    private static readonly TimeZoneInfo IndianTimeZone = TimeZoneInfo.FindSystemTimeZoneById(
        OperatingSystem.IsWindows() ? "India Standard Time" : "Asia/Kolkata");
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly AngelOneSessionProvider _sessionProvider;
    private readonly AngelOneConfiguration _configuration;
    private readonly MarketCandleBuilder _candleBuilder;
    private readonly ILogger<MarketDataCandidateService> _logger;
    private readonly SemaphoreSlim _initializeGate = new(1, 1);
    private readonly ConcurrentDictionary<string, MarketTick> _latestTicks = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, MarketDataCandidate> _candidateUniverse =
        new(StringComparer.OrdinalIgnoreCase);
    private List<InstrumentRecord>? _equityInstrumentCache;
    private DateOnly? _instrumentCacheDate;

    public MarketDataCandidateService(
        IHttpClientFactory httpClientFactory,
        AngelOneSessionProvider sessionProvider,
        IOptions<AngelOneConfiguration> configuration,
        MarketCandleBuilder candleBuilder,
        ILogger<MarketDataCandidateService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _sessionProvider = sessionProvider;
        _configuration = configuration.Value;
        _candleBuilder = candleBuilder;
        _logger = logger;
    }

    public async Task<List<MarketDataCandidate>> InitializeAsync(
        int candidateCount,
        IReadOnlyCollection<string> excludedSymbols,
        CancellationToken cancellationToken)
    {
        if (candidateCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(candidateCount), "Candidate count must be positive.");

        await _initializeGate.WaitAsync(cancellationToken);
        try
        {
            var instruments = await LoadEquityInstrumentsAsync(cancellationToken);
            var quotes = await GetMarketQuotesAsync(instruments, cancellationToken);
            if (quotes.Count == 0)
                throw new InvalidDataException("Angel One returned no market quotes for the equity instrument master.");
            var excluded = NormalizeSymbols(excludedSymbols);
            var instrumentByToken = instruments.ToDictionary(
                instrument => instrument.Token,
                StringComparer.OrdinalIgnoreCase);

            var candidates = quotes
                .Where(quote => instrumentByToken.ContainsKey(quote.SymbolToken))
                .Select(quote =>
                {
                    var instrument = instrumentByToken[quote.SymbolToken];
                    return new
                    {
                        Instrument = instrument,
                        Quote = quote
                    };
                })
                .Where(item => item.Instrument.Exchange.Equals("NSE", StringComparison.OrdinalIgnoreCase)
                    && !excluded.Contains(item.Quote.TradingSymbol)
                    && item.Quote.Ltp > MinimumStockPrice
                    && item.Quote.Ltp > item.Quote.Open
                    && GetCurrentTradedValue(item.Quote) >= MinimumCurrentTradedValue
                    && GetSpreadPercent(item.Quote) is decimal spreadPercent
                    && spreadPercent < MaximumSpreadPercent)
                .OrderByDescending(item => GetCurrentTradedValue(item.Quote))
                .ThenByDescending(item => GetUpwardMomentum(item.Quote.Ltp, item.Quote.Open))
                .ThenByDescending(item => GetActivityVolume(item.Quote))
                .ThenBy(item => item.Quote.TradingSymbol, StringComparer.OrdinalIgnoreCase)
                .Take(candidateCount)
                .Select(item => new MarketDataCandidate(
                    item.Instrument.Token,
                    item.Instrument.Symbol,
                    item.Instrument.Exchange))
                .ToList();

            _candidateUniverse.Clear();
            _latestTicks.Clear();
            foreach (var candidate in candidates)
                _candidateUniverse[candidate.SymbolToken] = candidate;

            _logger.LogInformation("Candle Builder selected market-data candidates. Count={Count}", candidates.Count);
            return candidates;
        }
        finally
        {
            _initializeGate.Release();
        }
    }

    public void RecordTick(MarketTick tick)
    {
        if (tick == null || string.IsNullOrWhiteSpace(tick.SymbolToken))
            return;

        var exchange = tick.ExchangeType == 3 ? "BSE" : "NSE";
        _candidateUniverse.TryAdd(tick.SymbolToken,
            new MarketDataCandidate(tick.SymbolToken, tick.TradingSymbol, exchange));
        _latestTicks[tick.SymbolToken] = tick;
    }

    public async Task<List<MarketDataCandidateSnapshot>> GetTopCandidatesAsync(
        int candidateCount,
        IReadOnlyCollection<string> excludedSymbols,
        DateTime candleCloseTime,
        CancellationToken cancellationToken)
    {
        if (candidateCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(candidateCount), "Candidate count must be positive.");

        var excluded = NormalizeSymbols(excludedSymbols);
        var candidates = _latestTicks.Values
            .Where(tick => _candidateUniverse.TryGetValue(tick.SymbolToken, out var candidate)
                && candidate.Exchange.Equals("NSE", StringComparison.OrdinalIgnoreCase)
                && !excluded.Contains(candidate.TradingSymbol)
                && tick.Ltp > MinimumStockPrice
                && tick.Ltp > tick.Open
                && GetCurrentTradedValue(tick) >= MinimumCurrentTradedValue
                && tick.Bid > 0m
                && tick.Ask >= tick.Bid
                && tick.SpreadPercent < MaximumSpreadPercent)
            .OrderByDescending(GetCurrentTradedValue)
            .ThenByDescending(tick => GetUpwardMomentum(tick.Ltp, tick.Open))
            .ThenByDescending(GetActivityVolume)
            .ThenBy(tick => tick.TradingSymbol, StringComparer.OrdinalIgnoreCase)
            .Take(Math.Max(0, candidateCount))
            .ToList();

        var snapshots = new List<MarketDataCandidateSnapshot>(candidates.Count);
        foreach (var tick in candidates)
        {
            if (_candidateUniverse.TryGetValue(tick.SymbolToken, out var candidate)
                && !string.IsNullOrWhiteSpace(candidate.TradingSymbol))
                tick.TradingSymbol = candidate.TradingSymbol;

            var candles = await _candleBuilder.GetCompletedCandlesAsync(
                tick.SymbolToken,
                candleCloseTime,
                cancellationToken);
            var footprint = await _candleBuilder.GetFootprintSnapshotAsync(
                tick.SymbolToken,
                candidate.TradingSymbol,
                candidate.Exchange,
                candleCloseTime,
                cancellationToken);
            snapshots.Add(new MarketDataCandidateSnapshot(tick, candles, footprint));
        }

        return snapshots;
    }

    private async Task<List<InstrumentRecord>> LoadEquityInstrumentsAsync(CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, IndianTimeZone));
        if (_equityInstrumentCache != null && _instrumentCacheDate == today)
            return _equityInstrumentCache;

        var client = _httpClientFactory.CreateClient("AngelOneAuthentication");
        using var response = await client.GetAsync(InstrumentUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var instruments = await JsonSerializer.DeserializeAsync<List<InstrumentRecord>>(stream, JsonOptions, cancellationToken)
            ?? throw new InvalidDataException("Angel One instrument master returned no records.");

        var equity = instruments
            .Where(instrument => !string.IsNullOrWhiteSpace(instrument.Token)
                && instrument.Exchange is "NSE" or "BSE"
                && instrument.Symbol.EndsWith("-EQ", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (equity.Count == 0)
            throw new InvalidDataException("Angel One instrument master contained no equity instruments.");

        _equityInstrumentCache = equity;
        _instrumentCacheDate = today;
        _logger.LogInformation("Candle Builder loaded equity instrument master. Total={Total}, Equity={Equity}",
            instruments.Count, equity.Count);
        return equity;
    }

    private async Task<List<QuoteRecord>> GetMarketQuotesAsync(
        IReadOnlyCollection<InstrumentRecord> instruments,
        CancellationToken cancellationToken)
    {
        var session = await _sessionProvider.GetSessionAsync(cancellationToken);
        var client = _httpClientFactory.CreateClient("AngelOneAuthentication");
        var result = new List<QuoteRecord>();
        var groups = instruments.GroupBy(instrument => instrument.Exchange, StringComparer.OrdinalIgnoreCase);

        foreach (var group in groups)
        {
            var tokens = group.Select(instrument => instrument.Token).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            for (var offset = 0; offset < tokens.Count; offset += 50)
            {
                var batch = tokens.Skip(offset).Take(50).ToList();
                using var request = new HttpRequestMessage(HttpMethod.Post, QuoteUrl);
                AddAngelOneHeaders(request, session.JwtToken);
                request.Content = System.Net.Http.Json.JsonContent.Create(new
                {
                    mode = "FULL",
                    exchangeTokens = new Dictionary<string, List<string>> { [group.Key] = batch }
                });

                using var response = await client.SendAsync(request, cancellationToken);
                response.EnsureSuccessStatusCode();
                var quoteResponse = await response.Content.ReadFromJsonAsync<QuoteResponse>(JsonOptions, cancellationToken)
                    ?? throw new InvalidDataException("Angel One market-quote response was empty.");
                if (!quoteResponse.Status)
                    throw new InvalidOperationException($"Angel One market-quote request failed: {quoteResponse.Message}");
                result.AddRange(quoteResponse.Data?.Fetched ?? []);
            }
        }

        return result;
    }

    private void AddAngelOneHeaders(HttpRequestMessage request, string jwtToken)
    {
        request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {jwtToken}");
        request.Headers.TryAddWithoutValidation("X-PrivateKey", _configuration.ApiKey);
        request.Headers.TryAddWithoutValidation("X-SourceID", "WEB");
        request.Headers.TryAddWithoutValidation("X-UserType", "USER");
        request.Headers.TryAddWithoutValidation("X-ClientLocalIP", GetLocalIp());
        request.Headers.TryAddWithoutValidation("X-ClientPublicIP", string.IsNullOrWhiteSpace(_configuration.PublicIp)
            ? Environment.GetEnvironmentVariable("ANGEL_PUBLIC_IP") ?? string.Empty
            : _configuration.PublicIp);
        request.Headers.TryAddWithoutValidation("X-MACAddress", GetMacAddress());
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
    }

    private static HashSet<string> NormalizeSymbols(IEnumerable<string>? symbols) => (symbols ?? [])
        .Where(symbol => !string.IsNullOrWhiteSpace(symbol))
        .Select(symbol => symbol.Trim())
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static long GetActivityVolume(QuoteRecord quote) =>
        Math.Max(quote.TradeVolume, Math.Max(quote.DayVolume, Math.Max(quote.Volume, quote.LastTradedQuantity)));

    private static long GetActivityVolume(MarketTick tick) =>
        Math.Max(tick.Volume, Math.Max(tick.DayVolume, tick.LastTradedQuantity));

    private static decimal GetCurrentTradedValue(QuoteRecord quote) =>
        quote.Ltp * Math.Max(quote.TradeVolume, Math.Max(quote.DayVolume, quote.Volume));

    private static decimal GetCurrentTradedValue(MarketTick tick) =>
        tick.Ltp * Math.Max(tick.Volume, tick.DayVolume);

    private static decimal? GetSpreadPercent(QuoteRecord quote)
    {
        var bids = quote.Depth?.Buy.Where(level => level.Price > 0m).ToList();
        var asks = quote.Depth?.Sell.Where(level => level.Price > 0m).ToList();
        if (quote.Ltp <= 0m || bids == null || bids.Count == 0 || asks == null || asks.Count == 0)
            return null;

        var bestBid = bids.Max(level => level.Price);
        var bestAsk = asks.Min(level => level.Price);
        return bestAsk >= bestBid ? (bestAsk - bestBid) / quote.Ltp * 100m : null;
    }

    private static decimal GetUpwardMomentum(decimal ltp, decimal open) =>
        open > 0m ? (ltp - open) / open : decimal.MinValue;

    private static string GetLocalIp() => Dns.GetHostAddresses(Dns.GetHostName())
        .FirstOrDefault(address => address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address))
        ?.ToString() ?? IPAddress.Loopback.ToString();

    private static string GetMacAddress() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(network => network.OperationalStatus == OperationalStatus.Up
            && network.NetworkInterfaceType != NetworkInterfaceType.Loopback)
        .Select(network => network.GetPhysicalAddress().ToString())
        .FirstOrDefault(address => !string.IsNullOrWhiteSpace(address)) ?? string.Empty;

    private sealed class InstrumentRecord
    {
        [JsonPropertyName("token")]
        public string Token { get; set; } = string.Empty;

        [JsonPropertyName("symbol")]
        public string Symbol { get; set; } = string.Empty;

        [JsonPropertyName("exch_seg")]
        public string Exchange { get; set; } = string.Empty;
    }

    private sealed class QuoteResponse
    {
        public bool Status { get; set; }
        public string Message { get; set; } = string.Empty;
        public QuoteContainer? Data { get; set; }
    }

    private sealed class QuoteContainer
    {
        public List<QuoteRecord> Fetched { get; set; } = [];
    }

    private sealed class QuoteRecord
    {
        public string SymbolToken { get; set; } = string.Empty;
        public string TradingSymbol { get; set; } = string.Empty;
        public decimal Ltp { get; set; }
        public long LastTradedQuantity { get; set; }
        public long DayVolume { get; set; }
        public long Volume { get; set; }
        public long TradeVolume { get; set; }
        public decimal Open { get; set; }
        public QuoteDepth? Depth { get; set; }
    }

    private sealed class QuoteDepth
    {
        public List<QuoteDepthLevel> Buy { get; set; } = [];
        public List<QuoteDepthLevel> Sell { get; set; } = [];
    }

    private sealed class QuoteDepthLevel
    {
        public decimal Price { get; set; }
    }
}

using System.Net.WebSockets;
using System.Text.Json;
using System.Net.Http.Json;
using CodeName399.Kite.API.Models;
using CodeName399.Kite.API.Models.Indicator;
using CodeName399.Kite.API.WebSocket.Interface;
using CodeName399.Kite.API.Services;

namespace CodeName399.Kite.API.Application.Services;

public sealed class CandleBuilderMarketDataClient : BackgroundService, IMarketDataWebSocketClient
{
    private const int QueueBufferSize = 8192;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly RawMarketDataArchiveService _rawMarketData;
    private readonly ILogger<CandleBuilderMarketDataClient> _logger;
    private readonly Uri _webSocketUri;
    private readonly SemaphoreSlim _subscriptionGate = new(1, 1);
    private readonly Dictionary<string, HashSet<string>> _desiredSubscriptions = new(StringComparer.OrdinalIgnoreCase);
    private readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web);
    private ClientWebSocket? _socket;

    public CandleBuilderMarketDataClient(
        IHttpClientFactory httpClientFactory,
        IConfiguration configuration,
        RawMarketDataArchiveService rawMarketData,
        ILogger<CandleBuilderMarketDataClient> logger)
    {
        _httpClientFactory = httpClientFactory;
        _rawMarketData = rawMarketData;
        _logger = logger;
        var baseAddress = new Uri(configuration["CandleBuilderApi:BaseUrl"] ?? "http://127.0.0.1:5005/");
        var builder = new UriBuilder(baseAddress)
        {
            Scheme = baseAddress.Scheme == Uri.UriSchemeHttps ? "wss" : "ws",
            Path = "/ws/market",
            Query = string.Empty,
            Fragment = string.Empty
        };
        _webSocketUri = builder.Uri;
    }

    public bool IsConnected => Volatile.Read(ref _socket)?.State == WebSocketState.Open;
    public event EventHandler<MarketTick>? TickReceived;

    public Task SubscribeAsync(IEnumerable<string> tokens) => SubscribeAsync(tokens, "NSE");

    public Task UnsubscribeAsync(IEnumerable<string> tokens) => UnsubscribeAsync(tokens, "NSE");

    public async Task SubscribeAsync(IEnumerable<string> tokens, string exchange)
    {
        var values = Normalize(tokens);
        if (values.Count == 0)
            return;

        await _subscriptionGate.WaitAsync();
        try
        {
            if (!_desiredSubscriptions.TryGetValue(exchange, out var current))
                _desiredSubscriptions[exchange] = current = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var added = values.Where(current.Add).ToList();
            if (added.Count == 0)
                return;

            try
            {
                await SendSubscriptionCommandAsync("api/marketdata/subscriptions/subscribe", added, exchange, CancellationToken.None);
            }
            catch
            {
                foreach (var token in added)
                    current.Remove(token);
                if (current.Count == 0)
                    _desiredSubscriptions.Remove(exchange);
                throw;
            }
        }
        finally
        {
            _subscriptionGate.Release();
        }
    }

    public async Task UnsubscribeAsync(IEnumerable<string> tokens, string exchange)
    {
        var values = Normalize(tokens);
        if (values.Count == 0)
            return;

        await _subscriptionGate.WaitAsync();
        try
        {
            if (!_desiredSubscriptions.TryGetValue(exchange, out var current))
                return;

            var removed = values.Where(current.Remove).ToList();
            if (removed.Count == 0)
                return;
            if (current.Count == 0)
                _desiredSubscriptions.Remove(exchange);

            try
            {
                await SendSubscriptionCommandAsync("api/marketdata/subscriptions/unsubscribe", removed, exchange, CancellationToken.None);
            }
            catch
            {
                if (!_desiredSubscriptions.TryGetValue(exchange, out current))
                    _desiredSubscriptions[exchange] = current = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var token in removed)
                    current.Add(token);
                throw;
            }
        }
        finally
        {
            _subscriptionGate.Release();
        }
    }

    public async Task SetSubscriptionsAsync(IEnumerable<string> tokens) =>
        await SetSubscriptionsAsync(tokens.Select(token => new MarketSubscription(token, "NSE")));

    public async Task SetSubscriptionsAsync(IEnumerable<MarketSubscription> subscriptions)
    {
        var desired = subscriptions
            .Where(subscription => !string.IsNullOrWhiteSpace(subscription.SymbolToken)
                && !string.IsNullOrWhiteSpace(subscription.Exchange))
            .Select(subscription => new MarketSubscription(subscription.SymbolToken.Trim(), subscription.Exchange.Trim()))
            .Distinct()
            .ToList();

        await _subscriptionGate.WaitAsync();
        try
        {
            var previous = _desiredSubscriptions
                .SelectMany(group => group.Value.Select(token => new MarketSubscription(token, group.Key)))
                .ToList();
            _desiredSubscriptions.Clear();
            foreach (var group in desired.GroupBy(subscription => subscription.Exchange, StringComparer.OrdinalIgnoreCase))
                _desiredSubscriptions[group.Key] = group.Select(subscription => subscription.SymbolToken)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

            try
            {
                await SendSetSubscriptionsAsync(desired, CancellationToken.None);
            }
            catch
            {
                _desiredSubscriptions.Clear();
                foreach (var group in previous.GroupBy(subscription => subscription.Exchange, StringComparer.OrdinalIgnoreCase))
                    _desiredSubscriptions[group.Key] = group.Select(subscription => subscription.SymbolToken)
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                throw;
            }
        }
        finally
        {
            _subscriptionGate.Release();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var retryDelay = TimeSpan.FromSeconds(1);
        while (!stoppingToken.IsCancellationRequested)
        {
            using var socket = new ClientWebSocket();
            socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
            try
            {
                await socket.ConnectAsync(_webSocketUri, stoppingToken);
                Volatile.Write(ref _socket, socket);
                await RestoreSubscriptionsAsync(stoppingToken);
                _logger.LogInformation("Connected to Candle Builder market-data websocket at {WebSocketUri}.", _webSocketUri);
                retryDelay = TimeSpan.FromSeconds(1);
                await ReceiveLoopAsync(socket, stoppingToken);
                if (!stoppingToken.IsCancellationRequested)
                    throw new WebSocketException("Candle Builder market-data stream ended.");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Candle Builder market-data websocket disconnected; reconnecting.");
            }
            finally
            {
                Interlocked.CompareExchange(ref _socket, null, socket);
                socket.Abort();
            }

            if (stoppingToken.IsCancellationRequested)
                break;
            try
            {
                await Task.Delay(retryDelay, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            retryDelay = TimeSpan.FromSeconds(Math.Min(retryDelay.TotalSeconds * 2, 30));
        }
    }

    private async Task RestoreSubscriptionsAsync(CancellationToken cancellationToken)
    {
        await _subscriptionGate.WaitAsync(cancellationToken);
        try
        {
            var snapshot = _desiredSubscriptions
                .SelectMany(group => group.Value.Select(token => new MarketSubscription(token, group.Key)))
                .ToList();
            await SendSetSubscriptionsAsync(snapshot, cancellationToken);
        }
        finally
        {
            _subscriptionGate.Release();
        }
    }

    private async Task SendSubscriptionCommandAsync(
        string path,
        IReadOnlyCollection<string> tokens,
        string exchange,
        CancellationToken cancellationToken)
    {
        using var client = _httpClientFactory.CreateClient(CandleBuilderApiClient.HttpClientName);
        using var response = await client.PostAsJsonAsync(path, new SubscriptionCommand(tokens, exchange), cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    private async Task SendSetSubscriptionsAsync(
        IReadOnlyCollection<MarketSubscription> subscriptions,
        CancellationToken cancellationToken)
    {
        using var client = _httpClientFactory.CreateClient(CandleBuilderApiClient.HttpClientName);
        using var response = await client.PutAsJsonAsync("api/marketdata/subscriptions", subscriptions, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    private async Task ReceiveLoopAsync(ClientWebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[QueueBufferSize];
        while (!cancellationToken.IsCancellationRequested)
        {
            using var frame = new MemoryStream();
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(buffer, cancellationToken);
                if (result.MessageType == WebSocketMessageType.Close)
                    return;
                if (result.MessageType != WebSocketMessageType.Text)
                    throw new WebSocketException("Candle Builder sent a non-text market tick frame.");
                if (result.Count > 0)
                    frame.Write(buffer, 0, result.Count);
            }
            while (!result.EndOfMessage);

            MarketTick? tick;
            try
            {
                tick = JsonSerializer.Deserialize<MarketTick>(frame.ToArray(), _jsonOptions);
            }
            catch (JsonException ex)
            {
                _logger.LogError(ex, "Candle Builder sent an invalid market tick message.");
                continue;
            }

            if (tick == null)
            {
                _logger.LogError("Candle Builder sent an empty market tick message.");
                continue;
            }

            _rawMarketData.Record(tick);
            TickReceived?.Invoke(this, tick);
        }
    }

    private static List<string> Normalize(IEnumerable<string> tokens) => tokens
        .Where(token => !string.IsNullOrWhiteSpace(token))
        .Select(token => token.Trim())
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

    private sealed record SubscriptionCommand(IReadOnlyCollection<string> Tokens, string Exchange);
}

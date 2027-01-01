using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CodeName399.CandleBuilder.API.Domain;
using Microsoft.Extensions.Options;

namespace CodeName399.CandleBuilder.API.Services;

public sealed class AngelMarketDataWebSocketClient : BackgroundService
{
    private const string SocketUrl = "wss://smartapisocket.angelone.in/smart-stream";
    private const int SubscribeAction = 1;
    private const int UnsubscribeAction = 0;
    private const int SnapQuoteMode = 3;
    private readonly AngelOneSessionProvider _sessionProvider;
    private readonly AngelOneConfiguration _angelOne;
    private readonly AngelBinaryParser _parser;
    private readonly MarketDataWebSocketSettings _settings;
    private readonly ILogger<AngelMarketDataWebSocketClient> _logger;
    private readonly SemaphoreSlim _subscriptionGate = new(1, 1);
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private readonly Dictionary<int, HashSet<string>> _subscriptions = new();
    private readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web);
    private ClientWebSocket? _socket;
    private long _lastPongUtcTicks = DateTime.UtcNow.Ticks;

    public AngelMarketDataWebSocketClient(
        AngelOneSessionProvider sessionProvider,
        IOptions<AngelOneConfiguration> angelOne,
        AngelBinaryParser parser,
        IOptions<MarketDataWebSocketSettings> settings,
        ILogger<AngelMarketDataWebSocketClient> logger)
    {
        _sessionProvider = sessionProvider;
        _angelOne = angelOne.Value;
        _parser = parser;
        _settings = settings.Value;
        _logger = logger;
    }

    public bool IsConnected => Volatile.Read(ref _socket)?.State == WebSocketState.Open;
    public event EventHandler<MarketTick>? TickReceived;

    public Task SubscribeAsync(IEnumerable<string> tokens) => SubscribeAsync(tokens, "NSE");

    public async Task SubscribeAsync(IEnumerable<string> tokens, string exchange)
    {
        var exchangeType = GetExchangeType(exchange);
        var tokenList = NormalizeTokens(tokens);
        if (tokenList.Count == 0)
            return;

        await _subscriptionGate.WaitAsync();
        try
        {
            HashSet<string> desired;
            lock (_subscriptions)
            {
                if (!_subscriptions.TryGetValue(exchangeType, out var current))
                    _subscriptions[exchangeType] = current = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var token in tokenList)
                    current.Add(token);
                desired = new HashSet<string>(current, StringComparer.OrdinalIgnoreCase);
            }

            // Re-send the desired set even when tokens were recorded previously.
            // The previous send may have failed while the socket still appeared open.
            if (desired.Count > 0 && Volatile.Read(ref _socket) is { State: WebSocketState.Open } socket)
                await SendSubscriptionRequestAsync(socket, SubscribeAction, exchangeType, desired);
        }
        finally
        {
            _subscriptionGate.Release();
        }
    }

    public Task UnsubscribeAsync(IEnumerable<string> tokens) => UnsubscribeAsync(tokens, "NSE");

    public async Task UnsubscribeAsync(IEnumerable<string> tokens, string exchange)
    {
        var exchangeType = GetExchangeType(exchange);
        var tokenList = NormalizeTokens(tokens);
        if (tokenList.Count == 0)
            return;

        await _subscriptionGate.WaitAsync();
        try
        {
            HashSet<string> removed = [];
            lock (_subscriptions)
            {
                if (_subscriptions.TryGetValue(exchangeType, out var current))
                {
                    removed = tokenList.Where(current.Remove).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    if (current.Count == 0)
                        _subscriptions.Remove(exchangeType);
                }
            }

            if (removed.Count > 0 && Volatile.Read(ref _socket) is { State: WebSocketState.Open } socket)
                await SendSubscriptionRequestAsync(socket, UnsubscribeAction, exchangeType, removed);
        }
        finally
        {
            _subscriptionGate.Release();
        }
    }

    public Task SetSubscriptionsAsync(IEnumerable<string> tokens) =>
        SetSubscriptionsAsync(tokens.Select(token => new MarketSubscription(token, "NSE")));

    public async Task SetSubscriptionsAsync(IEnumerable<MarketSubscription> subscriptions)
    {
        var desired = subscriptions
            .Where(subscription => !string.IsNullOrWhiteSpace(subscription.SymbolToken)
                && !string.IsNullOrWhiteSpace(subscription.Exchange))
            .GroupBy(subscription => GetExchangeType(subscription.Exchange))
            .ToDictionary(
                group => group.Key,
                group => group.Select(subscription => subscription.SymbolToken.Trim())
                    .ToHashSet(StringComparer.OrdinalIgnoreCase));

        await _subscriptionGate.WaitAsync();
        try
        {
            Dictionary<int, HashSet<string>> previous;
            lock (_subscriptions)
            {
                previous = _subscriptions.ToDictionary(
                    pair => pair.Key,
                    pair => new HashSet<string>(pair.Value, StringComparer.OrdinalIgnoreCase));
                _subscriptions.Clear();
                foreach (var pair in desired)
                    _subscriptions[pair.Key] = new HashSet<string>(pair.Value, StringComparer.OrdinalIgnoreCase);
            }

            if (Volatile.Read(ref _socket) is not { State: WebSocketState.Open } socket)
                return;

            foreach (var exchangeType in previous.Keys.Union(desired.Keys))
            {
                previous.TryGetValue(exchangeType, out var current);
                desired.TryGetValue(exchangeType, out var wanted);
                current ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                wanted ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                var removed = current.Except(wanted, StringComparer.OrdinalIgnoreCase).ToList();
                var added = wanted.Except(current, StringComparer.OrdinalIgnoreCase).ToList();
                if (removed.Count > 0)
                    await SendSubscriptionRequestAsync(socket, UnsubscribeAction, exchangeType, removed);
                if (added.Count > 0)
                    await SendSubscriptionRequestAsync(socket, SubscribeAction, exchangeType, added);
            }
        }
        finally
        {
            _subscriptionGate.Release();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var retryDelay = TimeSpan.FromSeconds(Math.Max(1, _settings.ReconnectInitialSeconds));
        var maximumDelay = TimeSpan.FromSeconds(Math.Max(retryDelay.TotalSeconds, _settings.ReconnectMaxSeconds));

        while (!stoppingToken.IsCancellationRequested)
        {
            using var socket = new ClientWebSocket();
            socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
            try
            {
                var session = await _sessionProvider.GetSessionAsync(stoppingToken);
                socket.Options.SetRequestHeader("Authorization", $"Bearer {session.JwtToken}");
                socket.Options.SetRequestHeader("x-api-key", _angelOne.ApiKey);
                socket.Options.SetRequestHeader("x-client-code", _angelOne.ClientCode);
                socket.Options.SetRequestHeader("x-feed-token", session.FeedToken);
                await socket.ConnectAsync(new Uri(SocketUrl), stoppingToken);
                Volatile.Write(ref _socket, socket);
                Interlocked.Exchange(ref _lastPongUtcTicks, DateTime.UtcNow.Ticks);
                await ResubscribeAsync(socket, stoppingToken);
                _logger.LogInformation("Connected to Angel One market-data websocket.");

                using var sessionCancellation = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                var receiveTask = ReceiveLoopAsync(socket, sessionCancellation.Token);
                var heartbeatTask = HeartbeatLoopAsync(socket, sessionCancellation.Token);
                await Task.WhenAny(receiveTask, heartbeatTask);
                sessionCancellation.Cancel();
                await Task.WhenAll(receiveTask, heartbeatTask);
                if (!stoppingToken.IsCancellationRequested)
                    throw new WebSocketException("Angel One market-data websocket session ended.");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Angel One market-data websocket disconnected; retrying.");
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
            retryDelay = TimeSpan.FromSeconds(Math.Min(maximumDelay.TotalSeconds, retryDelay.TotalSeconds * 2));
        }
    }

    private async Task ResubscribeAsync(ClientWebSocket socket, CancellationToken cancellationToken)
    {
        await _subscriptionGate.WaitAsync(cancellationToken);
        try
        {
            KeyValuePair<int, HashSet<string>>[] groups;
            lock (_subscriptions)
            {
                groups = _subscriptions
                    .Where(pair => pair.Value.Count > 0)
                    .Select(pair => new KeyValuePair<int, HashSet<string>>(
                        pair.Key,
                        new HashSet<string>(pair.Value, StringComparer.OrdinalIgnoreCase)))
                    .ToArray();
            }

            if (groups.Length > 0)
                await SendSubscriptionRequestAsync(socket, SubscribeAction, groups, cancellationToken);
        }
        finally
        {
            _subscriptionGate.Release();
        }
    }

    private async Task SendSubscriptionRequestAsync(
        ClientWebSocket socket,
        int action,
        int exchangeType,
        IEnumerable<string> tokens)
    {
        var request = new SubscriptionRequest
        {
            Action = action,
            Parameters = new SubscriptionParameters
            {
                Mode = SnapQuoteMode,
                TokenList = [new TokenSubscription { ExchangeType = exchangeType, Tokens = tokens.ToList() }]
            }
        };
        await SendTextAsync(socket, JsonSerializer.Serialize(request, _jsonOptions), CancellationToken.None);
    }

    private async Task SendSubscriptionRequestAsync(
        ClientWebSocket socket,
        int action,
        IEnumerable<KeyValuePair<int, HashSet<string>>> groups,
        CancellationToken cancellationToken)
    {
        var request = new SubscriptionRequest
        {
            Action = action,
            Parameters = new SubscriptionParameters
            {
                Mode = SnapQuoteMode,
                TokenList = groups.Select(pair => new TokenSubscription
                {
                    ExchangeType = pair.Key,
                    Tokens = pair.Value.ToList()
                }).ToList()
            }
        };
        await SendTextAsync(socket, JsonSerializer.Serialize(request, _jsonOptions), cancellationToken);
    }

    private async Task ReceiveLoopAsync(ClientWebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[8192];
        while (!cancellationToken.IsCancellationRequested)
        {
            using var frame = new MemoryStream();
            var messageType = WebSocketMessageType.Binary;
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(buffer, cancellationToken);
                if (result.MessageType == WebSocketMessageType.Close)
                    return;
                messageType = result.MessageType;
                if (result.Count > 0)
                    frame.Write(buffer, 0, result.Count);
            }
            while (!result.EndOfMessage);

            var bytes = frame.ToArray();
            if (messageType == WebSocketMessageType.Text)
                HandleTextMessage(bytes);
            else if (messageType == WebSocketMessageType.Binary)
                HandleBinaryMessage(bytes);
        }
    }

    private async Task HeartbeatLoopAsync(ClientWebSocket socket, CancellationToken cancellationToken)
    {
        var heartbeat = TimeSpan.FromSeconds(Math.Max(1, _settings.HeartbeatIntervalSeconds));
        var pongTimeout = TimeSpan.FromSeconds(Math.Max(2, _settings.PongTimeoutSeconds));
        while (!cancellationToken.IsCancellationRequested)
        {
            await Task.Delay(heartbeat, cancellationToken);
            var lastPong = new DateTime(Interlocked.Read(ref _lastPongUtcTicks), DateTimeKind.Utc);
            if (DateTime.UtcNow - lastPong > pongTimeout)
                throw new WebSocketException("Angel One market-data websocket heartbeat timed out.");
            await SendTextAsync(socket, "ping", cancellationToken);
        }
    }

    private async Task SendTextAsync(ClientWebSocket socket, string text, CancellationToken cancellationToken)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        await _sendGate.WaitAsync(cancellationToken);
        try
        {
            if (socket.State == WebSocketState.Open)
                await socket.SendAsync(bytes, WebSocketMessageType.Text, true, cancellationToken);
        }
        catch
        {
            socket.Abort();
            throw;
        }
        finally
        {
            _sendGate.Release();
        }
    }

    private void HandleTextMessage(byte[] bytes)
    {
        var text = Encoding.UTF8.GetString(bytes);
        if (text.Equals("pong", StringComparison.OrdinalIgnoreCase))
            Interlocked.Exchange(ref _lastPongUtcTicks, DateTime.UtcNow.Ticks);
    }

    private void HandleBinaryMessage(byte[] bytes)
    {
        var tick = _parser.Parse(bytes);
        if (tick == null)
            return;

        tick.LastUpdated = DateTime.UtcNow;
        TickReceived?.Invoke(this, tick);
    }

    private static List<string> NormalizeTokens(IEnumerable<string> tokens) => tokens
        .Where(token => !string.IsNullOrWhiteSpace(token))
        .Select(token => token.Trim())
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

    private static int GetExchangeType(string exchange) => exchange.Trim().ToUpperInvariant() switch
    {
        "NSE" => 1,
        "BSE" => 3,
        _ => throw new InvalidOperationException($"Unknown exchange {exchange}.")
    };

    private sealed class SubscriptionRequest
    {
        [JsonPropertyName("correlationID")]
        public string CorrelationId { get; set; } = Guid.NewGuid().ToString("N");
        [JsonPropertyName("action")]
        public int Action { get; set; }
        [JsonPropertyName("params")]
        public SubscriptionParameters Parameters { get; set; } = new();
    }

    private sealed class SubscriptionParameters
    {
        [JsonPropertyName("mode")]
        public int Mode { get; set; }
        [JsonPropertyName("tokenList")]
        public List<TokenSubscription> TokenList { get; set; } = [];
    }

    private sealed class TokenSubscription
    {
        [JsonPropertyName("exchangeType")]
        public int ExchangeType { get; set; }
        [JsonPropertyName("tokens")]
        public List<string> Tokens { get; set; } = [];
    }
}

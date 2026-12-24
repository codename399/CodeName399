using CodeName399.Kite.API.Models;
using CodeName399.Kite.API.Models.Indicator;
using CodeName399.Kite.API.Services;
using CodeName399.Kite.API.WebSocket.Interface;
using Microsoft.AspNetCore.SignalR.Client;

namespace CodeName399.Kite.API.Application.Services;

public sealed class CandleBuilderMarketDataClient : BackgroundService, IMarketDataWebSocketClient
{
    private readonly RawMarketDataArchiveService _rawMarketData;
    private readonly ILogger<CandleBuilderMarketDataClient> _logger;
    private readonly HubConnection _connection;
    private readonly SemaphoreSlim _subscriptionGate = new(1, 1);
    private readonly Dictionary<string, HashSet<string>> _desiredSubscriptions = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _connectionStateGate = new();
    private TaskCompletionSource<bool> _connectionReady = NewSignal();
    private TaskCompletionSource<bool> _closedSignal = NewSignal();

    public CandleBuilderMarketDataClient(
        IConfiguration configuration,
        RawMarketDataArchiveService rawMarketData,
        ILogger<CandleBuilderMarketDataClient> logger)
    {
        _rawMarketData = rawMarketData;
        _logger = logger;
        var baseAddress = new Uri(configuration["CandleBuilderApi:BaseUrl"] ?? "http://127.0.0.1:5005/");
        var builder = new UriBuilder(baseAddress)
        {
            Path = "/hubs/marketdata",
            Query = string.Empty,
            Fragment = string.Empty
        };

        _connection = new HubConnectionBuilder()
            .WithUrl(builder.Uri)
            .WithAutomaticReconnect(new[]
            {
                TimeSpan.Zero,
                TimeSpan.FromSeconds(2),
                TimeSpan.FromSeconds(10),
                TimeSpan.FromSeconds(30)
            })
            .Build();
        _connection.On<MarketTick>("TickReceived", OnTickReceived);
        _connection.On<CompletedMarketCandle>("CandleClosed", candle => CandleReceived?.Invoke(this, candle));
        _connection.Reconnecting += _ =>
        {
            MarkDisconnected();
            return Task.CompletedTask;
        };
        _connection.Reconnected += async _ =>
        {
            MarkConnected();
            await RestoreSubscriptionsAsync(CancellationToken.None);
        };
        _connection.Closed += ex =>
        {
            MarkDisconnected();
            _closedSignal.TrySetResult(true);
            if (ex != null)
                _logger.LogWarning(ex, "Candle Builder SignalR connection closed; reconnecting.");
            return Task.CompletedTask;
        };
    }

    public bool IsConnected => _connection.State == HubConnectionState.Connected;
    public event EventHandler<MarketTick>? TickReceived;
    public event EventHandler<CompletedMarketCandle>? CandleReceived;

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
                await SendSubscriptionCommandAsync("Subscribe", added, exchange, CancellationToken.None);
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
                await SendSubscriptionCommandAsync("Unsubscribe", removed, exchange, CancellationToken.None);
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

    public async Task<List<MarketDataCandidate>> InitializeCandidatesAsync(
        int candidateCount,
        IEnumerable<string> excludedSymbols,
        CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        var candidates = await _connection.InvokeAsync<List<MarketDataCandidate>>(
            "InitializeCandidates",
            candidateCount,
            excludedSymbols.ToList(),
            cancellationToken);
        foreach (var group in candidates.GroupBy(candidate => candidate.Exchange, StringComparer.OrdinalIgnoreCase))
            await SubscribeAsync(group.Select(candidate => candidate.SymbolToken), group.Key);
        return candidates;
    }

    public async Task<List<MarketDataCandidateSnapshot>> GetTopCandidatesAsync(
        int candidateCount,
        IEnumerable<string> excludedSymbols,
        DateTime candleCloseTime,
        CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await _connection.InvokeAsync<List<MarketDataCandidateSnapshot>>(
            "GetTopCandidates",
            candidateCount,
            excludedSymbols.ToList(),
            candleCloseTime,
            cancellationToken);
    }

    public async Task<List<Candle>> GetCompletedCandlesAsync(
        string symbolToken,
        DateTime candleCloseTime,
        CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
        return await _connection.InvokeAsync<List<Candle>>(
            "GetCompletedCandles",
            symbolToken,
            candleCloseTime,
            cancellationToken);
    }

    public async Task<List<Candle>> GetAggregatedCandlesAsync(
        string symbolToken,
        DateTime candleCloseTime,
        TimeSpan interval,
        CancellationToken cancellationToken = default)
    {
        if (interval <= TimeSpan.Zero || interval.TotalMinutes % 1 != 0)
            throw new ArgumentOutOfRangeException(nameof(interval), "Candle interval must be a positive whole number of minutes.");

        await EnsureConnectedAsync(cancellationToken);
        return await _connection.InvokeAsync<List<Candle>>(
            "GetAggregatedCandles",
            symbolToken,
            candleCloseTime,
            checked((int)interval.TotalMinutes),
            cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var retryDelay = TimeSpan.FromSeconds(1);
        while (!stoppingToken.IsCancellationRequested)
        {
            TaskCompletionSource<bool> closedSignal;
            lock (_connectionStateGate)
            {
                closedSignal = _closedSignal = NewSignal();
            }

            try
            {
                await _connection.StartAsync(stoppingToken);
                MarkConnected();
                await RestoreSubscriptionsAsync(stoppingToken);
                _logger.LogInformation("Connected to Candle Builder SignalR hub.");
                retryDelay = TimeSpan.FromSeconds(1);
                await closedSignal.Task.WaitAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Candle Builder SignalR connection failed; reconnecting.");
            }
            finally
            {
                MarkDisconnected();
                if (_connection.State != HubConnectionState.Disconnected)
                    await _connection.StopAsync(CancellationToken.None);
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
            if (snapshot.Count > 0)
            {
                await EnsureConnectedAsync(cancellationToken);
                await _connection.InvokeAsync("SetSubscriptions", snapshot, cancellationToken);
            }
        }
        finally
        {
            _subscriptionGate.Release();
        }
    }

    private async Task SendSubscriptionCommandAsync(
        string method,
        IReadOnlyCollection<string> tokens,
        string exchange,
        CancellationToken cancellationToken)
    {
        await EnsureConnectedAsync(cancellationToken);
        await _connection.InvokeAsync(method, tokens, exchange, cancellationToken);
    }

    private async Task SendSetSubscriptionsAsync(
        IReadOnlyCollection<MarketSubscription> subscriptions,
        CancellationToken cancellationToken)
    {
        await EnsureConnectedAsync(cancellationToken);
        await _connection.InvokeAsync("SetSubscriptions", subscriptions, cancellationToken);
    }

    private async Task EnsureConnectedAsync(CancellationToken cancellationToken)
    {
        while (_connection.State != HubConnectionState.Connected)
        {
            Task waitForConnection;
            lock (_connectionStateGate)
                waitForConnection = _connectionReady.Task;
            await waitForConnection.WaitAsync(cancellationToken);
        }
    }

    private void MarkConnected()
    {
        lock (_connectionStateGate)
            _connectionReady.TrySetResult(true);
    }

    private void MarkDisconnected()
    {
        lock (_connectionStateGate)
        {
            if (_connectionReady.Task.IsCompleted)
                _connectionReady = NewSignal();
        }
    }

    private void OnTickReceived(MarketTick tick)
    {
        _rawMarketData.Record(tick);
        TickReceived?.Invoke(this, tick);
    }

    private static TaskCompletionSource<bool> NewSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public override void Dispose()
    {
        _connection.DisposeAsync().AsTask().GetAwaiter().GetResult();
        base.Dispose();
    }

    private static List<string> Normalize(IEnumerable<string> tokens) => tokens
        .Where(token => !string.IsNullOrWhiteSpace(token))
        .Select(token => token.Trim())
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();
}


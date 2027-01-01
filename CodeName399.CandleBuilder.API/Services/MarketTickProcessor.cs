using System.Threading.Channels;
using CodeName399.CandleBuilder.API.Domain;

namespace CodeName399.CandleBuilder.API.Services;

public sealed class MarketTickProcessor : BackgroundService
{
    private readonly AngelMarketDataWebSocketClient _webSocket;
    private readonly MarketCandleBuilder _candleBuilder;
    private readonly MarketTickBroadcaster _broadcaster;
    private readonly MarketDataCandidateService _candidates;
    private readonly ILogger<MarketTickProcessor> _logger;
    // The websocket callback is synchronous, so it cannot wait for channel capacity.
    // Separate unbounded queues keep historical backfill from delaying live tick delivery.
    private readonly Channel<MarketTick> _ticksForCandles = Channel.CreateUnbounded<MarketTick>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = false,
        AllowSynchronousContinuations = false
    });
    private readonly Channel<MarketTick> _ticksForBroadcast = Channel.CreateUnbounded<MarketTick>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = false,
        AllowSynchronousContinuations = false
    });

    public MarketTickProcessor(
        AngelMarketDataWebSocketClient webSocket,
        MarketCandleBuilder candleBuilder,
        MarketTickBroadcaster broadcaster,
        MarketDataCandidateService candidates,
        ILogger<MarketTickProcessor> logger)
    {
        _webSocket = webSocket;
        _candleBuilder = candleBuilder;
        _broadcaster = broadcaster;
        _candidates = candidates;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _webSocket.TickReceived += OnTickReceived;
        try
        {
            await Task.WhenAll(
                ProcessCandlesAsync(stoppingToken),
                BroadcastTicksAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            _webSocket.TickReceived -= OnTickReceived;
        }
    }

    private void OnTickReceived(object? sender, MarketTick tick)
    {
        if (!_ticksForCandles.Writer.TryWrite(tick) || !_ticksForBroadcast.Writer.TryWrite(tick))
            _logger.LogCritical("Candle Builder tick channel is closed; received tick cannot be queued. Token={Token}", tick.SymbolToken);
    }

    private async Task ProcessCandlesAsync(CancellationToken cancellationToken)
    {
        await foreach (var tick in _ticksForCandles.Reader.ReadAllAsync(cancellationToken))
        {
            await _candleBuilder.ProcessTickAsync(tick, cancellationToken);
            _candidates.RecordTick(tick);
        }
    }

    private async Task BroadcastTicksAsync(CancellationToken cancellationToken)
    {
        await foreach (var tick in _ticksForBroadcast.Reader.ReadAllAsync(cancellationToken))
        {
            var retryDelay = TimeSpan.FromMilliseconds(250);
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await _broadcaster.PublishTickAsync(tick, cancellationToken);
                    break;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to forward market tick to Kite API; retaining it for retry. Token={Token} Sequence={SequenceNumber}",
                        tick.SymbolToken, tick.SequenceNumber);
                    await Task.Delay(retryDelay, cancellationToken);
                    retryDelay = TimeSpan.FromSeconds(Math.Min(retryDelay.TotalSeconds * 2, 5));
                }
            }
        }
    }
}

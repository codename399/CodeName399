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
    private readonly Channel<MarketTick> _ticks = Channel.CreateBounded<MarketTick>(new BoundedChannelOptions(50000)
    {
        FullMode = BoundedChannelFullMode.Wait,
        SingleReader = true,
        SingleWriter = false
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
            await foreach (var tick in _ticks.Reader.ReadAllAsync(stoppingToken))
            {
                await _candleBuilder.ProcessTickAsync(tick, stoppingToken);
                _candidates.RecordTick(tick);
                await _broadcaster.PublishTickAsync(tick, stoppingToken);
            }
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
        if (!_ticks.Writer.TryWrite(tick))
            _logger.LogError("Candle Builder tick processing queue is full. Token={Token}", tick.SymbolToken);
    }
}

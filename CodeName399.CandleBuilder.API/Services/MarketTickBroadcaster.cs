using System.Collections.Concurrent;
using System.Threading.Channels;
using CodeName399.CandleBuilder.API.Domain;

namespace CodeName399.CandleBuilder.API.Services;

public sealed class MarketTickBroadcaster
{
    private readonly ConcurrentDictionary<Guid, Channel<MarketTick>> _clients = new();
    private readonly ILogger<MarketTickBroadcaster> _logger;

    public MarketTickBroadcaster(ILogger<MarketTickBroadcaster> logger)
    {
        _logger = logger;
    }

    public ClientSubscription Subscribe()
    {
        var id = Guid.NewGuid();
        var channel = Channel.CreateBounded<MarketTick>(new BoundedChannelOptions(10000)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });
        _clients[id] = channel;
        return new ClientSubscription(id, channel.Reader);
    }

    public void Publish(MarketTick tick)
    {
        foreach (var client in _clients)
        {
            if (!client.Value.Writer.TryWrite(tick))
                _logger.LogError("Market tick stream queue is full; tick was not sent to connected consumer. Token={Token}", tick.SymbolToken);
        }
    }

    public void Unsubscribe(Guid id)
    {
        if (_clients.TryRemove(id, out var channel))
            channel.Writer.TryComplete();
    }

    public sealed record ClientSubscription(Guid Id, ChannelReader<MarketTick> Reader);
}

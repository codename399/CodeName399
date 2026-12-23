using System.Buffers.Binary;
using System.Text;
using CodeName399.CandleBuilder.API.Domain;

namespace CodeName399.CandleBuilder.API.Services;

public sealed class AngelBinaryParser
{
    private readonly ILogger<AngelBinaryParser> _logger;

    public AngelBinaryParser(ILogger<AngelBinaryParser> logger)
    {
        _logger = logger;
    }

    public MarketTick? Parse(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < 51)
            return null;

        var mode = packet[0];
        if (mode == 0)
            return null;

        try
        {
            var tick = new MarketTick
            {
                MarketDataMode = mode,
                ExchangeType = packet[1],
                SymbolToken = ReadToken(packet),
                SequenceNumber = ReadInt64(packet, 27),
                ExchangeTime = DateTimeOffset.FromUnixTimeMilliseconds(ReadInt64(packet, 35)).UtcDateTime,
                Ltp = ReadInt64(packet, 43) / 100m
            };

            switch (mode)
            {
                case 2:
                case 3:
                    ParseQuote(packet, tick);
                    break;
                case 4:
                    ParseDepth(packet, tick);
                    break;
            }

            return tick;
        }
        catch (ArgumentOutOfRangeException ex)
        {
            _logger.LogWarning(ex, "Ignoring malformed Angel One market-data packet. Length={Length}", packet.Length);
            return null;
        }
    }

    private static void ParseQuote(ReadOnlySpan<byte> packet, MarketTick tick)
    {
        if (packet.Length < 123)
            return;

        tick.LastTradedQuantity = ReadInt64(packet, 51);
        tick.AveragePrice = ReadInt64(packet, 59) / 100m;
        tick.DayVolume = ReadInt64(packet, 67);
        tick.Volume = tick.DayVolume;
        tick.TotalBuyQuantity = BitConverter.Int64BitsToDouble(ReadInt64(packet, 75));
        tick.TotalSellQuantity = BitConverter.Int64BitsToDouble(ReadInt64(packet, 83));
        tick.Open = ReadInt64(packet, 91) / 100m;
        tick.High = ReadInt64(packet, 99) / 100m;
        tick.Low = ReadInt64(packet, 107) / 100m;
        tick.Close = ReadInt64(packet, 115) / 100m;
        tick.PreviousClose = tick.Close;

        if (packet.Length >= 347)
            ParseFiveLevelDepth(packet, tick, 147, 10);
    }

    private static void ParseDepth(ReadOnlySpan<byte> packet, MarketTick tick)
    {
        if (packet.Length > 43)
            ParseFiveLevelDepth(packet, tick, 43, Math.Min(20, (packet.Length - 43) / 20));
    }

    private static void ParseFiveLevelDepth(ReadOnlySpan<byte> packet, MarketTick tick, int start, int count)
    {
        for (var index = 0; index < count && start + ((index + 1) * 20) <= packet.Length; index++)
        {
            var offset = start + (index * 20);
            var flag = BinaryPrimitives.ReadUInt16LittleEndian(packet.Slice(offset, 2));
            var quantity = ReadInt64(packet, offset + 2);
            var price = ReadInt64(packet, offset + 10) / 100m;
            var orderCount = BinaryPrimitives.ReadUInt16LittleEndian(packet.Slice(offset + 18, 2));
            if (price <= 0m || quantity < 0)
                continue;

            var level = new MarketDepthLevel
            {
                Price = price,
                Quantity = quantity,
                OrderCount = orderCount
            };
            if (flag == 0)
            {
                if (tick.AskDepth.Count < 5)
                    tick.AskDepth.Add(level);
            }
            else if (tick.BidDepth.Count < 5)
            {
                tick.BidDepth.Add(level);
            }
        }

        if (tick.BidDepth.Count > 0)
            tick.Bid = tick.BidDepth.Max(level => level.Price);
        if (tick.AskDepth.Count > 0)
            tick.Ask = tick.AskDepth.Min(level => level.Price);
    }

    private static long ReadInt64(ReadOnlySpan<byte> packet, int offset) =>
        packet.Length < offset + 8 ? 0 : BinaryPrimitives.ReadInt64LittleEndian(packet.Slice(offset, 8));

    private static string ReadToken(ReadOnlySpan<byte> packet) =>
        packet.Length < 27 ? string.Empty : Encoding.ASCII.GetString(packet.Slice(2, 25)).TrimEnd('\0').Trim();
}

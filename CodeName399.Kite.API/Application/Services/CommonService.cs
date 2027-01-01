namespace CodeName399.Kite.API.Application.Services
{
    using System.Globalization;
    using CodeName399.Kite.API.Constants;
    using CodeName399.Kite.API.Extensions;
    using CodeName399.Kite.API.Helpers;
    using CodeName399.Kite.API.Models;
    using CodeName399.Kite.API.Models.Indicator;
    using CodeName399.Kite.API.Models.WebSocketOrder;
    using CodeName399.Kite.API.Repository;
    using CodeName399.Kite.API.Services;
    using CodeName399.Kite.API.Services.Brokerage;
    using CodeName399.Kite.API.WebSocket.Interface;
    using Microsoft.Extensions.Options;

    public class CommonService
    {
        private readonly ILogger<CommonService> _logger;

        private readonly AngelOneConfiguration _options;

        private readonly IAngelOneService _angel;

        private readonly TradingSettingsProvider _settings;

        private readonly RequestHelper _requestHelper;

        private readonly ITradeOrderFileRepository _tradeOrderFileRepository;

        private readonly OrderStatusCache _orderStatusCache;

        private readonly RawMarketDataArchiveService _rawMarketData;

        private readonly TradeCloseHistoryStore _tradeCloseStore;

        private readonly IMarketDataWebSocketClient _webSocket;

        private readonly MarketQuotePublisher _quotePublisher;

        private readonly CandleBuilderApiClient _candleBuilder;

        protected readonly IBrokerageCalculatorService _brokerage;

        private static readonly TimeZoneInfo IndianTimeZone =
    TimeZoneInfo.FindSystemTimeZoneById(
        OperatingSystem.IsWindows()
            ? "India Standard Time"
            : "Asia/Kolkata");

        private readonly SemaphoreSlim _buyExecutionSemaphore = new(1, 1);
        private readonly HashSet<string> _reservedTradeSymbols = new(StringComparer.OrdinalIgnoreCase);
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (MarketQuoteData Quote, List<Candle> Candles, decimal EntryPrice)> _entryWatchlist =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _entryTickInProgress =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Candle> _entryActiveCandles =
            new(StringComparer.OrdinalIgnoreCase);

        // Remembers the last quantity/entry-price combination rejected by the
        // one-paisa-after-charges gate. Re-evaluate only after market depth or
        // entry price improves, preventing repeated margin/charge API work on
        // identical matching ticks.
        private sealed record RejectedQuantityState(int Quantity, decimal EntryPrice);
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, RejectedQuantityState> _rejectedQuantities =
            new(StringComparer.OrdinalIgnoreCase);

        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> _lastVwapExitEvaluation =
            new(StringComparer.OrdinalIgnoreCase);

        public CommonService(
            ILogger<CommonService> logger,
            IOptions<AngelOneConfiguration> options,
        IAngelOneService angel,
        TradingSettingsProvider settings,
        RequestHelper requestHelper,
        ITradeOrderFileRepository tradeOrderFileRepository,
        OrderStatusCache orderStatusCache,
        RawMarketDataArchiveService rawMarketData,
        IBrokerageCalculatorService brokerage,
        TradeCloseHistoryStore tradeCloseStore,
        IMarketDataWebSocketClient webSocket,
        MarketQuotePublisher quotePublisher,
        CandleBuilderApiClient candleBuilder
        )
        {
            _logger = logger;
            _options = options.Value;
            _angel = angel;
            _settings = settings;
            _requestHelper = requestHelper;
            _tradeOrderFileRepository = tradeOrderFileRepository;
            _orderStatusCache = orderStatusCache;
            _rawMarketData = rawMarketData;
            _brokerage = brokerage;
            _tradeCloseStore = tradeCloseStore;
            _webSocket = webSocket;
            _quotePublisher = quotePublisher;
            _candleBuilder = candleBuilder;
        }

        public DateTime GetIndianTime()
        {
            return TimeZoneInfo.ConvertTimeFromUtc(
                DateTime.UtcNow,
                IndianTimeZone);
        }

        public DateTime GetNextCandleCloseTime()
        {
            var indianTime = GetIndianTime();
            return new DateTime(
                indianTime.Year,
                indianTime.Month,
                indianTime.Day,
                indianTime.Hour,
                indianTime.Minute,
                0,
                DateTimeKind.Unspecified).AddMinutes(1);
        }

        public TimeSpan GetDelayUntilCandleClose(DateTime candleCloseTime)
        {
            var delay = candleCloseTime - GetIndianTime();
            return delay > TimeSpan.Zero ? delay : TimeSpan.Zero;
        }

        public TimeSpan GetDelayUntilNextCandleClose() =>
            GetDelayUntilCandleClose(GetNextCandleCloseTime());

        public async Task<Dictionary<string, TradeOrder>> GetOwnedStocksAsync()
        {
            var owned = new Dictionary<string, TradeOrder>(StringComparer.OrdinalIgnoreCase);
            foreach (var trade in await _tradeOrderFileRepository.GetOpenTradesAsync())
            {
                if (!string.IsNullOrWhiteSpace(trade.Symbol))
                    owned[trade.Symbol.Trim().ToUpperInvariant()] = trade;
            }

            var netBySymbol = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var latestBuyBySymbol = new Dictionary<string, OrderStatusMessage>(StringComparer.OrdinalIgnoreCase);
            foreach (var order in _orderStatusCache.GetAll())
            {
                if (string.IsNullOrWhiteSpace(order.Symbol) || order.FilledQuantity <= 0)
                    continue;
                var status = order.Status?.Trim() ?? string.Empty;
                if (!status.Equals("COMPLETE", StringComparison.OrdinalIgnoreCase)
                    && !status.Equals("PARTIALLY_FILLED", StringComparison.OrdinalIgnoreCase)
                    && !status.Equals("PARTIALLY FILLED", StringComparison.OrdinalIgnoreCase))
                    continue;

                var symbol = order.Symbol.Trim().ToUpperInvariant();
                var sign = order.TransactionType.Equals("BUY", StringComparison.OrdinalIgnoreCase) ? 1
                    : order.TransactionType.Equals("SELL", StringComparison.OrdinalIgnoreCase) ? -1 : 0;
                if (sign == 0) continue;

                netBySymbol[symbol] = netBySymbol.GetValueOrDefault(symbol) + sign * order.FilledQuantity;
                if (sign > 0 && (!latestBuyBySymbol.TryGetValue(symbol, out var previous)
                    || order.UpdatedTime >= previous.UpdatedTime))
                    latestBuyBySymbol[symbol] = order;
            }

            foreach (var position in netBySymbol.Where(x => x.Value > 0))
            {
                if (owned.ContainsKey(position.Key) || !latestBuyBySymbol.TryGetValue(position.Key, out var buy))
                    continue;

                owned[position.Key] = new TradeOrder
                {
                    Symbol = position.Key,
                    SymbolToken = buy.SymbolToken,
                    Exchange = string.IsNullOrWhiteSpace(buy.Exchange) ? "NSE" : buy.Exchange,
                    OrderType = string.IsNullOrWhiteSpace(buy.OrderType) ? "MARKET" : buy.OrderType,
                    Quantity = position.Value,
                    EntryPrice = buy.AveragePrice,
                    EntryTime = buy.UpdatedTime,
                    ExecutionMode = "Live"
                };
            }

            return owned;
        }

        public (List<MarketQuoteData> Quotes, Dictionary<string, List<Candle>> Candles) PrepareEntryCandidates(
            IEnumerable<MarketDataCandidateSnapshot> candidates)
        {
            var quotes = new List<MarketQuoteData>();
            var candlesByToken = new Dictionary<string, List<Candle>>(StringComparer.OrdinalIgnoreCase);
            foreach (var candidate in candidates ?? [])
            {
                var tick = candidate.Tick;
                if (tick == null || string.IsNullOrWhiteSpace(tick.SymbolToken))
                    continue;

                var quote = new MarketQuoteData
                {
                    SymbolToken = tick.SymbolToken,
                    TradingSymbol = tick.TradingSymbol,
                    Exchange = tick.ExchangeType == 3 ? "BSE" : "NSE",
                    Ltp = tick.Ltp,
                    Bid = tick.Bid,
                    Ask = tick.Ask,
                    SequenceNumber = tick.SequenceNumber,
                    ExchangeTime = tick.ExchangeTime,
                    MarketDataMode = tick.MarketDataMode,
                    Open = tick.Open,
                    High = tick.High,
                    Low = tick.Low,
                    Close = tick.Close,
                    LastTradedQuantity = tick.LastTradedQuantity,
                    AveragePrice = tick.AveragePrice,
                    DayVolume = tick.DayVolume,
                    TotalBuyQuantity = tick.TotalBuyQuantity,
                    TotalSellQuantity = tick.TotalSellQuantity,
                    Volume = tick.Volume > 0 ? tick.Volume : tick.DayVolume,
                    TradeVolume = tick.Volume,
                    PreviousClose = tick.PreviousClose,
                    QuoteTimeUtc = tick.LastUpdated,
                    Depth = new MarketQuoteDepth
                    {
                        Buy = tick.BidDepth.Select(level => new MarketQuoteDepthLevel
                        {
                            Price = level.Price,
                            Quantity = level.Quantity,
                            Orders = level.OrderCount
                        }).ToList(),
                        Sell = tick.AskDepth.Select(level => new MarketQuoteDepthLevel
                        {
                            Price = level.Price,
                            Quantity = level.Quantity,
                            Orders = level.OrderCount
                        }).ToList()
                    },
                    Footprint = candidate.Footprint
                };
                var stockCandles = candidate.Candles ?? [];
                quotes.Add(quote);
                candlesByToken[quote.SymbolToken] = stockCandles;
                UpdateQuoteIndicators(quote, stockCandles);
            }

            return (quotes, candlesByToken);
        }

        private void UpdateQuoteIndicators(MarketQuoteData quote, List<Candle> completedCandles)
        {
            if (completedCandles.Count < 10)
            {
                _logger.LogDebug(
                    "Skipping indicator update for {Symbol} (token {Token}): {Count} completed WebSocket candles; 10 required.",
                    quote.TradingSymbol, quote.SymbolToken, completedCandles.Count);
                return;
            }

            var previousCandles = completedCandles.Take(completedCandles.Count - 1).ToList();
            quote.Ema5 = Math.Round(EmaCalculator.Calculate(completedCandles.Select(c => c.Close).ToList(), 5), 6, MidpointRounding.AwayFromZero);
            quote.PreviousCandleEma5 = Math.Round(EmaCalculator.Calculate(previousCandles.Select(c => c.Close).ToList(), 5), 6, MidpointRounding.AwayFromZero);
            quote.Ema9 = Math.Round(EmaCalculator.Calculate(completedCandles.Select(c => c.Close).ToList(), 9), 6, MidpointRounding.AwayFromZero);
            quote.Ema21 = Math.Round(EmaCalculator.Calculate(completedCandles.Select(c => c.Close).ToList(), 21), 6, MidpointRounding.AwayFromZero);
            quote.PreviousCandleEma9 = Math.Round(EmaCalculator.Calculate(previousCandles.Select(c => c.Close).ToList(), 9), 6, MidpointRounding.AwayFromZero);
            quote.PreviousCandleEma21 = Math.Round(EmaCalculator.Calculate(previousCandles.Select(c => c.Close).ToList(), 21), 6, MidpointRounding.AwayFromZero);
            var calculatedVwap = EntryStrategyService.CalculateSessionVwap(completedCandles, _settings.Current.MarketOpenTime);
            quote.Vwap = quote.AveragePrice > 0m
                ? Math.Round(quote.AveragePrice, 6, MidpointRounding.AwayFromZero)
                : Math.Round(calculatedVwap, 6, MidpointRounding.AwayFromZero);
        }

        public void ConfigureEntryWatchlist(IEnumerable<MarketQuoteData> quotes, Dictionary<string, List<Candle>> candles)
        {
            var refreshed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var quote in quotes)
            {
                if (string.IsNullOrWhiteSpace(quote.SymbolToken)) continue;
                var stockCandles = candles.TryGetValue(quote.SymbolToken, out var loaded)
                    ? loaded : new List<Candle>();
                var completed = stockCandles
                    .Where(c => c != null && c.Low > 0m && c.Close > 0m)
                    .GroupBy(c => c.Timestamp)
                    .Select(g => g.Last())
                    .OrderBy(c => c.Timestamp)
                    .TakeLast(500)
                    .ToList();

                var entryPrice = quote.Ltp;
                _entryWatchlist[quote.SymbolToken] = (quote, completed, entryPrice);
                refreshed.Add(quote.SymbolToken);
                _logger.LogInformation("ENTRY WATCH UPDATED IST={Time:yyyy-MM-dd HH:mm:ss} Symbol={Symbol} Token={Token} EntryPrice={EntryPrice:F2} CandleCount={CandleCount}",
                    GetIndianTime(), quote.TradingSymbol, quote.SymbolToken, entryPrice, stockCandles.Count);
            }

            foreach (var token in _entryWatchlist.Keys)
                if (!refreshed.Contains(token))
                    _entryWatchlist.TryRemove(token, out _);
        }

        public async Task PlaceBuyOrders(HashSet<MarketQuoteData> quotes, Dictionary<string, List<Candle>> candles)
        {
            foreach (var batch in quotes.Chunk(_settings.Current.BuyBatchSize))
            {
                var batchTasks = batch.Select(async quote =>
                {
                    await _buyExecutionSemaphore.WaitAsync();
                    try
                    {
                        var openTrades = await GetOwnedStocksAsync();
                        _reservedTradeSymbols.RemoveWhere(symbol =>
                            !openTrades.ContainsKey(symbol));
                        var effectiveOpenTrades = openTrades.Count
                            + _reservedTradeSymbols.Count(symbol => !openTrades.ContainsKey(symbol));
                        var maxTrades = Math.Max(1, _settings.Current.MaxTrades);
                        if (effectiveOpenTrades >= maxTrades)
                        {
                            _logger.LogInformation("BUY SKIPPED Symbol={Symbol} Reason=MaxTradesReached OpenTrades={OpenTrades} ReservedTrades={ReservedTrades} EffectiveOpenTrades={EffectiveOpenTrades} MaxTrades={MaxTrades}", quote.TradingSymbol, openTrades.Count, _reservedTradeSymbols.Count, effectiveOpenTrades, maxTrades);
                            return;
                        }
                        var quoteCandles = candles.TryGetValue(quote.SymbolToken, out var loadedCandles)
                            ? loadedCandles
                            : new List<Candle>();

                        var entrySatisfied = EntryStrategyService.TryGetEntryReason(
                            quote, quoteCandles, _settings.Current,
                            out var entryPrice, out var entryReason);

                        _logger.LogInformation(
                            "ENTRY PRICE EVALUATION IST={Time:yyyy-MM-dd HH:mm:ss.fff} Symbol={Symbol} Token={Token} LTP={Ltp:F2} EntryPrice={EntryPrice:F2} CandleCount={CandleCount} EntryConditionSatisfied={Satisfied} Reason={Reason}",
                            GetIndianTime(), quote.TradingSymbol, quote.SymbolToken, quote.Ltp, entryPrice, quoteCandles.Count, entrySatisfied, entryReason);
                        if (!entrySatisfied) return;

                        var (quantity, margin, ltp) = await GetQuantitesAndMargin(quote, quoteCandles, entryPrice);

                        if (quantity <= 0)
                        {
                            _logger.LogWarning(
                                "BUY NOT PLACED Symbol={Symbol} Token={Token} Gate=QuantityAndProfitability Reason=QuantityCalculationReturnedZero",
                                quote.TradingSymbol, quote.SymbolToken);
                        }

                        if (quantity > 0)
                        {
                            quote.Quantity = quantity;
                            quote.TotalInvestment = margin;
                            quote.Ltp = ltp;

                            var tradeOrder = MarketQuoteData.ToTradeOrder(quote, _settings.Current.EnableAutoTrading);
                            if (string.IsNullOrWhiteSpace(tradeOrder.Symbol))
                                tradeOrder.Symbol = string.IsNullOrWhiteSpace(quote.TradingSymbol)
                                    ? "UNKNOWN-SYMBOL"
                                    : quote.TradingSymbol.Trim();
                            tradeOrder.EntryReason = entryReason;
                            tradeOrder.EntryPrice = entryPrice;
                            tradeOrder.StopLoss = Math.Round(entryPrice - (quote.LowestPriceChange * 2m), 2, MidpointRounding.AwayFromZero);
                            tradeOrder.TargetPrice = Math.Round(entryPrice + (quote.LowestPriceChange * 2m), 2, MidpointRounding.AwayFromZero);
                            tradeOrder.TrailingStopLoss = 0m;

                            _logger.LogInformation(
                                "BUY DECISION ACCEPTED IST={Time:yyyy-MM-dd HH:mm:ss.fff} Symbol={Symbol} Token={Token} Quantity={Quantity} EntryPrice={EntryPrice:F4} Margin={Margin:F2} StopLoss={StopLoss:F4} TargetPrice={TargetPrice:F4} AutoTrading={AutoTrading} ExecutionMode={ExecutionMode} EntryReason={EntryReason}",
                                GetIndianTime(), tradeOrder.Symbol, tradeOrder.SymbolToken,
                                tradeOrder.Quantity, tradeOrder.EntryPrice, tradeOrder.TotalInvestment,
                                tradeOrder.StopLoss, tradeOrder.TargetPrice,
                                _settings.Current.EnableAutoTrading, tradeOrder.ExecutionMode, tradeOrder.EntryReason);

                            if (_settings.Current.EnableAutoTrading)
                            {
                                // Persist the intended position before the broker side effect.
                                // If the request times out, retaining this record prevents a duplicate buy
                                // while broker/order-websocket reconciliation determines whether it filled.
                                await _tradeOrderFileRepository.SaveAsync(tradeOrder);
                                _reservedTradeSymbols.Add(tradeOrder.Symbol);

                                var orderTag = $"CN399-BUY-{Guid.NewGuid():N}"[..19];
                                PlaceOrderResponse buyResponse;
                                try
                                {
                                    _logger.LogInformation(
                                        "LIVE BUY ORDER REQUEST IST={Time:yyyy-MM-dd HH:mm:ss.fff} Symbol={Symbol} Token={Token} Quantity={Quantity} Exchange={Exchange} Product=INTRADAY OrderType=MARKET Tag={OrderTag}",
                                        GetIndianTime(), tradeOrder.Symbol, tradeOrder.SymbolToken,
                                        tradeOrder.Quantity, tradeOrder.Exchange, orderTag);
                                    buyResponse = await _angel.PlaceOrderAsync(
                                        new PlaceOrderRequest
                                        {
                                            TradingSymbol = tradeOrder.Symbol,
                                            SymbolToken = tradeOrder.SymbolToken,
                                            Exchange = tradeOrder.Exchange,
                                            TransactionType = "BUY",
                                            Quantity = tradeOrder.Quantity,
                                            OrderType = "MARKET",
                                            ProductType = "INTRADAY",
                                            Duration = "DAY",
                                            Variety = "NORMAL",
                                            OrderTag = orderTag
                                        },
                                        forceLive: true);
                                }
                                catch (Exception orderException)
                                {
                                    _logger.LogError(orderException,
                                        "LIVE BUY ORDER RESULT UNKNOWN Symbol={Symbol} Quantity={Quantity}; persisted trade retained for reconciliation.",
                                        tradeOrder.Symbol, tradeOrder.Quantity);
                                    return;
                                }

                                if (buyResponse?.Status != true)
                                {
                                    await _tradeOrderFileRepository.DeleteAsync(tradeOrder.Symbol);
                                    _reservedTradeSymbols.Remove(tradeOrder.Symbol);
                                    _logger.LogError(
                                        "LIVE BUY ORDER REJECTED Symbol={Symbol} Quantity={Quantity} Message={Message}",
                                        tradeOrder.Symbol, tradeOrder.Quantity, buyResponse?.Message);
                                    return;
                                }

                                _logger.LogInformation(
                                    "LIVE BUY ORDER SUBMITTED Symbol={Symbol} Quantity={Quantity} OrderId={OrderId} UniqueOrderId={UniqueOrderId}",
                                    tradeOrder.Symbol, tradeOrder.Quantity,
                                    buyResponse.Data?.OrderId, buyResponse.Data?.UniqueOrderId);
                            }
                            else
                            {
                                await _tradeOrderFileRepository.SaveAsync(tradeOrder);
                                _reservedTradeSymbols.Add(tradeOrder.Symbol);
                            }

                            await _quotePublisher.SetOwnedAsync(tradeOrder.SymbolToken, tradeOrder.Quantity, tradeOrder.TotalInvestment, tradeOrder.StopLoss);
                            // Ensure the newly opened position receives live ticks for immediate exit monitoring.
                            await _webSocket.SubscribeAsync([tradeOrder.SymbolToken], tradeOrder.Exchange);

                            var emailSymbol = string.IsNullOrWhiteSpace(tradeOrder.Symbol)
                                ? "UNKNOWN-SYMBOL"
                                : tradeOrder.Symbol;
                            EmailHelper.SendTradeEmail(
                                EmailHelper.BuildBuyOrderEmail(tradeOrder),
                                _settings.Current,
                                $"{tradeOrder.ExecutionMode} EXECUTED {emailSymbol}",
                                true);
                        }
                    }
                    finally
                    {
                        _buyExecutionSemaphore.Release();
                    }
                });

                await Task.WhenAll(batchTasks);
            }
        }

        private async Task<(int Quantity, decimal Margin, decimal Ltp)> GetQuantitesAndMargin(
            MarketQuoteData quote, List<Candle> candles, decimal entryPrice)
        {
            if (entryPrice <= 0m) return (0, 0m, 0m);

            // q2: sum displayed ask quantity available at or below the planned entry price.
            var askLevels = GetValidAskLevels(quote);
            var q2Long = askLevels.Where(x => x.Price <= entryPrice).Sum(x => (long)x.Quantity);
            var q2 = (int)Math.Clamp(q2Long, 0L, int.MaxValue);
            if (q2 <= 0)
            {
                _logger.LogDebug("QUANTITY CHECK SKIPPED Symbol={Symbol} Reason=NoMarketQuantityAtEntryPrice EntryPrice={EntryPrice:F2}", quote.TradingSymbol, entryPrice);
                return (0, 0m, 0m);
            }

            // If the last attempt was rejected for insufficient profit after
            // charges, do not repeat margin and brokerage calculations until
            // either available market quantity or the entry price improves.
            if (_rejectedQuantities.TryGetValue(quote.SymbolToken, out var rejected)
                && q2 >= rejected.Quantity
                && entryPrice >= rejected.EntryPrice)
            {
                _logger.LogDebug(
                    "QUANTITY REJECTION UNCHANGED Symbol={Symbol} Token={Token} CurrentMarketQuantity={CurrentQuantity} RejectedQuantity={RejectedQuantity} CurrentEntryPrice={EntryPrice:F2} RejectedEntryPrice={RejectedEntryPrice:F2}; skipping margin and charge recalculation.",
                    quote.TradingSymbol, quote.SymbolToken, q2, rejected.Quantity, entryPrice, rejected.EntryPrice);
                return (0, 0m, 0m);
            }

            if (_rejectedQuantities.TryGetValue(quote.SymbolToken, out rejected))
            {
                _logger.LogInformation(
                    "QUANTITY REJECTION IMPROVED Symbol={Symbol} Token={Token} CurrentMarketQuantity={CurrentQuantity} RejectedQuantity={RejectedQuantity} CurrentEntryPrice={EntryPrice:F2} RejectedEntryPrice={RejectedEntryPrice:F2}; recalculating margin and charges.",
                    quote.TradingSymbol, quote.SymbolToken, q2, rejected.Quantity, entryPrice, rejected.EntryPrice);
            }

            // Only query balance/margin after the rejection gate has
            // established that market quantity or entry price has improved.
            var availableBalance = await _angel.GetAvailableBalanceAsync();
            if (availableBalance <= 0m)
            {
                _logger.LogWarning("ORDER BLOCKED Symbol={Symbol} Reason=NoAvailableBalance Balance={Balance:F2}", quote.TradingSymbol, availableBalance);
                return (0, 0m, 0m);
            }
            var q1 = await FindMaximumAffordableQuantityAsync(quote, int.MaxValue, availableBalance, entryPrice);
            if (q1.Quantity <= 0) return (0, 0m, 0m);

            var quantity = Math.Min(q1.Quantity, q2);
            if (quantity <= 0)
            {
                _logger.LogWarning("ORDER BLOCKED Symbol={Symbol} Reason=NoMarketQuantityAtEntryPrice EntryPrice={EntryPrice:F2} Q1={Q1} Q2={Q2}", quote.TradingSymbol, entryPrice, q1.Quantity, q2);
                return (0, 0m, 0m);
            }

            var margin = quantity == q1.Quantity ? q1.Margin : await _angel.GetRequiredMarginAsync(
                quote.SymbolToken, quantity, entryPrice, quote.Exchange, "INTRADAY", "BUY");
            var lowestPriceChange = GetLowestPriceChange(quote, candles);
            if (lowestPriceChange <= 0m)
                return (0, 0m, 0m);

            var targetPrice = entryPrice + (lowestPriceChange * 2m);
            var buyCharges = await _brokerage.CalculateAsync(quote.TradingSymbol, quote.SymbolToken, entryPrice, quantity, BrokerageTransactionType.Buy, quote.Exchange, "INTRADAY");
            var sellCharges = await _brokerage.CalculateAsync(quote.TradingSymbol, quote.SymbolToken, targetPrice, quantity, BrokerageTransactionType.Sell, quote.Exchange, "INTRADAY");
            var totalCharges = buyCharges.TotalCharges + sellCharges.TotalCharges;
            var moveValue = quantity * (lowestPriceChange);

            _logger.LogInformation("QUANTITY CHECK Symbol={Symbol} EntryPrice={EntryPrice:F2} Q1Affordable={Q1} Q2Market={Q2} Quantity={Quantity} Balance={Balance:F2} Margin={Margin:F2} BuyCharges={BuyCharges:F2} SellCharges={SellCharges:F2} LowestPriceChange={LowestPriceChange:F6} MoveValue={MoveValue:F2}",
                quote.TradingSymbol, entryPrice, q1.Quantity, q2, quantity, availableBalance, margin, buyCharges.TotalCharges, sellCharges.TotalCharges, lowestPriceChange, moveValue);

            if (moveValue <= totalCharges)
            {
                _rejectedQuantities[quote.SymbolToken] = new RejectedQuantityState(quantity, entryPrice);
                _logger.LogWarning("ORDER BLOCKED Symbol={Symbol} Reason=LowestPriceChangeDoesNotCoverCharges Quantity={Quantity} EntryPrice={EntryPrice:F2} LowestPriceChange={LowestPriceChange:F6} MoveValue={MoveValue:F2} TotalCharges={Charges:F2}; retry only when quantity or entry price decreases.", quote.TradingSymbol, quantity, entryPrice, lowestPriceChange, moveValue, totalCharges);
                return (0, 0m, 0m);
            }

            _rejectedQuantities.TryRemove(quote.SymbolToken, out _);
            quote.EstimatedCharges = totalCharges;
            quote.Quantity = quantity;
            quote.TotalInvestment = margin;
            quote.Ltp = entryPrice;
            quote.LowestPriceChange = lowestPriceChange;
            return (quantity, margin, entryPrice);
        }

        private async Task<(int Quantity, decimal Margin)> FindMaximumAffordableQuantityAsync(
            MarketQuoteData quote,
            int maximumMarketQuantity,
            decimal availableBalance,
            decimal marginalPrice)
        {
            if (maximumMarketQuantity <= 0 || availableBalance <= 0m || marginalPrice <= 0m)
                return (0, 0m);

            async Task<decimal?> GetMarginAsync(int quantity)
            {
                try
                {
                    var margin = await _angel.GetRequiredMarginAsync(
                        quote.SymbolToken, quantity, marginalPrice,
                        quote.Exchange, "INTRADAY", "BUY");
                    _logger.LogInformation(
                        "INTRADAY MARGIN CHECK Symbol={Symbol} Token={Token} Quantity={Quantity} Price={Price:F2} RequiredMargin={RequiredMargin:F2} AvailableBalance={AvailableBalance:F2}",
                        quote.TradingSymbol, quote.SymbolToken, quantity, marginalPrice, margin, availableBalance);
                    return margin;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex,
                        "ORDER BLOCKED Symbol={Symbol} Gate=MarginApi Reason=MarginCalculationFailed Quantity={Quantity}; no buy order will be submitted.",
                        quote.TradingSymbol, quantity);
                    return null;
                }
            }

            // Exponential search first avoids asking the broker to estimate an
            // implausibly huge quantity, then binary-searches the affordable range.
            var affordableQuantity = 0;
            var affordableMargin = 0m;
            var low = 1;
            var high = 1;
            while (high <= maximumMarketQuantity)
            {
                var margin = await GetMarginAsync(high);
                if (!margin.HasValue) return (0, 0m);
                if (margin.Value <= 0m || margin.Value > availableBalance) break;

                affordableQuantity = high;
                affordableMargin = margin.Value;
                if (high == maximumMarketQuantity) return (affordableQuantity, affordableMargin);
                low = high + 1;
                high = high > maximumMarketQuantity / 2 ? maximumMarketQuantity : high * 2;
            }

            var left = low;
            var right = Math.Min(maximumMarketQuantity, high - 1);
            while (left <= right)
            {
                var quantity = left + (right - left) / 2;
                var margin = await GetMarginAsync(quantity);
                if (!margin.HasValue) return (0, 0m);
                if (margin.Value > 0m && margin.Value <= availableBalance)
                {
                    affordableQuantity = quantity;
                    affordableMargin = margin.Value;
                    left = quantity + 1;
                }
                else
                {
                    right = quantity - 1;
                }
            }

            return (affordableQuantity, affordableMargin);
        }

        private decimal GetLowestPriceChange(MarketQuoteData quote, List<Candle> candles)
        {
            const int lookbackCandles = 10;
            if (quote == null || quote.Ltp <= 0m || candles == null)
                return 0m;

            var recentCandles = candles
                .Where(c => c != null && c.High > 0m && c.Low > 0m && c.High >= c.Low)
                .OrderBy(c => c.Timestamp)
                .TakeLast(lookbackCandles)
                .ToList();
            if (recentCandles.Count < lookbackCandles)
            {
                _logger.LogWarning(
                    "LOWEST PRICE CHANGE UNAVAILABLE Symbol={Symbol} Token={Token} RequiredCandles={RequiredCandles} AvailableCandles={AvailableCandles}",
                    quote.TradingSymbol, quote.SymbolToken, lookbackCandles, recentCandles.Count);
                return 0m;
            }

            var lowestPriceChange = recentCandles.Min(c => c.High - c.Low);
            _logger.LogInformation(
                "LOWEST PRICE CHANGE Symbol={Symbol} Token={Token} LookbackCandles={LookbackCandles} LowestPriceChange={LowestPriceChange:F6}",
                quote.TradingSymbol, quote.SymbolToken, lookbackCandles, lowestPriceChange);

            return lowestPriceChange;
        }

        private static List<MarketQuoteDepthLevel> GetValidAskLevels(MarketQuoteData quote)
        {
            return (quote?.Depth?.Sell ?? [])
                .Where(x => x.Price > 0m && x.Quantity > 0)
                .OrderBy(x => x.Price)
                .ToList();
        }

        private static decimal CalculateInitialStopLoss(
            decimal entryPrice,
            decimal lowestPriceChange,
            decimal fallbackStopLossPercent)
        {
            if (entryPrice <= 0m)
                return 0m;

            // Fixed protective stop: two lowest-price-change units below entry.
            if (lowestPriceChange <= 0m)
                lowestPriceChange = 0m;
            return Math.Round(entryPrice - (lowestPriceChange * 2m), 2, MidpointRounding.AwayFromZero);
        }

        public bool ValidateSell(TradeOrder trade, Candle currentCandle, out string outcome)
        {
            outcome = string.Empty;
            if (trade == null || currentCandle == null || trade.EntryPrice <= 0m || currentCandle.Close <= 0m)
                return false;

            if (trade.StopLoss <= 0m)
                trade.StopLoss = CalculateInitialStopLoss(
                    trade.EntryPrice,
                    trade.LowestPriceChange,
                    1.0m);

            var trailingStopLoss = Math.Max(trade.TrailingStopLoss, CalculateTrailingStopFloor(trade));
            if (trade.TrailingStopLoss > 0m && currentCandle.Close <= trailingStopLoss)
            {
                outcome = "TRAILING_STOP_LOSS";
                return true;
            }

            if (trade.StopLoss > 0m && currentCandle.Close <= trade.StopLoss)
            {
                trade.TargetPrice = Math.Round(trade.EntryPrice + trade.LowestPriceChange, 2, MidpointRounding.AwayFromZero);
                outcome = "STOP_LOSS";
                return true;
            }

            return false;
        }

        /// <summary>Evaluates enabled stop-loss and target levels on each live WebSocket tick.</summary>
        public async Task ProcessSellTickAsync(TradeOrder trade, decimal ltp, DateTime tickTime)
        {
            if (trade == null || trade.Quantity <= 0 || trade.EntryPrice <= 0m || ltp <= 0m)
                return;

            var tickCandle = new Candle
            {
                Timestamp = tickTime,
                Open = ltp,
                High = ltp,
                Low = ltp,
                Close = ltp
            };

            if (trade.StopLoss <= 0m)
                trade.StopLoss = CalculateInitialStopLoss(trade.EntryPrice, trade.LowestPriceChange, 1.0m);

            if (trade.TrailingStopLoss > 0m)
            {
                var trailingStopLoss = Math.Max(trade.TrailingStopLoss, CalculateTrailingStopFloor(trade));
                if (ltp <= trailingStopLoss)
                {
                    _logger.LogInformation(
                        "LIVE EXIT TRAILING STOP TRIGGERED Symbol={Symbol} TickTime={TickTime:yyyy-MM-dd HH:mm:ss.fff} LTP={Ltp:F4} TrailingStopLoss={TrailingStopLoss:F4}",
                        trade.Symbol, tickTime, ltp, trailingStopLoss);
                    await PlaceSellOrder(
                        new Dictionary<string, TradeOrder> { [trade.Symbol] = trade },
                        new Dictionary<string, List<Candle>> { [trade.SymbolToken] = new() { tickCandle } },
                        forceSquareOff: false,
                        forcedExitReason: "TRAILING_STOP_LOSS");
                    return;
                }

                await UpdateTrailingStopLossAsync(trade, ltp);
                return;
            }

            var stopLossHit = trade.StopLoss > 0m && ltp <= trade.StopLoss;
            if (stopLossHit)
            {
                trade.TargetPrice = Math.Round(trade.EntryPrice + trade.LowestPriceChange, 2, MidpointRounding.AwayFromZero);
                await _tradeOrderFileRepository.UpdateAsync(trade);
            }

            var stopOutcome = _settings.Current.EnableStopLossExecution && stopLossHit
                ? "STOP_LOSS"
                : string.Empty;

            if (!string.IsNullOrEmpty(stopOutcome))
            {
                _logger.LogInformation(
                    "LIVE EXIT STOP TRIGGERED Symbol={Symbol} TickTime={TickTime:yyyy-MM-dd HH:mm:ss.fff} LTP={Ltp:F4} Outcome={Outcome} StopLoss={StopLoss:F4}",
                    trade.Symbol, tickTime, ltp, stopOutcome, trade.StopLoss);
                await PlaceSellOrder(
                    new Dictionary<string, TradeOrder> { [trade.Symbol] = trade },
                    new Dictionary<string, List<Candle>> { [trade.SymbolToken] = new() { tickCandle } },
                    forceSquareOff: false,
                    forcedExitReason: stopOutcome);
                return;
            }

            if (trade.TargetPrice <= 0m || ltp < trade.TargetPrice)
                return;

            if (_settings.Current.EnableTrailingStopLoss)
            {
                trade.TrailingStopLoss = Math.Round(
                    Math.Max(CalculateTrailingStopFloor(trade), Math.Max(trade.TargetPrice, ltp - CalculateTrailingStopDistance(trade))),
                    2,
                    MidpointRounding.AwayFromZero);
                await _tradeOrderFileRepository.UpdateAsync(trade);
                await _quotePublisher.SetOwnedAsync(
                    trade.SymbolToken, trade.Quantity, trade.TotalInvestment, trade.TrailingStopLoss);

                var notificationSent = EmailHelper.SendTradeEmail(
                    EmailHelper.BuildTrailingStopActivationEmail(trade, ltp, tickTime),
                    _settings.Current,
                    $"TARGET ACHIEVED - TRAILING STOP ACTIVATED - {trade.Symbol}");

                _logger.LogInformation(
                    "TARGET ACHIEVED; TRAILING STOP ACTIVATED Symbol={Symbol} Token={Token} Quantity={Quantity} EntryPrice={EntryPrice:F4} Target={TargetPrice:F4} AchievedPrice={AchievedPrice:F4} TrailingStopLoss={TrailingStopLoss:F4} NotificationSent={NotificationSent}",
                    trade.Symbol, trade.SymbolToken, trade.Quantity, trade.EntryPrice,
                    trade.TargetPrice, ltp, trade.TrailingStopLoss, notificationSent);
                return;
            }

            _logger.LogInformation(
                "EXIT TARGET TICK TRIGGERED Symbol={Symbol} TickTime={TickTime:yyyy-MM-dd HH:mm:ss.fff} LTP={Ltp:F4} Target={Target:F4}",
                trade.Symbol, tickTime, ltp, trade.TargetPrice);

            await PlaceSellOrder(
                new Dictionary<string, TradeOrder> { [trade.Symbol] = trade },
                new Dictionary<string, List<Candle>> { [trade.SymbolToken] = new() { tickCandle } },
                forceSquareOff: false,
                forcedExitReason: "TARGET");
        }

        private static decimal CalculateTrailingStopDistance(TradeOrder trade)
        {
            if (trade.TargetPrice > trade.EntryPrice)
                return trade.TargetPrice - trade.EntryPrice;

            if (trade.LowestPriceChange > 0m)
                return trade.LowestPriceChange * 2m;

            return Math.Max(0.01m, trade.EntryPrice - trade.StopLoss);
        }

        private static decimal CalculateTrailingStopFloor(TradeOrder trade) =>
            Math.Round(trade.EntryPrice + Math.Max(0m, trade.LowestPriceChange), 2, MidpointRounding.AwayFromZero);

        private async Task UpdateTrailingStopLossAsync(TradeOrder trade, decimal ltp)
        {
            var proposedStop = Math.Round(
                Math.Max(CalculateTrailingStopFloor(trade), ltp - CalculateTrailingStopDistance(trade)),
                2,
                MidpointRounding.AwayFromZero);
            if (proposedStop <= trade.TrailingStopLoss)
                return;

            trade.TrailingStopLoss = proposedStop;
            await _tradeOrderFileRepository.UpdateAsync(trade);
            await _quotePublisher.SetOwnedAsync(
                trade.SymbolToken, trade.Quantity, trade.TotalInvestment, trade.TrailingStopLoss);
        }

        /// <summary>Evaluates stop-loss conditions when an exit candle closes.</summary>
        public async Task ProcessSellCandleAsync(TradeOrder trade, Candle closedCandle)
        {
            if (trade == null || closedCandle == null || closedCandle.Close <= 0m
                || trade.Quantity <= 0 || trade.EntryPrice <= 0m)
                return;

            if (!ValidateSell(trade, closedCandle, out var outcome))
            {
                _logger.LogInformation(
                    "EXIT CANDLE CHECK Symbol={Symbol} CandleTime={CandleTime:yyyy-MM-dd HH:mm:ss} Close={Close:F4} Target={Target:F4} StopLoss={StopLoss:F4} Result=HOLD",
                    trade.Symbol, closedCandle.Timestamp, closedCandle.Close,
                    trade.TargetPrice, trade.StopLoss);
                return;
            }

            _logger.LogInformation(
                "EXIT CANDLE TRIGGERED Symbol={Symbol} CandleTime={CandleTime:yyyy-MM-dd HH:mm:ss} Close={Close:F4} Outcome={Outcome} Target={Target:F4} StopLoss={StopLoss:F4}",
                trade.Symbol, closedCandle.Timestamp, closedCandle.Close,
                outcome, trade.TargetPrice, trade.StopLoss);

            if (!_settings.Current.EnableStopLossExecution && outcome != "TRAILING_STOP_LOSS")
            {
                await _tradeOrderFileRepository.UpdateAsync(trade);
                EmailHelper.SendEmail(
                    EmailHelper.BuildStopLossAlertEmail(trade, closedCandle, stopLossExecutionEnabled: false),
                    _settings.Current,
                    $"STOP-LOSS ALERT - AUTO-SELL DISABLED - {trade.Symbol} - EntryPrice: {trade.EntryPrice:F2} - StopLoss: {trade.StopLoss:F2}",
                    true);

                _logger.LogWarning(
                    "STOP-LOSS ALERT SENT Symbol={Symbol} CandleTime={CandleTime:yyyy-MM-dd HH:mm:ss} Close={Close:F4} StopLoss={StopLoss:F4} Result=SELL_DISABLED",
                    trade.Symbol, closedCandle.Timestamp, closedCandle.Close, trade.StopLoss);
                return;
            }

            await PlaceSellOrder(
                new Dictionary<string, TradeOrder> { [trade.Symbol] = trade },
                new Dictionary<string, List<Candle>> { [trade.SymbolToken] = new() { closedCandle } },
                forceSquareOff: false,
                forcedExitReason: outcome);
        }

        /// <summary>Evaluates and processes all owned positions concurrently.</summary>
        public async Task PlaceSellOrder(
            Dictionary<string, TradeOrder> ownedStocks,
            Dictionary<string, List<Candle>> candles,
            bool forceSquareOff = false,
            string? forcedExitReason = null)
        {
            if (ownedStocks == null || ownedStocks.Count == 0 || candles == null || candles.Count == 0)
                return;

            await Task.WhenAll(ownedStocks.Values
                .Where(x => x != null && !string.IsNullOrWhiteSpace(x.SymbolToken))
                .Select(x => ProcessSellAsync(x, candles, forceSquareOff, forcedExitReason)));
        }

        private async Task ProcessSellAsync(
            TradeOrder trade,
            Dictionary<string, List<Candle>> candles,
            bool forceSquareOff,
            string? forcedExitReason = null)
        {
            try
            {
                if (!candles.TryGetValue(trade.SymbolToken, out var stockCandles)
                    || stockCandles == null || stockCandles.Count == 0)
                    return;

                var candle = stockCandles.OrderBy(x => x.Timestamp).Last();
                var outcome = forcedExitReason ?? (forceSquareOff ? "SQUARE_OFF" : string.Empty);
                if (!forceSquareOff && forcedExitReason == null && !ValidateSell(trade, candle, out outcome))
                    return;

                var exitPrice = candle.Close;

                if (_settings.Current.EnableAutoTrading)
                {
                    var response = await _angel.PlaceOrderAsync(new PlaceOrderRequest
                    {
                        TradingSymbol = trade.Symbol,
                        SymbolToken = trade.SymbolToken,
                        Exchange = trade.Exchange,
                        TransactionType = "SELL",
                        ProductType = "INTRADAY",
                        OrderType = "MARKET",
                        Variety = "NORMAL",
                        Duration = "DAY",
                        Quantity = trade.Quantity,
                        IsExitOrder = true,
                        OrderTag = $"CN399-EXIT-{Guid.NewGuid():N}"[..19]
                    });

                    if (response?.Status != true || response.Data == null
                        || string.IsNullOrWhiteSpace(response.Data.OrderId))
                    {
                        _logger.LogWarning("SELL ORDER REJECTED Symbol={Symbol} Message={Message}", trade.Symbol, response?.Message);
                        return;
                    }

                    await _quotePublisher.SetOwnedAsync(trade.SymbolToken, 0);
                    await _tradeOrderFileRepository.DeleteAsync(trade.Symbol);
                    await _webSocket.UnsubscribeAsync([trade.SymbolToken], trade.Exchange);
                    _logger.LogInformation("SELL ORDER SUBMITTED Symbol={Symbol} Outcome={Outcome} OrderId={OrderId}; unsubscribed from WebSocket",
                        trade.Symbol, outcome, response.Data.OrderId);
                    return;
                }

                trade.ExitPrice = exitPrice;
                trade.ExitTime = candle.Timestamp;
                trade.GrossProfit = (exitPrice - trade.EntryPrice) * trade.Quantity;
                trade.NetProfit = trade.GrossProfit - trade.EstimatedCharges;

                await _tradeCloseStore.AppendAsync(trade);
                await _quotePublisher.SetOwnedAsync(trade.SymbolToken, 0);
                await _tradeOrderFileRepository.DeleteAsync(
                    string.IsNullOrWhiteSpace(trade.Id) ? trade.Symbol : trade.Id);
                await _webSocket.UnsubscribeAsync([trade.SymbolToken], trade.Exchange);

                EmailHelper.SendEmail(
                    EmailHelper.BuildSellOrderEmail(trade),
                    _settings.Current,
                    $"{trade.ExecutionMode} CLOSED {trade.Symbol} - Net Profit: {trade.NetProfit:F2}",
                    true);

                _logger.LogInformation(
                    "PAPER SELL COMPLETED Symbol={Symbol} Outcome={Outcome} Entry={EntryPrice:F4} Exit={ExitPrice:F4} GrossPnL={GrossPnL:F2} NetPnL={NetPnL:F2}",
                    trade.Symbol, outcome, trade.EntryPrice, exitPrice,
                    trade.GrossProfit, trade.NetProfit);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to process sell for {Symbol}", trade.Symbol);
            }
        }
    }
}

using CodeName399.Kite.API.Models;
using CodeName399.Kite.API.Models.Enum;
using CodeName399.Kite.API.Models.WebSocketOrder;
using CodeName399.Kite.API.Models.Indicator;

public interface IAngelOneService
{
    Task<AngelOneLoginData> GetLoginDataAsync();

    Task<List<Candle>> DownloadHistoricalCandlesAsync(
        string symbolToken,
        string interval = "ONE_MINUTE",
        DateTime? fromDate = null,
        DateTime? toDate = null,
        string exchange = "NSE",
        CancellationToken cancellationToken = default);

    Task<decimal> GetAvailableBalanceAsync();

    Task<decimal?> GetLtpDataAsync(string exchange, string tradingSymbol, string symbolToken, CancellationToken cancellationToken = default);

    Task<List<Position>> GetPositionsAsync(bool forceRefresh = false);
    bool LastPositionRefreshSucceeded { get; }
    bool ValidateRegisteredStaticIp(out string error);

    Task<List<OrderBook>> GetOrderBookAsync();

    Task<PlaceOrderResponse> PlaceOrderAsync(PlaceOrderRequest request, bool forceLive = false);

    Task<bool> SquareOffAsync(string symbol, int quantity, TradeDirection direction = TradeDirection.Long);
    Task<bool> SquareOffAsync(string exchange, string symbolToken, int quantity, TradeDirection direction = TradeDirection.Long);

    Task<bool> CancelOrderAsync(string orderId);

    Task<PlaceOrderResponse> CancelOrderAsync(string orderId, string variety);

    Task<decimal> GetRequiredMarginAsync(MarginRequest request);

    Task<decimal> GetRequiredMarginAsync(
        string symbolToken,
        int quantity,
        decimal price,
        string exchange = "NSE",
        string productType = "INTRADAY",
        string tradeType = "BUY",
        bool forceLive = false
    );

    Task<PlaceOrderResponse> ModifyOrderAsync(ModifyOrderRequest request);

    Task<BrokerageEstimateResponse> EstimateChargesAsync(
    BrokerageEstimateRequest request);

    Task RefreshPositionsAsync();

    Task<OrderData?> GetIndividualOrderAsync(string uniqueOrderId);
}

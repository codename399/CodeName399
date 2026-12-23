namespace CodeName399.CandleBuilder.API.Domain;

public sealed class MarketDataWebSocketSettings
{
    public int HeartbeatIntervalSeconds { get; set; } = 10;
    public int PongTimeoutSeconds { get; set; } = 30;
    public int ReconnectInitialSeconds { get; set; } = 10;
    public int ReconnectMaxSeconds { get; set; } = 60;
}

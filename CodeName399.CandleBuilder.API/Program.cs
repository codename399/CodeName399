using System.Net.WebSockets;
using System.Text.Json;
using CodeName399.CandleBuilder.API.Domain;
using CodeName399.CandleBuilder.API.Services;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddEnvironmentVariables("CODENAME399_");
builder.WebHost.UseUrls(builder.Configuration["CandleBuilderApi:ListenUrl"] ?? "http://127.0.0.1:5005");
builder.Host.UseWindowsService();
builder.Services.Configure<AngelOneConfiguration>(builder.Configuration.GetSection("AngelOne"));
builder.Services.Configure<MarketDataWebSocketSettings>(builder.Configuration.GetSection("MarketDataWebSocket"));
builder.Services.AddHttpClient("AngelOneAuthentication", client =>
{
    client.BaseAddress = new Uri("https://apiconnect.angelone.in");
    client.Timeout = TimeSpan.FromSeconds(30);
});
builder.Services.AddSingleton<AngelOneSessionProvider>();
builder.Services.AddSingleton<AngelBinaryParser>();
builder.Services.AddSingleton<CandleFileStoreService>();
builder.Services.AddSingleton<MarketCandleBuilder>();
builder.Services.AddSingleton<AngelMarketDataWebSocketClient>();
builder.Services.AddSingleton<MarketTickBroadcaster>();
builder.Services.AddSingleton<MarketTickProcessor>();
builder.Services.AddHostedService<MarketTickProcessor>(provider => provider.GetRequiredService<MarketTickProcessor>());
builder.Services.AddHostedService<AngelMarketDataWebSocketClient>(provider => provider.GetRequiredService<AngelMarketDataWebSocketClient>());

var app = builder.Build();
app.UseWebSockets();
var tickJsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);

app.MapPost("/api/marketdata/subscriptions/subscribe", async (
    MarketDataSubscriptionCommand? command,
    AngelMarketDataWebSocketClient marketData) =>
{
    if (command == null || command.Tokens == null || string.IsNullOrWhiteSpace(command.Exchange) || command.Tokens.Count == 0)
        return Results.BadRequest("An exchange and at least one token are required.");

    await marketData.SubscribeAsync(command.Tokens, command.Exchange);
    return Results.Accepted();
});

app.MapPost("/api/marketdata/subscriptions/unsubscribe", async (
    MarketDataSubscriptionCommand? command,
    AngelMarketDataWebSocketClient marketData) =>
{
    if (command == null || command.Tokens == null || string.IsNullOrWhiteSpace(command.Exchange) || command.Tokens.Count == 0)
        return Results.BadRequest("An exchange and at least one token are required.");

    await marketData.UnsubscribeAsync(command.Tokens, command.Exchange);
    return Results.Accepted();
});

app.MapPut("/api/marketdata/subscriptions", async (
    List<MarketSubscription>? subscriptions,
    AngelMarketDataWebSocketClient marketData) =>
{
    if (subscriptions == null)
        return Results.BadRequest("A subscription list is required.");

    await marketData.SetSubscriptionsAsync(subscriptions);
    return Results.Accepted();
});

app.MapGet("/api/candles/{symbolToken}/completed", async (
    string symbolToken,
    DateTime candleCloseTime,
    MarketCandleBuilder candleBuilder,
    CancellationToken cancellationToken) =>
{
    var candles = await candleBuilder.GetCompletedCandlesAsync(symbolToken, candleCloseTime, cancellationToken);
    return Results.Ok(candles);
});

app.MapGet("/api/candles/{symbolToken}/aggregated", async (
    string symbolToken,
    DateTime candleCloseTime,
    int intervalMinutes,
    MarketCandleBuilder candleBuilder,
    CancellationToken cancellationToken) =>
{
    if (intervalMinutes is < 1 or > 1440)
        return Results.BadRequest("intervalMinutes must be between 1 and 1440.");

    var candles = await candleBuilder.GetAggregatedCandlesAsync(
        symbolToken,
        candleCloseTime,
        TimeSpan.FromMinutes(intervalMinutes),
        cancellationToken);
    return Results.Ok(candles);
});

app.Map("/ws/market", async context =>
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }

    var broadcaster = context.RequestServices.GetRequiredService<MarketTickBroadcaster>();
    var client = broadcaster.Subscribe();
    WebSocket? socket = null;
    try
    {
        socket = await context.WebSockets.AcceptWebSocketAsync();
        await foreach (var tick in client.Reader.ReadAllAsync(context.RequestAborted))
        {
            var payload = JsonSerializer.SerializeToUtf8Bytes(tick, tickJsonOptions);
            await socket.SendAsync(payload, WebSocketMessageType.Text, true, context.RequestAborted);
        }
    }
    catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
    {
    }
    catch (WebSocketException ex)
    {
        app.Logger.LogDebug(ex, "Candle Builder market-data client disconnected.");
    }
    finally
    {
        broadcaster.Unsubscribe(client.Id);
        socket?.Dispose();
    }
});

app.Run();

namespace CodeName399.CandleBuilder.API.Domain;

public sealed record MarketDataSubscriptionCommand(List<string> Tokens, string Exchange);

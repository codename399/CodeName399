namespace CodeName399.CandleBuilder.API.Domain;

public sealed class AngelOneConfiguration
{
    public string ApiKey { get; set; } = "";
    public string ClientCode { get; set; } = "";
    public string Pin { get; set; } = "";
    public string TotpSecret { get; set; } = "";
    public string PublicIp { get; set; } = "";
}

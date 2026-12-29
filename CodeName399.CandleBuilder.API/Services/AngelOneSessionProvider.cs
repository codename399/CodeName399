using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using CodeName399.CandleBuilder.API.Domain;
using Microsoft.Extensions.Options;

namespace CodeName399.CandleBuilder.API.Services;

public sealed class AngelOneSessionProvider
{
    private static readonly TimeSpan SessionRefreshInterval = TimeSpan.FromMinutes(55);
    private static readonly TimeZoneInfo IndianTimeZone = TimeZoneInfo.FindSystemTimeZoneById(
        OperatingSystem.IsWindows() ? "India Standard Time" : "Asia/Kolkata");
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly AngelOneConfiguration _configuration;
    private readonly ILogger<AngelOneSessionProvider> _logger;
    private readonly SemaphoreSlim _loginGate = new(1, 1);
    private AngelOneSession? _session;
    private DateTime _sessionCreatedUtc;

    public AngelOneSessionProvider(
        IHttpClientFactory httpClientFactory,
        IOptions<AngelOneConfiguration> configuration,
        ILogger<AngelOneSessionProvider> logger)
    {
        _httpClientFactory = httpClientFactory;
        _configuration = configuration.Value;
        _logger = logger;
    }

    public async Task<AngelOneSession> GetSessionAsync(CancellationToken cancellationToken)
    {
        if (IsSessionCurrent())
            return _session!;

        await _loginGate.WaitAsync(cancellationToken);
        try
        {
            if (IsSessionCurrent())
                return _session!;

            ValidateConfiguration();
            if (_session != null && !string.IsNullOrWhiteSpace(_session.RefreshToken))
            {
                try
                {
                    _session = await SendAuthenticationRequestAsync(
                        "/rest/auth/angelbroking/jwt/v1/generateTokens",
                        new { refreshToken = _session.RefreshToken },
                        cancellationToken);
                    _sessionCreatedUtc = DateTime.UtcNow;
                    _logger.LogInformation("Angel One session refreshed for Candle Builder.");
                    return _session;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Angel One session refresh failed; requesting a new session.");
                }
            }

            _session = await SendAuthenticationRequestAsync(
                "/rest/auth/angelbroking/user/v1/loginByPassword",
                new
                {
                    clientcode = _configuration.ClientCode,
                    password = _configuration.Pin,
                    totp = GenerateTotp(_configuration.TotpSecret)
                },
                cancellationToken);
            _sessionCreatedUtc = DateTime.UtcNow;
            _logger.LogInformation("Angel One session opened for Candle Builder.");
            return _session;
        }
        finally
        {
            _loginGate.Release();
        }
    }

    private bool IsSessionCurrent() =>
        _session != null
        && !string.IsNullOrWhiteSpace(_session.JwtToken)
        && DateTime.UtcNow - _sessionCreatedUtc < SessionRefreshInterval
        && TimeZoneInfo.ConvertTimeFromUtc(_sessionCreatedUtc, IndianTimeZone).Date
            == TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, IndianTimeZone).Date;

    private void ValidateConfiguration()
    {
        if (string.IsNullOrWhiteSpace(_configuration.ApiKey)
            || string.IsNullOrWhiteSpace(_configuration.ClientCode)
            || string.IsNullOrWhiteSpace(_configuration.Pin)
            || string.IsNullOrWhiteSpace(_configuration.TotpSecret))
        {
            throw new InvalidOperationException(
                "Candle Builder requires AngelOne ApiKey, ClientCode, Pin, and TotpSecret configuration.");
        }
    }

    private async Task<AngelOneSession> SendAuthenticationRequestAsync(
        string path,
        object body,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        AddHeaders(request);
        request.Content = System.Net.Http.Json.JsonContent.Create(body);

        var client = _httpClientFactory.CreateClient("AngelOneAuthentication");
        using var response = await client.SendAsync(request, cancellationToken);
        var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"Angel One authentication failed with HTTP {(int)response.StatusCode} ({response.StatusCode}).",
                null,
                response.StatusCode);
        }

        using var document = JsonDocument.Parse(responseBody);
        var root = document.RootElement;
        if (!root.TryGetProperty("status", out var authenticationStatus)
            && !root.TryGetProperty("success", out authenticationStatus))
        {
            throw new InvalidDataException("Angel One authentication returned no status indicator.");
        }

        if (authenticationStatus.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new InvalidDataException("Angel One authentication returned an invalid status indicator.");

        if (authenticationStatus.ValueKind != JsonValueKind.True)
        {
            var code = root.TryGetProperty("errorcode", out var errorCode) ? errorCode.GetString() : null;
            var message = root.TryGetProperty("message", out var messageElement) ? messageElement.GetString() : null;
            throw new InvalidOperationException(
                $"Angel One authentication was rejected. ErrorCode={code ?? "unknown"}; Message={message ?? "no message"}");
        }

        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Angel One authentication returned no session data.");

        var jwtToken = GetString(data, "jwtToken");
        if (string.IsNullOrWhiteSpace(jwtToken))
            throw new InvalidDataException("Angel One authentication returned no JWT token.");

        var refreshToken = GetString(data, "refreshToken");
        var feedToken = GetString(data, "feedToken");
        if (_session != null)
        {
            refreshToken = string.IsNullOrWhiteSpace(refreshToken) ? _session.RefreshToken : refreshToken;
            feedToken = string.IsNullOrWhiteSpace(feedToken) ? _session.FeedToken : feedToken;
        }

        if (string.IsNullOrWhiteSpace(feedToken))
            throw new InvalidDataException("Angel One authentication returned no feed token.");

        return new AngelOneSession(jwtToken, refreshToken ?? string.Empty, feedToken);
    }

    public async Task<HttpRequestMessage> CreateAuthenticatedRequestAsync(
        HttpMethod method,
        string path,
        CancellationToken cancellationToken)
    {
        var session = await GetSessionAsync(cancellationToken);
        var request = new HttpRequestMessage(method, path);
        AddHeaders(request);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", session.JwtToken);
        return request;
    }

    private void AddHeaders(HttpRequestMessage request)
    {
        request.Headers.TryAddWithoutValidation("X-PrivateKey", _configuration.ApiKey);
        request.Headers.TryAddWithoutValidation("X-SourceID", "WEB");
        request.Headers.TryAddWithoutValidation("X-UserType", "USER");
        request.Headers.TryAddWithoutValidation("X-ClientLocalIP", GetLocalIp());
        request.Headers.TryAddWithoutValidation(
            "X-ClientPublicIP",
            string.IsNullOrWhiteSpace(_configuration.PublicIp)
                ? Environment.GetEnvironmentVariable("ANGEL_PUBLIC_IP") ?? string.Empty
                : _configuration.PublicIp);
        request.Headers.TryAddWithoutValidation("X-MACAddress", GetMacAddress());
        request.Headers.Accept.ParseAdd("application/json");
    }

    private static string GetString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static string GetLocalIp() =>
        Dns.GetHostAddresses(Dns.GetHostName())
            .FirstOrDefault(address => address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address))
            ?.ToString() ?? IPAddress.Loopback.ToString();

    private static string GetMacAddress() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(network => network.OperationalStatus == OperationalStatus.Up
                && network.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .Select(network => network.GetPhysicalAddress().ToString())
            .FirstOrDefault(address => !string.IsNullOrWhiteSpace(address)) ?? string.Empty;

    private static string GenerateTotp(string secret)
    {
        var key = DecodeBase32(secret);
        Span<byte> counter = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64BigEndian(counter, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30);
        var hash = HMACSHA1.HashData(key, counter);
        var offset = hash[^1] & 0x0f;
        var binary = ((hash[offset] & 0x7f) << 24)
            | ((hash[offset + 1] & 0xff) << 16)
            | ((hash[offset + 2] & 0xff) << 8)
            | (hash[offset + 3] & 0xff);
        return (binary % 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }

    private static byte[] DecodeBase32(string value)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var output = new List<byte>();
        var buffer = 0;
        var bitCount = 0;
        foreach (var character in value.Trim().TrimEnd('=').ToUpperInvariant())
        {
            if (character is ' ' or '-')
                continue;
            var digit = alphabet.IndexOf(character);
            if (digit < 0)
                throw new FormatException("The configured TOTP secret is not valid Base32.");

            buffer = (buffer << 5) | digit;
            bitCount += 5;
            if (bitCount >= 8)
            {
                bitCount -= 8;
                output.Add((byte)(buffer >> bitCount));
                buffer &= (1 << bitCount) - 1;
            }
        }

        if (output.Count == 0)
            throw new FormatException("The configured TOTP secret is empty or invalid.");
        return output.ToArray();
    }
}

public sealed record AngelOneSession(string JwtToken, string RefreshToken, string FeedToken);

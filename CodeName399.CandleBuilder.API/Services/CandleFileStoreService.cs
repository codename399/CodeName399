using System.Collections.Concurrent;
using System.Text.Json;
using CodeName399.CandleBuilder.API.Domain;

namespace CodeName399.CandleBuilder.API.Services;

public sealed class CandleFileStoreService
{
    private readonly ILogger<CandleFileStoreService> _logger;
    private readonly string _directory;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.OrdinalIgnoreCase);
    private readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public CandleFileStoreService(IConfiguration configuration, ILogger<CandleFileStoreService> logger)
    {
        _logger = logger;
        var configuredPath = Environment.GetEnvironmentVariable("CODENAME399_CANDLE_STORAGE_PATH")
            ?? configuration["CandleStoragePath"];
        var path = string.IsNullOrWhiteSpace(configuredPath)
            ? "Candles"
            : Environment.ExpandEnvironmentVariables(configuredPath.Trim());
        _directory = Path.GetFullPath(Path.IsPathRooted(path)
            ? path
            : Path.Combine(AppContext.BaseDirectory, path));
        Directory.CreateDirectory(_directory);
        _logger.LogInformation("Candle JSON storage configured: {CandleDirectory}", _directory);
    }

    public async Task<List<Candle>> GetAsync(string token, string interval, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(token))
            return [];

        var gate = _locks.GetOrAdd(Key(token, interval), _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            return await ReadFileAsync(GetPath(token, interval), cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task SaveAsync(
        string token,
        string interval,
        IEnumerable<Candle> candles,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(token))
            return;

        var gate = _locks.GetOrAdd(Key(token, interval), _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            var path = GetPath(token, interval);
            var mergedByTimestamp = new SortedDictionary<DateTime, Candle>();
            foreach (var candle in await ReadFileAsync(path, cancellationToken))
                mergedByTimestamp[candle.Timestamp] = candle;
            foreach (var candle in candles.Where(IsValid))
                mergedByTimestamp[candle.Timestamp] = candle;

            var merged = mergedByTimestamp.Values.ToList();
            await WriteFileAsync(path, merged, cancellationToken);
            _logger.LogDebug(
                "CANDLES SAVED Token={Token} Interval={Interval} Count={Count}",
                token,
                interval,
                merged.Count);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task WriteFileAsync(string path, List<Candle> candles, CancellationToken cancellationToken)
    {
        var temporaryPath = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                65536,
                useAsync: true))
            {
                await JsonSerializer.SerializeAsync(stream, candles, _json, cancellationToken);
            }

            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    private async Task<List<Candle>> ReadFileAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
            return [];

        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            65536,
            useAsync: true);
        var candles = await JsonSerializer.DeserializeAsync<List<Candle>>(stream, _json, cancellationToken) ?? [];
        return candles
            .Where(IsValid)
            .GroupBy(candle => candle.Timestamp)
            .Select(group => group.Last())
            .OrderBy(candle => candle.Timestamp)
            .ToList();
    }

    private string GetPath(string token, string interval)
    {
        static string Safe(string value) => string.Concat(value.Select(character =>
            char.IsLetterOrDigit(character) || character is '-' or '_' ? character : '_'));

        return Path.Combine(_directory, $"{Safe(token)}_{Safe(interval)}.json");
    }

    private static string Key(string token, string interval) => token + "|" + interval;

    private static bool IsValid(Candle? candle) =>
        candle != null && candle.Open > 0m && candle.Close > 0m && candle.High >= candle.Low;
}

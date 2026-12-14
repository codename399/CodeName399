using CodeName399.Kite.API.Domain.Constants;
using CodeName399.Kite.API.Models;
using System.Text.Json;

namespace CodeName399.Kite.API.Repository;

/// <summary>
/// File-backed CRUD store for active TradeOrder recovery state.
/// MongoDB is deliberately not used for TradeOrder persistence.
/// Each active trade has exactly one JSON file. Closing a trade deletes it.
/// </summary>
public sealed class TradeOrderFileRepository : ITradeOrderFileRepository
{
    private readonly string _rootPath;
    private readonly ILogger<TradeOrderFileRepository> _logger;
    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = false };

    public TradeOrderFileRepository(ILogger<TradeOrderFileRepository> logger)
    {
        _logger = logger;
        _rootPath = Environment.GetEnvironmentVariable(EnvironmentConstants.TradeRecoveryPath)
            ?? Path.Combine(AppContext.BaseDirectory, "TradeRecovery");
        Directory.CreateDirectory(_rootPath);
    }

    private string FilePath(string tradeId) => Path.Combine(_rootPath, $"trade-{Sanitize(tradeId)}.json");

    private static string Sanitize(string value)
        => string.Concat(value.Select(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_'));

    private static string EnsureTradeId(TradeOrder trade)
    {
        if (!string.IsNullOrWhiteSpace(trade.Id)) return trade.Id;
        trade.Id = Guid.NewGuid().ToString("N");
        return trade.Id;
    }

    private async Task WriteAsync(TradeOrder trade)
    {
        var id = EnsureTradeId(trade);
        var record = trade;
        var target = FilePath(id);
        var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var json = JsonSerializer.Serialize(record, _jsonOptions);

        await _ioLock.WaitAsync();
        try
        {
            await File.WriteAllTextAsync(temp, json);
            File.Move(temp, target, true);
        }
        finally
        {
            _ioLock.Release();
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }

    private async Task<List<TradeOrder>> ReadAllAsync()
    {
        await _ioLock.WaitAsync();
        try
        {
            var result = new List<TradeOrder>();
            foreach (var path in Directory.EnumerateFiles(_rootPath, "trade-*.json", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    var json = await File.ReadAllTextAsync(path);
                    var record = JsonSerializer.Deserialize<TradeOrder>(json, _jsonOptions);
                    if (record == null) continue;
                    var trade = record;
                    trade.Symbol = trade.Symbol.Trim().ToUpperInvariant();
                    result.Add(trade);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Unable to read trade recovery file {Path}", path);
                }
            }
            return result;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task SaveAsync(TradeOrder trade)
    {
        ArgumentNullException.ThrowIfNull(trade);

        trade.Symbol = trade.Symbol.Trim().ToUpperInvariant();
        await WriteAsync(trade);
    }

    public async Task<TradeOrder?> GetAsync(string symbol)
        => (await ReadAllAsync()).FirstOrDefault(x => string.Equals(x.Symbol, symbol.Trim(), StringComparison.OrdinalIgnoreCase));

    public Task<List<TradeOrder>> GetOpenTradesAsync() => ReadAllAsync();

    public async Task UpdateAsync(TradeOrder trade)
    {
        ArgumentNullException.ThrowIfNull(trade);

        await WriteAsync(trade);
    }

    public async Task DeleteAsync(string symbolOrTradeId)
    {
        if (string.IsNullOrWhiteSpace(symbolOrTradeId)) return;
        await _ioLock.WaitAsync();
        try
        {
            var direct = FilePath(symbolOrTradeId);
            if (File.Exists(direct))
            {
                File.Delete(direct);
                return;
            }

            foreach (var path in Directory.EnumerateFiles(_rootPath, "trade-*.json"))
            {
                try
                {
                    var record = JsonSerializer.Deserialize<TradeOrder>(await File.ReadAllTextAsync(path), _jsonOptions);
                    if (record != null && string.Equals(record.Symbol, symbolOrTradeId.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        File.Delete(path);
                        return;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Unable to inspect trade recovery file {Path} while deleting {Key}", path, symbolOrTradeId);
                }
            }
        }
        finally { _ioLock.Release(); }
    }
}

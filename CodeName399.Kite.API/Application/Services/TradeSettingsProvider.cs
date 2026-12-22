using CodeName399.Kite.API.Models.Configuration;
using CodeName399.Kite.API.Repositories.Interface;
using System.Text.Json;
using System.Text.Json.Serialization;

public class TradingSettingsProvider : IDisposable
{
    private readonly ITradingConfigurationRepository _repository;
    private readonly ILogger<TradingSettingsProvider> _logger;
    private volatile TradingConfiguration _current = new();
    private volatile string _currentJson = "{}";
    private long _version;
    private readonly SemaphoreSlim _reloadGate = new(1, 1);
    private readonly PeriodicTimer _reloadTimer = new(TimeSpan.FromMinutes(1));
    private readonly CancellationTokenSource _reloadCancellation = new();
    private readonly Task _reloadLoop;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public TradingSettingsProvider(
        ITradingConfigurationRepository repository,
        ILogger<TradingSettingsProvider> logger)
    {
        _repository = repository;
        _logger = logger;
        _current = _repository.GetAsync().GetAwaiter().GetResult();
        RefreshSnapshot();
        _reloadLoop = Task.Run(RunReloadLoopAsync);
    }

    public TradingConfiguration Current => _current;
    public string CurrentJson => _currentJson;
    public long Version => Interlocked.Read(ref _version);
    public event Action<TradingConfiguration>? ConfigurationChanged;

    public async Task ReloadAsync()
    {
        if (!await _reloadGate.WaitAsync(TimeSpan.FromSeconds(5)))
            return;

        try
        {
            var configuration = await _repository.GetAsync();
            UpdateSnapshot(configuration, force: false);
            LastReloadAtUtc = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to reload trading configuration from the database.");
        }
        finally
        {
            _reloadGate.Release();
        }
    }

    public async Task UpdateAsync(TradingConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        await _reloadGate.WaitAsync();
        try
        {
            await _repository.UpdateAsync(configuration);
            UpdateSnapshot(configuration, force: true);
        }
        finally
        {
            _reloadGate.Release();
        }
    }

    public void Update(TradingConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        UpdateSnapshot(configuration, force: true);
    }

    public DateTime? LastReloadAtUtc { get; private set; }

    private void UpdateSnapshot(TradingConfiguration configuration, bool force)
    {
        var serialized = Serialize(configuration);
        if (!force && string.Equals(_currentJson, serialized, StringComparison.Ordinal))
        {
            LastReloadAtUtc = DateTime.UtcNow;
            return;
        }

        _current = configuration;
        _currentJson = serialized;
        Interlocked.Increment(ref _version);
        ConfigurationChanged?.Invoke(_current);
    }

    private void RefreshSnapshot()
    {
        _currentJson = Serialize(_current);
        Interlocked.Increment(ref _version);
        ConfigurationChanged?.Invoke(_current);
    }

    private async Task RunReloadLoopAsync()
    {
        try
        {
            while (await _reloadTimer.WaitForNextTickAsync(_reloadCancellation.Token))
                await ReloadAsync();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Trading configuration reload loop stopped unexpectedly.");
        }
    }

    public void Dispose()
    {
        _reloadCancellation.Cancel();
        _reloadTimer.Dispose();
        _reloadCancellation.Dispose();
        GC.SuppressFinalize(this);
    }
    public static string Serialize(TradingConfiguration configuration)
        => JsonSerializer.Serialize(configuration, JsonOptions);

    public static TradingConfiguration Clone(TradingConfiguration configuration)
        => JsonSerializer.Deserialize<TradingConfiguration>(Serialize(configuration), JsonOptions)
           ?? throw new InvalidOperationException("Unable to clone TradingConfiguration.");
}

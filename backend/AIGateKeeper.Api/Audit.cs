using System.Net;
using System.Threading.Channels;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;

namespace AIGateKeeper.Api;

public interface IAuditQueue { bool TryWrite(AuditRecord record); }
public interface IRequestLogRepository
{
    Task InitializeAsync(CancellationToken cancellationToken);
    Task InsertAsync(AuditRecord record, CancellationToken cancellationToken);
    Task<IReadOnlyList<IpUsage>> GetBreakdownAsync(DateTimeOffset windowStart, CancellationToken cancellationToken);
    Task DeleteOlderThanAsync(DateTimeOffset cutoff, CancellationToken cancellationToken);
}

public sealed class AuditQueue : BackgroundService, IAuditQueue
{
    private readonly Channel<AuditRecord> _channel;
    private readonly IRequestLogRepository _repository;
    private readonly ILogger<AuditQueue> _logger;
    private readonly AuditOptions _options;

    public AuditQueue(IOptions<AuditOptions> options, IRequestLogRepository repository, ILogger<AuditQueue> logger)
    {
        _repository = repository;
        _logger = logger;
        _options = options.Value;
        _channel = Channel.CreateBounded<AuditRecord>(new BoundedChannelOptions(options.Value.QueueCapacity)
        {
            FullMode = BoundedChannelFullMode.DropWrite,
            SingleReader = true,
            SingleWriter = false
        });
    }

    public bool TryWrite(AuditRecord record)
    {
        var accepted = _channel.Writer.TryWrite(record);
        if (!accepted) _logger.LogWarning("Audit queue is full; dropping request metadata");
        return accepted;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await _repository.InitializeAsync(stoppingToken);
            await _repository.DeleteOlderThanAsync(DateTimeOffset.UtcNow.AddDays(-_options.RetentionDays), stoppingToken);
        }
        catch (Exception ex) { _logger.LogError(ex, "PostgreSQL audit initialization failed; chat remains available"); }

        await foreach (var record in _channel.Reader.ReadAllAsync(stoppingToken))
        {
            try { await _repository.InsertAsync(record, stoppingToken); }
            catch (Exception ex) { _logger.LogError(ex, "Failed to persist request audit metadata"); }
        }
    }
}

public sealed class PostgresRequestLogRepository(IConfiguration configuration) : IRequestLogRepository
{
    private string ConnectionString => configuration.GetConnectionString("Postgres")
        ?? throw new InvalidOperationException("ConnectionStrings:Postgres is required for audit persistence.");

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        const string sql = """
            CREATE TABLE IF NOT EXISTS request_log (
                id BIGSERIAL PRIMARY KEY,
                ip_address INET NOT NULL,
                requested_at TIMESTAMPTZ NOT NULL DEFAULT now(),
                outcome VARCHAR(10) NOT NULL CHECK (outcome IN ('allowed', 'rejected')),
                window_start TIMESTAMPTZ NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_request_log_window_start ON request_log (window_start);
            CREATE INDEX IF NOT EXISTS idx_request_log_window_ip ON request_log (window_start, ip_address);
            """;
        await using var dataSource = NpgsqlDataSource.Create(ConnectionString);
        await using var command = dataSource.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task InsertAsync(AuditRecord record, CancellationToken cancellationToken)
    {
        await using var dataSource = NpgsqlDataSource.Create(ConnectionString);
        await using var command = dataSource.CreateCommand("INSERT INTO request_log (ip_address, requested_at, outcome, window_start) VALUES ($1, $2, $3, $4)");
        command.Parameters.AddWithValue(NpgsqlDbType.Inet, IPAddress.Parse(record.IpAddress));
        command.Parameters.AddWithValue(record.RequestedAt);
        command.Parameters.AddWithValue(record.Outcome);
        command.Parameters.AddWithValue(record.WindowStart);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<IpUsage>> GetBreakdownAsync(DateTimeOffset windowStart, CancellationToken cancellationToken)
    {
        await using var dataSource = NpgsqlDataSource.Create(ConnectionString);
        await using var command = dataSource.CreateCommand("SELECT host(ip_address), COUNT(*) FROM request_log WHERE window_start = $1 GROUP BY ip_address ORDER BY COUNT(*) DESC");
        command.Parameters.AddWithValue(windowStart);
        var rows = new List<IpUsage>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) rows.Add(new IpUsage(IpMask.Mask(reader.GetString(0)), reader.GetInt64(1)));
        return rows;
    }

    public async Task DeleteOlderThanAsync(DateTimeOffset cutoff, CancellationToken cancellationToken)
    {
        await using var dataSource = NpgsqlDataSource.Create(ConnectionString);
        await using var command = dataSource.CreateCommand("DELETE FROM request_log WHERE requested_at < $1");
        command.Parameters.AddWithValue(cutoff);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}

public static class IpMask
{
    public static string Mask(string raw)
    {
        if (!IPAddress.TryParse(raw, out var address)) return "unknown";
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();
            return $"{bytes[0]}.{bytes[1]}.{bytes[2]}.xxx";
        }
        var groups = address.ToString().Split(':');
        return string.Join(':', groups.Take(Math.Max(1, groups.Length - 2))) + ":xxxx:xxxx";
    }
}

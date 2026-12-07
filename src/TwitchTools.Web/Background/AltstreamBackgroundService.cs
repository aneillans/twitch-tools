using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TwitchTools.Web.Data;
using TwitchTools.Web.Options;
using TwitchTools.Web.Services;
using TwitchTools.Web.Services.Clients;

namespace TwitchTools.Web.Background;

/// <summary>
/// Holds one Altstream chat SSE connection per connected streamer, reconnecting with backoff, and
/// polls /api/activity for follows for streamers who saved a stream key. The streamer list is
/// re-read every <see cref="AltstreamOptions.ReconcileIntervalSeconds"/>, so connecting,
/// changing or removing Altstream on the Tools page takes effect without a restart.
/// </summary>
public sealed class AltstreamBackgroundService(
    IServiceScopeFactory scopeFactory,
    IOptions<AltstreamOptions> altstreamOptions,
    ILogger<AltstreamBackgroundService> logger) : BackgroundService
{
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(2);

    // A stream that sends nothing (not even a keep-alive) for this long is treated as dead.
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(3);

    // Altstream may replay recent history on connect; anything older than this before the
    // connection opened is skipped so reconnects do not repeat or re-cross-post old messages.
    private static readonly TimeSpan ReplayTolerance = TimeSpan.FromSeconds(30);

    private readonly Dictionary<Guid, StreamConnection> _connections = [];
    private readonly Dictionary<Guid, FollowState> _follows = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var options = altstreamOptions.Value;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                using (var cycle = BackgroundTelemetry.StartCycle("Altstream reconcile"))
                {
                    try
                    {
                        await ReconcileAsync(options, stoppingToken);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        cycle.RecordFailure(ex);
                        logger.LogError(ex, "Altstream reconcile cycle failed.");
                    }
                }

                await Task.Delay(TimeSpan.FromSeconds(Math.Max(5, options.ReconcileIntervalSeconds)), stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            foreach (var connection in _connections.Values)
            {
                await connection.StopAsync();
            }
        }
    }

    private async Task ReconcileAsync(AltstreamOptions options, CancellationToken stoppingToken)
    {
        List<AltstreamConfig> configs;
        using (var scope = scopeFactory.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            configs = (await dbContext.Streamers
                    .AsNoTracking()
                    .Where(x => x.AltstreamChannel != null)
                    .Select(x => new { x.Id, x.AltstreamChannel, x.AltstreamBotToken, x.AltstreamStreamKey })
                    .ToListAsync(stoppingToken))
                .Select(x => new AltstreamConfig(x.Id, x.AltstreamChannel!, x.AltstreamBotToken, x.AltstreamStreamKey))
                .ToList();
        }

        var wanted = configs.ToDictionary(x => x.StreamerId);

        foreach (var (streamerId, connection) in _connections.ToArray())
        {
            if (!wanted.TryGetValue(streamerId, out var config) || config.StreamFingerprint != connection.Fingerprint || connection.Task.IsCompleted)
            {
                await connection.StopAsync();
                _connections.Remove(streamerId);
            }
        }

        foreach (var config in configs.Where(x => !_connections.ContainsKey(x.StreamerId)))
        {
            var cts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            _connections[config.StreamerId] = new StreamConnection(config.StreamFingerprint, cts, RunStreamAsync(config, cts.Token));
            logger.LogInformation("Opening Altstream chat stream for channel {Channel}.", config.Channel);
        }

        foreach (var streamerId in _follows.Keys.Where(x => !wanted.TryGetValue(x, out var c) || c.FollowFingerprint != _follows[x].Fingerprint).ToArray())
        {
            _follows.Remove(streamerId);
        }

        var now = DateTime.UtcNow;
        foreach (var config in configs.Where(x => !string.IsNullOrWhiteSpace(x.StreamKey)))
        {
            if (!_follows.TryGetValue(config.StreamerId, out var state))
            {
                state = new FollowState(config.FollowFingerprint);
                _follows[config.StreamerId] = state;
            }

            if (state.NextPollUtc > now)
            {
                continue;
            }

            state.NextPollUtc = now.AddSeconds(Math.Max(10, options.ActivityPollIntervalSeconds));
            await PollFollowsAsync(config, state, stoppingToken);
        }
    }

    private async Task PollFollowsAsync(AltstreamConfig config, FollowState state, CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var client = scope.ServiceProvider.GetRequiredService<IAltstreamApiClient>();

        AltstreamActivityResult result;
        try
        {
            result = await client.GetActivityAsync(config.Channel, config.StreamKey!, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Altstream activity poll failed for channel {Channel}.", config.Channel);
            return;
        }

        if (!result.IsSuccess)
        {
            logger.LogWarning("Altstream activity poll failed for channel {Channel}. {ErrorMessage}", config.Channel, result.ErrorMessage);
            return;
        }

        var follows = result.Events
            .Where(x => x.Type.Contains("follow", StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => x.Timestamp ?? DateTimeOffset.MinValue)
            .ToArray();

        // The first poll only learns what is already there, so a restart does not replay old follows.
        if (!state.Seeded)
        {
            state.Remember(follows.Select(x => x.Id));
            state.Seeded = true;
            return;
        }

        var processor = scope.ServiceProvider.GetRequiredService<IAltstreamChatProcessor>();
        foreach (var follow in follows.Where(x => !state.Seen.Contains(x.Id)))
        {
            state.Remember([follow.Id]);
            await processor.ProcessFollowAsync(config.StreamerId, follow, cancellationToken);
        }
    }

    private async Task RunStreamAsync(AltstreamConfig config, CancellationToken cancellationToken)
    {
        var failures = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            var connectedAt = DateTimeOffset.UtcNow;
            var received = 0;
            try
            {
                using (var scope = scopeFactory.CreateScope())
                {
                    var client = scope.ServiceProvider.GetRequiredService<IAltstreamApiClient>();
                    using var response = await client.OpenChatStreamAsync(config.Channel, config.BotToken, cancellationToken);
                    logger.LogInformation("Altstream chat stream connected for channel {Channel}.", config.Channel);
                    failures = 0;

                    await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
                    using var reader = new StreamReader(body, Encoding.UTF8);
                    await foreach (var payload in ServerSentEventReader.ReadAsync(reader, IdleTimeout, cancellationToken))
                    {
                        received++;
                        await DispatchAsync(config, payload, connectedAt, cancellationToken);
                    }
                }

                logger.LogInformation("Altstream chat stream ended for channel {Channel} after {Received} events; reconnecting.", config.Channel, received);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                failures++;
                logger.LogWarning(ex, "Altstream chat stream failed for channel {Channel} (attempt {Attempt}).", config.Channel, failures);
            }

            var delay = TimeSpan.FromSeconds(Math.Min(MaxBackoff.TotalSeconds, Math.Pow(2, Math.Min(failures, 7))));
            await Task.Delay(delay, cancellationToken);
        }
    }

    private async Task DispatchAsync(AltstreamConfig config, string payload, DateTimeOffset connectedAt, CancellationToken cancellationToken)
    {
        IReadOnlyList<AltstreamStreamItem> items;
        try
        {
            items = AltstreamEventParser.Parse(payload);
        }
        catch (System.Text.Json.JsonException ex)
        {
            logger.LogDebug(ex, "Ignoring unparseable Altstream payload for channel {Channel}.", config.Channel);
            return;
        }

        foreach (var item in items.Where(x => x.SentUtc >= connectedAt - ReplayTolerance))
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var processor = scope.ServiceProvider.GetRequiredService<IAltstreamChatProcessor>();
                await processor.ProcessAsync(config.StreamerId, item, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Failed to process Altstream {Kind} for channel {Channel}.", item.Kind, config.Channel);
            }
        }
    }

    private sealed record AltstreamConfig(Guid StreamerId, string Channel, string? BotToken, string? StreamKey)
    {
        public string StreamFingerprint => $"{Channel}|{BotToken}";
        public string FollowFingerprint => $"{Channel}|{StreamKey}";
    }

    private sealed record StreamConnection(string Fingerprint, CancellationTokenSource Cts, Task Task)
    {
        public async Task StopAsync()
        {
            await Cts.CancelAsync();
            try
            {
                await Task;
            }
            catch (OperationCanceledException)
            {
            }

            Cts.Dispose();
        }
    }

    private sealed class FollowState(string fingerprint)
    {
        private const int MaxRemembered = 500;
        private readonly Queue<string> _order = new();

        public string Fingerprint { get; } = fingerprint;
        public HashSet<string> Seen { get; } = new(StringComparer.Ordinal);
        public bool Seeded { get; set; }
        public DateTime NextPollUtc { get; set; }

        public void Remember(IEnumerable<string> ids)
        {
            foreach (var id in ids)
            {
                if (Seen.Add(id))
                {
                    _order.Enqueue(id);
                }
            }

            while (_order.Count > MaxRemembered)
            {
                Seen.Remove(_order.Dequeue());
            }
        }
    }
}

using System.Text.Json;

namespace VoicePasswordReset.Agent.Sessions;

public sealed class FileCallContextStore : ICallContextStore
{
    private const int CurrentSchemaVersion = 1;
    private static readonly TimeSpan DefaultTerminalRetention = TimeSpan.FromHours(24);
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = false
    };

    private readonly object _gate = new();
    private readonly Dictionary<string, CallContext> _contexts = new(StringComparer.Ordinal);
    private readonly string _filePath;
    private readonly TimeSpan _terminalRetention;

    public FileCallContextStore(string filePath, TimeSpan? terminalRetention = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = Path.GetFullPath(filePath);
        _terminalRetention = terminalRetention ?? DefaultTerminalRetention;
        if (_terminalRetention <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(terminalRetention));

        var directory = Path.GetDirectoryName(_filePath);
        if (string.IsNullOrEmpty(directory))
            throw new InvalidOperationException("Call state file path must have a parent directory.");

        Directory.CreateDirectory(directory);
        Load();
    }

    public void Add(CallContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(context.CallContextId))
                throw new ArgumentException("Call context ID is required.", nameof(context));
            if (!_contexts.TryAdd(context.CallContextId, context))
                throw new InvalidOperationException("Call context already exists.");

            try
            {
                CleanupExpiredLocked(DateTimeOffset.UtcNow);
                PersistLocked();
            }
            catch
            {
                _contexts.Remove(context.CallContextId);
                throw;
            }
        }
    }

    public bool TryGetByCallContextId(string callContextId, out CallContext? context)
    {
        lock (_gate)
        {
            CleanupExpiredAndPersistLocked();
            return _contexts.TryGetValue(callContextId, out context);
        }
    }

    public IReadOnlyList<CallContext> GetAll()
    {
        lock (_gate)
        {
            CleanupExpiredAndPersistLocked();
            return _contexts.Values.ToArray();
        }
    }

    public T Update<T>(string callContextId, Func<CallContext, T> update)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(callContextId);
        ArgumentNullException.ThrowIfNull(update);
        lock (_gate)
        {
            if (!_contexts.TryGetValue(callContextId, out var context))
                throw new KeyNotFoundException("Call context was not found.");

            var before = ToSnapshot(context);
            try
            {
                var result = update(context);
                context.LastUpdatedAtUtc = DateTimeOffset.UtcNow;
                CleanupExpiredLocked(DateTimeOffset.UtcNow);
                PersistLocked();
                return result;
            }
            catch
            {
                Restore(context, before);
                throw;
            }
        }
    }

    public bool Remove(string callContextId)
    {
        lock (_gate)
        {
            if (!_contexts.Remove(callContextId, out var removed))
                return false;

            try
            {
                PersistLocked();
                return true;
            }
            catch
            {
                _contexts.Add(callContextId, removed);
                throw;
            }
        }
    }

    private void Load()
    {
        if (!File.Exists(_filePath))
            return;

        PersistedCallContextStore document;
        try
        {
            var bytes = File.ReadAllBytes(_filePath);
            document = JsonSerializer.Deserialize<PersistedCallContextStore>(bytes, SerializerOptions)
                       ?? throw new InvalidDataException("Call state file is empty.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("Call state file is invalid.", exception);
        }

        if (document.SchemaVersion != CurrentSchemaVersion || document.Calls is null)
            throw new InvalidDataException("Call state file schema is not supported.");

        var now = DateTimeOffset.UtcNow;
        foreach (var snapshot in document.Calls)
        {
            Validate(snapshot);
            var context = FromSnapshot(snapshot);
            if (context.LifecycleStatus is CallLifecycleStatus.Active or CallLifecycleStatus.Closing)
            {
                context.LifecycleStatus = CallLifecycleStatus.Terminal;
                context.LastUpdatedAtUtc = now;
            }

            if (!_contexts.TryAdd(context.CallContextId, context))
                throw new InvalidDataException("Call state file contains duplicate call IDs.");
        }

        if (CleanupExpiredLocked(now) ||
            _contexts.Values.Any(context => context.LastUpdatedAtUtc == now))
            PersistLocked();
    }

    private void CleanupExpiredAndPersistLocked()
    {
        if (CleanupExpiredLocked(DateTimeOffset.UtcNow))
            PersistLocked();
    }

    private bool CleanupExpiredLocked(DateTimeOffset now)
    {
        var expiredIds = _contexts.Values
            .Where(context =>
                context.LifecycleStatus == CallLifecycleStatus.Terminal &&
                !RequiresReconciliation(context) &&
                now - context.CreatedAtUtc >= _terminalRetention)
            .Select(context => context.CallContextId)
            .ToArray();

        foreach (var callContextId in expiredIds)
            _contexts.Remove(callContextId);

        return expiredIds.Length > 0;
    }

    private void PersistLocked()
    {
        var document = new PersistedCallContextStore(
            CurrentSchemaVersion,
            _contexts.Values.Select(ToSnapshot).ToList());
        var bytes = JsonSerializer.SerializeToUtf8Bytes(document, SerializerOptions);
        var temporaryPath = $"{_filePath}.{Guid.NewGuid():N}.tmp";

        try
        {
            using (var stream = new FileStream(
                       temporaryPath,
                       FileMode.CreateNew,
                       FileAccess.Write,
                       FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, _filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    private static bool RequiresReconciliation(CallContext context) =>
        context.RecoveryStatus is RecoveryStatus.LinkIssued or
            RecoveryStatus.ResetPending or
            RecoveryStatus.ResetFailed or
            RecoveryStatus.LinkRequested ||
        context.RecoveryStatus == RecoveryStatus.Verified && context.ResetLinkOperationId is not null;

    private static CallContextSnapshot ToSnapshot(CallContext context) =>
        new()
        {
            CallContextId = context.CallContextId,
            RecoveryId = context.RecoveryId,
            TicketId = context.TicketId,
            BeginRequestId = context.BeginRequestId,
            ResetLinkOperationId = context.ResetLinkOperationId,
            LastResetOperationId = context.LastResetOperationId,
            VerificationIdempotencyKeys = new Dictionary<string, string>(
                context.VerificationIdempotencyKeys,
                StringComparer.Ordinal),
            OperationIds = new Dictionary<string, string>(context.OperationIds, StringComparer.Ordinal),
            RecoveryStatus = context.RecoveryStatus,
            LifecycleStatus = context.LifecycleStatus,
            CancellationRequested = context.CancellationRequested,
            CreatedAtUtc = context.CreatedAtUtc,
            LastUpdatedAtUtc = context.LastUpdatedAtUtc
        };

    private static CallContext FromSnapshot(CallContextSnapshot snapshot)
    {
        var context = new CallContext
        {
            CallContextId = snapshot.CallContextId!,
            RecoveryId = snapshot.RecoveryId,
            TicketId = snapshot.TicketId,
            BeginRequestId = snapshot.BeginRequestId,
            ResetLinkOperationId = snapshot.ResetLinkOperationId,
            LastResetOperationId = snapshot.LastResetOperationId,
            RecoveryStatus = snapshot.RecoveryStatus,
            LifecycleStatus = snapshot.LifecycleStatus,
            CancellationRequested = snapshot.CancellationRequested,
            CreatedAtUtc = snapshot.CreatedAtUtc,
            LastUpdatedAtUtc = snapshot.LastUpdatedAtUtc
        };

        foreach (var entry in snapshot.VerificationIdempotencyKeys ?? new Dictionary<string, string>())
            context.VerificationIdempotencyKeys.Add(entry.Key, entry.Value);
        foreach (var entry in snapshot.OperationIds ?? new Dictionary<string, string>())
            context.OperationIds.Add(entry.Key, entry.Value);
        return context;
    }

    private static void Restore(CallContext context, CallContextSnapshot snapshot)
    {
        context.RecoveryId = snapshot.RecoveryId;
        context.TicketId = snapshot.TicketId;
        context.BeginRequestId = snapshot.BeginRequestId;
        context.ResetLinkOperationId = snapshot.ResetLinkOperationId;
        context.LastResetOperationId = snapshot.LastResetOperationId;
        context.RecoveryStatus = snapshot.RecoveryStatus;
        context.LifecycleStatus = snapshot.LifecycleStatus;
        context.CancellationRequested = snapshot.CancellationRequested;
        context.LastUpdatedAtUtc = snapshot.LastUpdatedAtUtc;
        context.VerificationIdempotencyKeys.Clear();
        foreach (var entry in snapshot.VerificationIdempotencyKeys ?? new Dictionary<string, string>())
            context.VerificationIdempotencyKeys.Add(entry.Key, entry.Value);
        context.OperationIds.Clear();
        foreach (var entry in snapshot.OperationIds ?? new Dictionary<string, string>())
            context.OperationIds.Add(entry.Key, entry.Value);
    }

    private static void Validate(CallContextSnapshot snapshot)
    {
        if (string.IsNullOrWhiteSpace(snapshot.CallContextId) ||
            !Enum.IsDefined(snapshot.RecoveryStatus) ||
            !Enum.IsDefined(snapshot.LifecycleStatus) ||
            snapshot.CreatedAtUtc == default ||
            snapshot.LastUpdatedAtUtc == default)
            throw new InvalidDataException("Call state file contains an invalid call record.");

        if (snapshot.VerificationIdempotencyKeys?.Any(entry =>
                string.IsNullOrWhiteSpace(entry.Key) || string.IsNullOrWhiteSpace(entry.Value)) == true ||
            snapshot.OperationIds?.Any(entry =>
                string.IsNullOrWhiteSpace(entry.Key) || string.IsNullOrWhiteSpace(entry.Value)) == true)
            throw new InvalidDataException("Call state file contains invalid operation identifiers.");
    }

    private sealed record PersistedCallContextStore(int SchemaVersion, List<CallContextSnapshot>? Calls);

    private sealed class CallContextSnapshot
    {
        public string? CallContextId { get; init; }
        public string? RecoveryId { get; init; }
        public string? TicketId { get; init; }
        public string? BeginRequestId { get; init; }
        public string? ResetLinkOperationId { get; init; }
        public string? LastResetOperationId { get; init; }
        public Dictionary<string, string>? VerificationIdempotencyKeys { get; init; }
        public Dictionary<string, string>? OperationIds { get; init; }
        public RecoveryStatus RecoveryStatus { get; init; }
        public CallLifecycleStatus LifecycleStatus { get; init; }
        public bool CancellationRequested { get; init; }
        public DateTimeOffset CreatedAtUtc { get; init; }
        public DateTimeOffset LastUpdatedAtUtc { get; init; }
    }
}

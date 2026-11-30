namespace VoicePasswordReset.Agent.Sessions;

public sealed class InMemoryCallContextStore : ICallContextStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, CallContext> _contexts = new(StringComparer.Ordinal);

    public void Add(CallContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        lock (_gate)
        {
            _contexts[context.CallContextId] = context;
        }
    }

    public bool TryGetByCallContextId(string callContextId, out CallContext? context)
    {
        lock (_gate)
            return _contexts.TryGetValue(callContextId, out context);
    }

    public IReadOnlyList<CallContext> GetAll()
    {
        lock (_gate)
            return _contexts.Values.ToArray();
    }

    public T Update<T>(string callContextId, Func<CallContext, T> update)
    {
        ArgumentNullException.ThrowIfNull(update);
        lock (_gate)
        {
            if (!_contexts.TryGetValue(callContextId, out var context))
                throw new KeyNotFoundException("Call context was not found.");

            var result = update(context);
            context.LastUpdatedAtUtc = DateTimeOffset.UtcNow;
            return result;
        }
    }

    public bool Remove(string callContextId)
    {
        lock (_gate)
            return _contexts.Remove(callContextId);
    }
}

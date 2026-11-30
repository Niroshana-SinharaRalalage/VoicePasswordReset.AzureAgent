namespace VoicePasswordReset.Agent.Sessions;

public interface ICallContextStore
{
    void Add(CallContext context);
    bool TryGetByCallContextId(string callContextId, out CallContext? context);
    IReadOnlyList<CallContext> GetAll();
    T Update<T>(string callContextId, Func<CallContext, T> update);
    bool Remove(string callContextId);
}

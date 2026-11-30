using VoicePasswordReset.Agent.Tools;

namespace VoicePasswordReset.Host;

public sealed class PendingCallStateReconciliationService(
    VoiceToolDispatcher dispatcher,
    ILogger<PendingCallStateReconciliationService> logger) : BackgroundService
{
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(RetryInterval);
        do
        {
            try
            {
                await dispatcher.ReconcilePendingOperationsAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (HttpRequestException exception)
            {
                logger.LogError(
                    exception,
                    "Pending call-state reconciliation failed; accepted reset operations remain unresolved.");
            }
            catch (OperationCanceledException exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(
                    exception,
                    "Pending call-state reconciliation timed out; unresolved operations will be retried.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }
}

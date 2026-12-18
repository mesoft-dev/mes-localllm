using MesLocalLlm.Core.Interfaces;
using MesLocalLlm.Infrastructure.Services;

namespace MesLocalLlm.Api.Workers;

/// <summary>
/// Background worker executing persisted DocumentProcessingJobs with bounded concurrency (T1).
/// </summary>
public sealed class DocumentProcessingWorker(
    IServiceScopeFactory scopeFactory,
    IDocumentJobQueueSignal queueSignal,
    ILogger<DocumentProcessingWorker> logger) : BackgroundService
{
    private const int MaxConcurrency = 2;
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan IdlePollInterval = TimeSpan.FromMilliseconds(1500);
    private readonly string _workerId = $"worker-{Environment.MachineName}-{Guid.NewGuid():N}"[..32];
    private readonly SemaphoreSlim _concurrency = new(MaxConcurrency, MaxConcurrency);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var activeTasks = new List<Task>();

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _concurrency.WaitAsync(stoppingToken);
                using var claimScope = scopeFactory.CreateScope();
                var queue = claimScope.ServiceProvider.GetRequiredService<IDocumentJobQueueService>();
                var job = await queue.TryClaimNextJobAsync(_workerId, LeaseDuration, cancellationToken: stoppingToken);

                if (job is null)
                {
                    _concurrency.Release();
                    await queueSignal.WaitAsync(IdlePollInterval, stoppingToken);
                    continue;
                }

                var jobId = job.Id;
                var task = Task.Run(async () =>
                {
                    try
                    {
                        using var runScope = scopeFactory.CreateScope();
                        var runQueue = runScope.ServiceProvider.GetRequiredService<IDocumentJobQueueService>();
                        var workflow = runScope.ServiceProvider.GetRequiredService<IInsuranceAgentWorkflow>();
                        await runQueue.ExecuteClaimedJobAsync(jobId, workflow, stoppingToken);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        logger.LogError(ex, "Background worker failed executing job {JobId}", jobId);
                    }
                    finally
                    {
                        _concurrency.Release();
                    }
                }, stoppingToken);

                activeTasks.RemoveAll(t => t.IsCompleted);
                activeTasks.Add(task);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                // Database may still be starting up; back off gently.
                if (_concurrency.CurrentCount < MaxConcurrency)
                {
                    _concurrency.Release();
                }

                logger.LogDebug(ex, "DocumentProcessingWorker polling deferred.");
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        if (activeTasks.Count > 0)
        {
            await Task.WhenAll(activeTasks);
        }
    }
}

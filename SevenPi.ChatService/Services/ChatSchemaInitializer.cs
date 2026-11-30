using Microsoft.Extensions.Hosting;

namespace SevenPi.ChatService.Services;

public sealed class ChatSchemaInitializer(ChatStore store, ILogger<ChatSchemaInitializer> logger) : BackgroundService
{
    private volatile bool _isReady;

    public bool IsReady => _isReady;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var delay = TimeSpan.FromSeconds(10);
        while (!stoppingToken.IsCancellationRequested && !_isReady)
        {
            try
            {
                await store.EnsureSchemaAsync(stoppingToken);
                _isReady = true;
                logger.LogInformation("7Pi chat database schema is ready.");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError("Chat database is not ready yet ({ErrorType}). Retrying in {DelaySeconds} seconds.", ex.GetType().Name, delay.TotalSeconds);
                try
                {
                    await Task.Delay(delay, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }
    }
}

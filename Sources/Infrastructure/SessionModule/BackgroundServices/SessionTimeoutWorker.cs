using Application.SessionModule.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
namespace Infrastructure.SessionModule.BackgroundServices;

// D5: BackgroundService singleton chỉ giữ scope factory + dependency singleton an toàn;
// mỗi lượt tạo một scope để dùng DbContext/use case scoped. Một lượt quét ngay khi khởi
// động, sau đó lặp theo ScanInterval; await tuần tự nên không overlap vòng quét trong
// cùng process. Domain/Application không phụ thuộc hosting.
public sealed class SessionTimeoutWorker(
    IServiceScopeFactory scopeFactory,
    SessionTimeoutWorkerOptions options,
    ILogger<SessionTimeoutWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(1, options.ScanIntervalSeconds));
        while (!stoppingToken.IsCancellationRequested)
        {
            await ScanOnceAsync(stoppingToken);
            try
            {
                await Task.Delay(interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task ScanOnceAsync(CancellationToken ct)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var scanner = scope.ServiceProvider.GetRequiredService<ISessionTimeoutScanner>();
            var closed = await scanner.ScanOnceAsync(ct);
            if (closed > 0)
                logger.LogInformation("Session timeout scan closed {ClosedCount} expired session(s).", closed);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Shutdown: không log như lỗi, để vòng lặp thoát sạch.
        }
        catch (Exception ex)
        {
            // DB lỗi/timeout: chỉ log thông tin lỗi, không log dữ liệu phiên/token/payload;
            // để vòng sau thử lại có delay (không busy-loop).
            logger.LogError(ex, "Session timeout scan failed; retrying on the next interval.");
        }
    }
}

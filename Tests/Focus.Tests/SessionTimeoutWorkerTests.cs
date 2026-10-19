using Application.SessionModule.Abstractions;
using Infrastructure;
using Infrastructure.SessionModule.BackgroundServices;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;
namespace Focus.Tests;

public sealed class SessionTimeoutWorkerTests
{
    [Fact]
    public async Task Worker_scans_immediately_then_stops_on_shutdown()
    {
        var probe = new Probe();
        await using var provider = BuildProvider(probe, intervalSeconds: 60);
        var worker = provider.GetRequiredService<SessionTimeoutWorker>();

        await worker.StartAsync(CancellationToken.None);
        await probe.WaitForCallsAsync(1, TimeSpan.FromSeconds(5));
        Assert.Equal(1, probe.Calls);

        await worker.StopAsync(CancellationToken.None);
        var callsAfterStop = probe.Calls;
        await Task.Delay(150);
        Assert.Equal(callsAfterStop, probe.Calls);
    }

    [Fact]
    public async Task Worker_disposes_the_scope_after_each_scan()
    {
        var probe = new Probe();
        await using var provider = BuildProvider(probe, intervalSeconds: 60);
        var worker = provider.GetRequiredService<SessionTimeoutWorker>();

        await worker.StartAsync(CancellationToken.None);
        await probe.WaitForCallsAsync(1, TimeSpan.FromSeconds(5));
        await worker.StopAsync(CancellationToken.None);

        Assert.True(probe.Disposals >= 1);
    }

    [Fact]
    public async Task Worker_retries_after_failure_with_a_delay()
    {
        var probe = new Probe { FailTimes = 1 };
        await using var provider = BuildProvider(probe, intervalSeconds: 1);
        var worker = provider.GetRequiredService<SessionTimeoutWorker>();

        await worker.StartAsync(CancellationToken.None);
        await probe.WaitForSuccessAsync(TimeSpan.FromSeconds(10));
        await worker.StopAsync(CancellationToken.None);

        Assert.True(probe.Calls >= 2, $"calls={probe.Calls}");
        var gaps = probe.Gaps;
        Assert.NotEmpty(gaps);
        // DB lỗi rồi vòng sau thử lại phải có delay, không busy-loop.
        Assert.True(gaps[0] >= TimeSpan.FromMilliseconds(800), $"gap={gaps[0]}");
    }

    [Fact]
    public void Worker_registration_is_controlled_by_config()
    {
        var enabled = new ServiceCollection();
        enabled.AddSessionInfrastructure(Configuration(new Dictionary<string, string?>()));
        Assert.Contains(enabled, x => x.ServiceType == typeof(IHostedService)
            && x.ImplementationType == typeof(SessionTimeoutWorker));

        var disabled = new ServiceCollection();
        disabled.AddSessionInfrastructure(Configuration(new Dictionary<string, string?>
        {
            ["SessionTimeout:Enabled"] = "false"
        }));
        Assert.DoesNotContain(disabled, x => x.ServiceType == typeof(IHostedService)
            && x.ImplementationType == typeof(SessionTimeoutWorker));
    }

    private static IConfiguration Configuration(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    private static ServiceProvider BuildProvider(Probe probe, int intervalSeconds)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(probe);
        services.AddSingleton(new SessionTimeoutWorkerOptions { ScanIntervalSeconds = intervalSeconds });
        services.AddScoped<ProbeScanner>();
        services.AddScoped<ISessionTimeoutScanner>(sp => sp.GetRequiredService<ProbeScanner>());
        services.AddSingleton<SessionTimeoutWorker>();
        return services.BuildServiceProvider();
    }

    private sealed class ProbeScanner(Probe probe) : ISessionTimeoutScanner, IDisposable
    {
        public Task<int> ScanOnceAsync(CancellationToken ct)
        {
            probe.RecordCall();
            return Task.FromResult(0);
        }

        public void Dispose() => probe.RecordDispose();
    }

    private sealed class Probe
    {
        private readonly TaskCompletionSource success = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly List<long> callTicks = [];
        private readonly object gate = new();
        private int calls;
        private int disposals;
        private int failTimes;

        public int Calls => Volatile.Read(ref calls);
        public int Disposals => Volatile.Read(ref disposals);
        public int FailTimes { get => failTimes; set => failTimes = value; }

        public IReadOnlyList<TimeSpan> Gaps
        {
            get
            {
                lock (gate)
                    return callTicks.Zip(callTicks.Skip(1), (a, b) => TimeSpan.FromTicks(b - a)).ToList();
            }
        }

        public void RecordCall()
        {
            Interlocked.Increment(ref calls);
            lock (gate) callTicks.Add(DateTime.UtcNow.Ticks);
            if (Interlocked.Decrement(ref failTimes) >= 0) throw new InvalidOperationException("db down");
            success.TrySetResult();
        }

        public void RecordDispose() => Interlocked.Increment(ref disposals);

        public async Task WaitForCallsAsync(int expected, TimeSpan timeout)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (timer.Elapsed < timeout)
            {
                if (Calls >= expected) return;
                await Task.Delay(10);
            }
            throw new TimeoutException($"Expected at least {expected} scan call(s), saw {Calls}.");
        }

        public Task WaitForSuccessAsync(TimeSpan timeout) => success.Task.WaitAsync(timeout);
    }
}

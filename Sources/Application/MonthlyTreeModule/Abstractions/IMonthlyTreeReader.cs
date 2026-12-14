using Application.MonthlyTreeModule.Contracts;

namespace Application.MonthlyTreeModule.Abstractions;

public interface IMonthlyTreeReader
{
    Task<TreeMonthSnapshot?> GetAsync(Guid ownerId, DateOnly month, int pageSize, string? cursor,
        string? cluster, string? snapshotToken, CancellationToken ct);
}

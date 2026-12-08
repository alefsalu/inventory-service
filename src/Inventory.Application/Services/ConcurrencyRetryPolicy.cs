using Inventory.Application.Abstractions;
using Inventory.Domain.Common;

namespace Inventory.Application.Services;

public sealed class ConcurrencyRetryPolicy
{
    public const int MaxRetries = 2;

    private readonly IUnitOfWork _unitOfWork;
    private readonly Func<int, CancellationToken, Task> _delayAsync;

    public ConcurrencyRetryPolicy(IUnitOfWork unitOfWork)
        : this(unitOfWork, DefaultJitterDelayAsync)
    {
    }

    public ConcurrencyRetryPolicy(IUnitOfWork unitOfWork, Func<int, CancellationToken, Task> delayAsync)
    {
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _delayAsync = delayAsync ?? throw new ArgumentNullException(nameof(delayAsync));
    }

    public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(action);

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await action(ct);
            }
            catch (ConcurrentModificationException) when (attempt < MaxRetries)
            {
                _unitOfWork.ResetTracking();
                await _delayAsync(attempt + 1, ct);
            }
        }
    }

    private static Task DefaultJitterDelayAsync(int retryNumber, CancellationToken ct)
    {
        var delayMs = Random.Shared.Next(10, 40);
        return Task.Delay(delayMs, ct);
    }
}

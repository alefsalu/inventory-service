namespace Inventory.Application.Abstractions;

public interface IUnitOfWork
{
    Task SaveChangesAsync(CancellationToken ct = default);

    void ResetTracking();
}

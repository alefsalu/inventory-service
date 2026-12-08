using Inventory.Domain.Common;

namespace Inventory.Domain.ValueObjects;

public sealed record ReservationTtl
{
    public const int DefaultSeconds = 900;
    public const int MinSeconds = 5;
    public const int MaxSeconds = 86400;

    private ReservationTtl(int seconds)
    {
        Seconds = seconds;
    }

    public int Seconds { get; }

    public TimeSpan Duration => TimeSpan.FromSeconds(Seconds);

    public static ReservationTtl Create(int? seconds)
    {
        var resolved = seconds ?? DefaultSeconds;
        if (resolved < MinSeconds || resolved > MaxSeconds)
        {
            throw new ValidationDomainException(
                "ttlSeconds",
                $"TTL must be between {MinSeconds} and {MaxSeconds} seconds.");
        }

        return new ReservationTtl(resolved);
    }
}

// ---------------------------------------------------------------------------
// SMP recovery and NIC compensation, for the EPS.
//
//   - standard employers recover 92% of the SMP paid;
//   - small employers recover 100% plus 3% of it as compensation for the
//     employer NICs paid on it (103% in all).
//
// Only the STATUTORY amount is recoverable. A contractual top-up is the
// employer's own cost, so these take SMP, never total pay.
// ---------------------------------------------------------------------------
namespace Hmrc.Rti.Api.Application.Smp;

public enum SmpEmployerRelief
{
    Standard = 1,
    SmallEmployer = 2,
}

public sealed record SmpRecoveryAmounts(decimal SmpPaid, decimal Recoverable, decimal NicCompensation);

public static class SmpRecovery
{
    public static SmpRecoveryAmounts Calculate(decimal smpPaid, SmpEmployerRelief relief) => relief switch
    {
        SmpEmployerRelief.Standard => new(smpPaid, Money(smpPaid * 0.92m), 0m),
        SmpEmployerRelief.SmallEmployer => new(smpPaid, Money(smpPaid), Money(smpPaid * 0.03m)),
        _ => throw new ArgumentOutOfRangeException(nameof(relief), relief, "Unknown employer relief."),
    };

    /// <summary>Recovery on the statutory part of the given weeks; top-ups are ignored.</summary>
    public static SmpRecoveryAmounts Calculate(IEnumerable<SmpWeek> weeks, SmpEmployerRelief relief) =>
        Calculate(weeks.Sum(w => w.StatutoryAmount), relief);

    private static decimal Money(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);
}

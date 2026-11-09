using Hmrc.Rti.Api.Application.Smp;
using Xunit;

namespace Hmrc.Rti.Tests;

public class SmpRecoveryTests
{
    [Fact]
    public void Standard_employers_recover_ninety_two_percent()
    {
        var amounts = SmpRecovery.Calculate(1000m, SmpEmployerRelief.Standard);

        Assert.Equal(920.00m, amounts.Recoverable);
        Assert.Equal(0m, amounts.NicCompensation);
    }

    [Fact]
    public void Small_employers_recover_all_of_it_plus_three_percent_compensation()
    {
        var amounts = SmpRecovery.Calculate(1000m, SmpEmployerRelief.SmallEmployer);

        Assert.Equal(1000.00m, amounts.Recoverable);
        Assert.Equal(30.00m, amounts.NicCompensation);
    }

    [Fact]
    public void Contractual_top_ups_are_never_recoverable()
    {
        var plain = SmpCalculator.Calculate(new SmpCalculationInput
        {
            SmpStartDate = new DateOnly(2025, 6, 1), AverageWeeklyEarnings = 300m,
        });
        var withTopUp = SmpCalculator.Calculate(new SmpCalculationInput
        {
            SmpStartDate = new DateOnly(2025, 6, 1), AverageWeeklyEarnings = 300m,
            ContractualWeeklyPay = [400m, 400m, 400m, 400m, 400m, 400m],
        });

        Assert.Equal(
            SmpRecovery.Calculate(plain, SmpEmployerRelief.Standard),
            SmpRecovery.Calculate(withTopUp, SmpEmployerRelief.Standard));
    }
}

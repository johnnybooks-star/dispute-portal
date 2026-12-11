namespace DisputePortal.Disputes.Domain.Tests;

public sealed class MoneyTests
{
    [Theory]
    [InlineData("zar")]
    [InlineData("ZA")]
    [InlineData("ZARR")]
    [InlineData("Z1R")]
    [InlineData("")]
    public void Currency_must_be_a_three_letter_upper_case_code(string currency) =>
        Should.Throw<ArgumentException>(() => new Money(100, currency));

    [Fact]
    public void Amounts_in_the_same_currency_compare_by_value()
    {
        (Money.Zar(500) > Money.Zar(499)).ShouldBeTrue();
        (Money.Zar(500) >= Money.Zar(500)).ShouldBeTrue();
        (Money.Zar(499) < Money.Zar(500)).ShouldBeTrue();
        (Money.Zar(500) <= Money.Zar(500)).ShouldBeTrue();
        Money.Zar(500).ShouldBe(Money.Zar(500));
    }

    [Fact]
    public void Amounts_in_different_currencies_cannot_be_compared() =>
        Should.Throw<InvalidOperationException>(() => Money.Zar(500) > new Money(500, "USD"));

    [Fact]
    public void Only_amounts_above_zero_are_positive()
    {
        Money.Zar(1).IsPositive.ShouldBeTrue();
        Money.Zar(0).IsPositive.ShouldBeFalse();
        Money.Zar(-1).IsPositive.ShouldBeFalse();
    }

    [Theory]
    [InlineData(12_550, "ZAR 125.50")]
    [InlineData(5, "ZAR 0.05")]
    [InlineData(-50, "ZAR -0.50")]
    public void Diagnostic_text_is_exact(long cents, string expected) =>
        Money.Zar(cents).ToString().ShouldBe(expected);
}

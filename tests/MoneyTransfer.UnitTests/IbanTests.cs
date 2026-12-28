using MoneyTransfer.Domain;

namespace MoneyTransfer.UnitTests;

public class IbanTests
{
    [Fact]
    public void Accepts_the_example_iban_of_the_official_registry() =>
        Assert.True(Iban.IsValid("TR330006100519786457841326"));

    [Fact]
    public void Generated_ibans_are_valid() =>
        Assert.All(Enumerable.Range(0, 1000), _ => Assert.True(Iban.IsValid(Iban.Generate())));

    [Fact]
    public void Computes_the_check_digits() =>
        Assert.Equal("TR330006100519786457841326", Iban.Create("00061", "0519786457841326"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("TR340006100519786457841326")] // wrong check digits
    [InlineData("TR330006100519786457841362")] // two digits swapped
    [InlineData("TR33000610051978645784132")] // too short
    [InlineData("DE330006100519786457841326")] // not Turkish
    [InlineData("TR33000610051978645784132X")]
    public void Rejects_invalid_values(string? value) => Assert.False(Iban.IsValid(value));

    [Fact]
    public void Normalizes_spaces_and_case() =>
        Assert.Equal("TR330006100519786457841326", Iban.Normalize("tr33 0006 1005 1978 6457 8413 26"));
}
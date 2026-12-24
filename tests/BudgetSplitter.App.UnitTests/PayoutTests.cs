using BudgetSplitter.App.Services;

public class PayoutTests
{
    [Theory]
    [InlineData("Т Банк", "Т-Банк")]
    [InlineData("т", "Т-Банк")]
    [InlineData("тиньКОФФ", "Т-Банк")]
    [InlineData("т-банк", "Т-Банк")]
    [InlineData("Сбер", "Сбер")]
    [InlineData("СпЕр", "Сбер")]
    [InlineData("Спербанк", "Сбер")]
    [InlineData("СБЕРБАНК", "Сбер")]
    public void Aliases(string input, string name) => Assert.Equal(name, PayoutInput.Normalize(input).Name);

    [Fact]
    public void Values()
    {
        Assert.Equal(PayoutInput.Normalize("Альфа - банк").Key, PayoutInput.Normalize("альфабанк").Key);
        Assert.Throws<FormatException>(() => PayoutInput.Normalize("+7 999 1234567"));
        Assert.Equal(("phone", "+79991234567"), PayoutInput.Parse("8 (999) 123-45-67"));
        Assert.Equal(("card", "4111111111111111"), PayoutInput.Parse("4111 1111 1111 1111"));
        Assert.Equal("link", PayoutInput.Parse("https://example.org/pay?a=1").Kind);
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://bank.ru@other.ru/")]
    [InlineData("4111111111111112")]
    [InlineData("0000000000000000")]
    public void Invalid(string input) => Assert.Throws<FormatException>(() => PayoutInput.Parse(input));
}

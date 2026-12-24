using System.Text.RegularExpressions;

namespace BudgetSplitter.App.Services;

public static class PayoutInput
{
    public static (string Key, string Name) Normalize(string bank)
    {
        var name = Regex.Replace(bank.Trim(), @" +", " ");
        if (!Regex.IsMatch(name, @"\A[A-Za-zА-Яа-яЁё][A-Za-zА-Яа-яЁё 0-9-]{0,47}\z") ||
            name.Count(char.IsDigit) > 4)
            throw new FormatException("Проверьте название банка");
        var key = name.Replace("-", "").Replace(" ", "").ToLowerInvariant();
        return key switch
        {
            "т" or "тбанк" or "тинькофф" or "тинькоффбанк" or "tbank" or "tinkoff" => ("тбанк", "Т-Банк"),
            "сбер" or "спер" or "спербанк" or "сбербанк" or "sber" or "sberbank" => ("сбер", "Сбер"),
            _ => (key, name)
        };
    }

    public static (string Kind, string Value) Parse(string input)
    {
        var text = input.Trim();
        if (text.Length <= 1024 && Uri.TryCreate(text, UriKind.Absolute, out var uri)
            && uri.Scheme == "https" && uri.HostNameType == UriHostNameType.Dns && uri.Host.Contains('.')
            && uri.UserInfo == "" && uri.IsWellFormedOriginalString())
            return ("link", uri.AbsoluteUri);

        var digits = Regex.Replace(text, @"[ ()-]", "");
        if (Regex.IsMatch(digits, @"\A(?:\+7|7|8)?[349][0-9]{9}\z"))
            return ("phone", "+7" + digits[^10..]);

        if (Regex.IsMatch(digits, @"\A[1-9][0-9]{12,18}\z") && !text.Contains('(') && !text.Contains(')'))
        {
            var sum = 0;
            for (int i = 1; i <= digits.Length; i++)
            {
                var value = (digits[^i] - '0') * (i % 2 == 0 ? 2 : 1);
                sum += value > 9 ? value - 9 : value;
            }
            if (sum % 10 == 0) return ("card", digits);
        }
        throw new FormatException("Введите российский номер телефона, номер карты или HTTPS-ссылку");
    }
}

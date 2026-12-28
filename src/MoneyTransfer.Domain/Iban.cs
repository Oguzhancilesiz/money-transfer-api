using System.Globalization;
using System.Security.Cryptography;

namespace MoneyTransfer.Domain;

/// <summary>Turkish IBAN (TR + 2 check digits + 5 digit bank code + reserved 0 + 16 digit account number).</summary>
public static class Iban
{
    public const int Length = 26;

    /// <summary>Made-up bank code, not assigned to a real bank.</summary>
    public const string BankCode = "99999";

    public static string Generate()
    {
        var accountNumber = RandomNumberGenerator.GetString("0123456789", 16);
        return Create(BankCode, accountNumber);
    }

    public static string Create(string bankCode, string accountNumber)
    {
        var body = $"{bankCode}0{accountNumber}";
        var checkDigits = 98 - Mod97($"{body}TR00");
        return string.Create(CultureInfo.InvariantCulture, $"TR{checkDigits:00}{body}");
    }

    public static string Normalize(string value) =>
        value.Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant();

    /// <summary>Checks length, characters and the ISO 13616 mod-97 checksum, so most typos never reach the database.</summary>
    public static bool IsValid(string? value)
    {
        if (value is not { Length: Length } || !value.StartsWith("TR", StringComparison.Ordinal))
        {
            return false;
        }

        return value.Skip(2).All(char.IsAsciiDigit) && Mod97(value[4..] + value[..4]) == 1;
    }

    private static int Mod97(string value)
    {
        var remainder = 0;
        foreach (var c in value)
        {
            // Letters count as two digits: A = 10 ... Z = 35.
            remainder = char.IsAsciiDigit(c)
                ? (remainder * 10 + (c - '0')) % 97
                : (remainder * 100 + (c - 'A' + 10)) % 97;
        }

        return remainder;
    }
}
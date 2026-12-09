using System.Text.RegularExpressions;

namespace ShopAssist.Core.Safety;

public static class PiiRedactor
{
    // 13 to 19 digits, optionally separated by spaces or dashes.
    private static readonly Regex CardCandidate = new(@"\b(?:\d[ -]?){13,19}\b", RegexOptions.Compiled);
    private static readonly Regex Email = new(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}", RegexOptions.Compiled);

    // At least 9 digits. Order numbers and dates such as 2026-11-12 (8 digits) are not matched.
    private static readonly Regex Phone = new(@"(?<!\w)\+?\d(?:[ -]?\d){8,}(?!\w)", RegexOptions.Compiled);

    public static string Redact(string text)
    {
        // A digit run is a card only if it passes the Luhn checksum, which cards use to catch typos.
        var s = CardCandidate.Replace(text, m => IsLuhnValid(m.Value) ? "[CARD REMOVED]" : m.Value);
        s = Email.Replace(s, "[EMAIL REMOVED]");
        s = Phone.Replace(s, "[PHONE REMOVED]");
        return s;
    }

    private static bool IsLuhnValid(string candidate)
    {
        var digits = candidate.Where(char.IsDigit).ToArray();
        if (digits.Length < 13) return false;

        int sum = 0;
        bool doubleIt = false;
        for (int i = digits.Length - 1; i >= 0; i--)
        {
            int d = digits[i] - '0';
            if (doubleIt)
            {
                d *= 2;
                if (d > 9) d -= 9;
            }
            sum += d;
            doubleIt = !doubleIt;
        }
        return sum % 10 == 0;
    }
}

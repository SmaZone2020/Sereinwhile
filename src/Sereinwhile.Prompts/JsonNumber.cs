using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Sereinwhile.Prompts;

internal static class JsonNumber
{
    internal static bool TryGetDecimal(JsonElement value, out decimal number)
    {
        number = default;
        if (value.ValueKind != JsonValueKind.Number)
        {
            return false;
        }

        var raw = value.GetRawText();
        if (!decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out number))
        {
            return false;
        }

        // DeepEquals handles numeric equality; canonical text comparison proves
        // decimal.TryParse did not round a token that exceeds decimal precision.
        var parsed = JsonSerializer.SerializeToElement(number);
        return JsonElement.DeepEquals(value, parsed) && MatchesExactText(raw, number);
    }

    private static bool MatchesExactText(string raw, decimal number) =>
        TryCanonicalize(raw, out var source) &&
        TryCanonicalize(number.ToString("G29", CultureInfo.InvariantCulture), out var parsed) &&
        source == parsed;

    private static bool TryCanonicalize(
        string raw,
        out (bool Negative, string Digits, int Exponent) canonical)
    {
        canonical = (false, string.Empty, 0);
        if (raw.Length is 0 or > 512)
        {
            return false;
        }

        var index = 0;
        var negative = false;
        if (raw[index] == '-')
        {
            negative = true;
            index++;
        }

        if (index == raw.Length)
        {
            return false;
        }

        var digits = new StringBuilder(raw.Length);
        var fractionDigits = 0;
        var sawDigits = false;

        while (index < raw.Length && char.IsAsciiDigit(raw[index]))
        {
            digits.Append(raw[index]);
            sawDigits = true;
            index++;
        }

        if (index < raw.Length && raw[index] == '.')
        {
            index++;
            while (index < raw.Length && char.IsAsciiDigit(raw[index]))
            {
                digits.Append(raw[index]);
                fractionDigits++;
                sawDigits = true;
                index++;
            }
        }

        if (!sawDigits)
        {
            return false;
        }

        var exponent = 0;
        if (index < raw.Length && raw[index] is 'e' or 'E')
        {
            index++;
            var exponentNegative = false;
            if (index < raw.Length && raw[index] is '+' or '-')
            {
                exponentNegative = raw[index] == '-';
                index++;
            }

            var start = index;
            while (index < raw.Length && char.IsAsciiDigit(raw[index]))
            {
                index++;
            }

            var span = raw.AsSpan(start, index - start);
            if (span.IsEmpty ||
                span.Length > 6 ||
                !int.TryParse(span, NumberStyles.None, CultureInfo.InvariantCulture, out exponent))
            {
                return false;
            }

            if (exponentNegative)
            {
                exponent = -exponent;
            }
        }

        if (index != raw.Length)
        {
            return false;
        }

        var text = digits.ToString();
        var first = 0;
        while (first < text.Length && text[first] == '0')
        {
            first++;
        }

        if (first == text.Length)
        {
            canonical = (false, "0", 0);
            return true;
        }

        var last = text.Length - 1;
        while (last >= first && text[last] == '0')
        {
            last--;
            exponent++;
        }

        canonical = (negative, text[first..(last + 1)], exponent - fractionDigits);
        return true;
    }
}

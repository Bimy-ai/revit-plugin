namespace BimyRevit.Services;

/// <summary>
/// The payload's colour strings → bytes. One parser, because there were two:
/// the material factory refused anything shorter than six hex digits (keeping a
/// default grey) while the object factory sliced blindly and threw, which cost
/// the whole material. Both now accept what the app can actually emit —
/// <c>#rrggbb</c>, <c>rrggbb</c>, the CSS shorthand <c>#rgb</c>, and
/// <c>#rrggbbaa</c> (alpha ignored; transparency travels in its own field).
/// </summary>
internal static class HexColor
{
    public static bool TryParse(string? value, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        if (string.IsNullOrWhiteSpace(value)) return false;

        var s = value.Trim().TrimStart('#');
        if (s.Length == 3)
        {
            // #abc is #aabbcc — expanding beats dropping the colour entirely.
            if (!Nibble(s[0], out var r1) || !Nibble(s[1], out var g1) || !Nibble(s[2], out var b1))
                return false;
            r = (byte)(r1 * 17);
            g = (byte)(g1 * 17);
            b = (byte)(b1 * 17);
            return true;
        }
        if (s.Length is 6 or 8)
            return Byte(s, 0, out r) && Byte(s, 2, out g) && Byte(s, 4, out b);
        return false;
    }

    /// <summary>The canonical <c>#rrggbb</c> spelling, for names and cache keys
    /// — so <c>#abc</c> and <c>#AABBCC</c> are one colour, not three.</summary>
    public static string? Normalize(string? value)
        => TryParse(value, out var r, out var g, out var b) ? $"#{r:x2}{g:x2}{b:x2}" : null;

    private static bool Byte(string s, int at, out byte value)
    {
        value = 0;
        if (!Nibble(s[at], out var hi) || !Nibble(s[at + 1], out var lo)) return false;
        value = (byte)(hi * 16 + lo);
        return true;
    }

    private static bool Nibble(char c, out int value)
    {
        value = c switch
        {
            >= '0' and <= '9' => c - '0',
            >= 'a' and <= 'f' => c - 'a' + 10,
            >= 'A' and <= 'F' => c - 'A' + 10,
            _ => -1,
        };
        return value >= 0;
    }
}

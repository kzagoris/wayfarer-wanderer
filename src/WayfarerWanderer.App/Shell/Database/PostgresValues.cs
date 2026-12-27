using System.Data.Common;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Npgsql;
using NpgsqlTypes;
using WayfarerWanderer.App.Shell.Tables;

namespace WayfarerWanderer.App.Shell.Database;

/// <summary>PostgreSQL's values by the text its server writes them in. Its driver reads many into a .NET type that holds
/// less (a number past 28 digits, infinity, an interval of months, a year before Christ) or none at all, so the server is
/// asked for their text: a value .NET holds whole becomes that value, any other stays the server's own words, which it
/// reads back as they are.</summary>
internal static partial class PostgresValues
{
    /// <summary>Asks for a command's results as the server's text, where it is a PostgreSQL one.</summary>
    public static void AskText(DbCommand command)
    {
        if (command is NpgsqlCommand postgres)
        {
            postgres.AllResultTypesAreUnknown = true;
        }
    }

    /// <summary>The same of a batch, whose setting Npgsql keeps to itself.</summary>
    public static void AskText(DbBatch batch)
    {
        if (batch is NpgsqlBatch postgres)
        {
            SetText(postgres, true);
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_AllResultTypesAreUnknown")]
    private static extern void SetText(NpgsqlBatch batch, bool text);

    /// <summary>A value of a column of <paramref name="type"/> (as Npgsql names it) from the server's text for it.</summary>
    public static object Read(string type, string text)
    {
        string plain = Plain(type);
        if (plain.EndsWith("[]", StringComparison.Ordinal))
        {
            return Items(text, plain[..^2]) is { } items ? new DatabaseComposite(text, JsonRows.Of(items)) : text;
        }
        return plain switch
        {
            "boolean" => text switch { "t" => true, "f" => false, _ => text },
            "smallint" => short.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out short small) ? small : text,
            "integer" => int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int whole) ? whole : text,
            "bigint" or "oid" => long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long big) ? big : text,
            "numeric" => Exact(text) ?? text,
            // The server writes the shortest text that reads back as the same number.
            "real" => float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float single) ? single : text,
            "double precision" => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? number : text,
            "money" => Dollars().Match(text) is { Success: true } money
                ? decimal.Parse(money.Groups[1].Value + money.Groups[2].Value.Replace(",", string.Empty, StringComparison.Ordinal), CultureInfo.InvariantCulture) : text,
            "uuid" => Guid.TryParseExact(text, "D", out Guid id) ? id : text,
            "bytea" => Bytes(text) ?? (object)text,
            "date" => DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day) ? day : text,
            // .NET reads the day's end, 24:00, as its start.
            "time without time zone" => !text.StartsWith("24", StringComparison.Ordinal) && TimeOnly.TryParseExact(text, "HH:mm:ss.FFFFFF", CultureInfo.InvariantCulture, DateTimeStyles.None, out TimeOnly time) ? time : text,
            "timestamp without time zone" => Stamp(text) ?? (object)text,
            "timestamp with time zone" => Instant(text) ?? (object)text,
            _ => text,
        };
    }

    /// <summary>A value read as text the server reads back as the same value of its column's type.</summary>
    public static string Write(object value) => value switch
    {
        byte[] bytes => "\\x" + Convert.ToHexString(bytes),
        DateTime { Kind: DateTimeKind.Utc } at => at.ToString("yyyy-MM-dd HH:mm:ss.FFFFFF", CultureInfo.InvariantCulture) + "+00",
        double number when double.IsInfinity(number) => number > 0 ? "Infinity" : "-Infinity",
        float number when float.IsInfinity(number) => number > 0 ? "Infinity" : "-Infinity",
        _ => RowValues.Text(value) ?? string.Empty,
    };

    /// <summary>A parameter of <paramref name="value"/> the server reads as a literal of the type its place needs, so a key of
    /// any type is compared as its column's own.</summary>
    public static NpgsqlParameter Literal(string name, object? value) =>
        new(name, NpgsqlDbType.Unknown) { Value = value is null or DBNull ? DBNull.Value : Write(value) };

    /// <summary>Whether a column keeps moments in time, which the grid shows in the person's own time zone.</summary>
    public static bool IsMoment(string type) => Plain(type) == "timestamp with time zone";

    /// <summary>The text written into a cell of moments, as sent to the server: with the offset it names, or that of
    /// <paramref name="zone"/>, in which the grid shows them, at that date. A time the clocks skip there or show twice, and
    /// text whose zone or order of day and month can't be told, are refused.</summary>
    public static string Moment(string text, TimeZoneInfo zone)
    {
        string written = text.Trim();
        if (written.ToLowerInvariant() is "infinity" or "-infinity" or "epoch" or "now" || Zoned().IsMatch(written))
        {
            return written;
        }
        Match local = Local().Match(written);
        string clock = local.Groups["clock"] is { Success: true } hour ? hour.Value : "0:00";
        if (!local.Success || !DateTime.TryParseExact($"{local.Groups["day"].Value} {clock}", ["yyyy-M-d H:m", "yyyy-M-d H:m:s"], CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime at))
        {
            throw new StatementRefusedException(Refusals.MomentNotRead(text));
        }
        if (zone.IsInvalidTime(at))
        {
            throw new StatementRefusedException(Refusals.MomentSkipped(text, zone.Id));
        }
        if (zone.IsAmbiguousTime(at))
        {
            throw new StatementRefusedException(Refusals.MomentTwice(text, zone.Id, [.. zone.GetAmbiguousTimeOffsets(at).OrderDescending().Select(Offset)]));
        }
        return at.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + local.Groups["part"].Value + Offset(zone.GetUtcOffset(at));
    }

    private static string Offset(TimeSpan offset) => (offset < TimeSpan.Zero ? "-" : "+") + offset.ToString(@"hh\:mm", CultureInfo.InvariantCulture);

    /// <summary>A type's name without its length or precision: numeric(10, 2), timestamp(3) with time zone.</summary>
    private static string Plain(string type) => type.Contains('(', StringComparison.Ordinal) ? Sized().Replace(type, string.Empty) : type;

    /// <summary>A number's digits all kept, or null where no .NET number keeps them (NaN, infinity, past 28 digits).</summary>
    private static object? Exact(string text) =>
        decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal number)
            && number.ToString(CultureInfo.InvariantCulture) == text ? number
        : BigInteger.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out BigInteger whole) ? whole : null;

    private static DateTime? Stamp(string text) =>
        DateTime.TryParseExact(text, "yyyy-MM-dd HH:mm:ss.FFFFFF", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime at) ? at : null;

    /// <summary>A moment written with its offset (+00, -03:30, +01:34:52), in UTC; null past the years .NET holds.</summary>
    private static DateTime? Instant(string text)
    {
        int sign = text.LastIndexOfAny(['+', '-']);
        if (sign < 19 || Stamp(text[..sign]) is not { } local)
        {
            return null;
        }
        string[] parts = text[(sign + 1)..].Split(':');
        int seconds = 0;
        for (int i = 0; i < 3; i++)
        {
            int part = 0;
            if (i < parts.Length && !int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out part))
            {
                return null;
            }
            seconds = seconds * 60 + part;
        }
        long ticks = local.Ticks - (text[sign] == '-' ? -1 : 1) * seconds * TimeSpan.TicksPerSecond;
        return ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks ? null : new DateTime(ticks, DateTimeKind.Utc);
    }

    /// <summary>Bytes in either form the server writes them: \x and hex, or escaped (bytea_output's older one).</summary>
    private static byte[]? Bytes(string text)
    {
        if (text.StartsWith("\\x", StringComparison.Ordinal))
        {
            return Convert.FromHexString(text.AsSpan(2));
        }
        List<byte> bytes = new(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '\\')
            {
                bytes.Add((byte)text[i]);
            }
            else if (i + 1 < text.Length && text[i + 1] == '\\')
            {
                bytes.Add((byte)'\\');
                i++;
            }
            else if (i + 3 < text.Length && text.AsSpan(i + 1, 3).IndexOfAnyExceptInRange('0', '7') < 0)
            {
                bytes.Add((byte)((text[i + 1] - '0') * 64 + (text[i + 2] - '0') * 8 + text[i + 3] - '0'));
                i += 3;
            }
            else
            {
                return null;
            }
        }
        return [.. bytes];
    }

    /// <summary>An array's items, arrays in it as arrays, each read as <paramref name="type"/>; null where the text isn't
    /// written as most are (a box's array parts its items by semicolons).</summary>
    private static object?[]? Items(string text, string type)
    {
        // An array whose first place is no 1 says so before it: [0:2]={1,2,3}.
        int at = text.StartsWith('[') ? text.IndexOf('=', StringComparison.Ordinal) + 1 : 0;
        if (type == "box" || at >= text.Length || text[at] != '{')
        {
            return null;
        }
        at++;
        Stack<List<object?>> open = new([[]]);
        while (at < text.Length)
        {
            char next = text[at];
            if (next == '{')
            {
                open.Push([]);
                at++;
            }
            else if (next == '}')
            {
                List<object?> closed = open.Pop();
                at++;
                if (open.Count == 0)
                {
                    return at == text.Length ? [.. closed] : null;
                }
                open.Peek().Add(closed.ToArray());
            }
            else if (next == ',')
            {
                at++;
            }
            else
            {
                bool quoted = next == '"';
                StringBuilder item = new();
                for (at += quoted ? 1 : 0; at < text.Length && (quoted ? text[at] != '"' : text[at] is not (',' or '}')); at++)
                {
                    if (text[at] == '\\' && at + 1 < text.Length)
                    {
                        at++;
                    }
                    item.Append(text[at]);
                }
                at += quoted ? 1 : 0;
                open.Peek().Add(!quoted && item.ToString() == "NULL" ? null : Read(type, item.ToString()));
            }
        }
        return null;
    }

    [GeneratedRegex(@"\s*\([^)]*\)")]
    private static partial Regex Sized();

    /// <summary>Money as most servers write it; another's (12,50 €) stays in its own words.</summary>
    [GeneratedRegex(@"^(-?)\$(\d{1,3}(?:,\d{3})*\.\d{2})$", RegexOptions.CultureInvariant)]
    private static partial Regex Dollars();

    /// <summary>A date and time, then an offset, UTC or a zone's name.</summary>
    [GeneratedRegex(@"^\d{4,6}-\d{1,2}-\d{1,2}(?:[ T]\s*\d{1,2}:\d{1,2}(?::\d{1,2}(?:\.\d+)?)?)\s*(?:[+-]\d{1,2}(?::?\d{2}(?::?\d{2})?)?|Z|UTC|GMT|[A-Za-z_]+/[A-Za-z_/+\-0-9]+)(?:\s+BC)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Zoned();

    /// <summary>A date, or a date and time, of no zone.</summary>
    [GeneratedRegex(@"^(?<day>\d{4}-\d{1,2}-\d{1,2})(?:[ T]\s*(?<clock>\d{1,2}:\d{1,2}(?::\d{1,2})?)(?<part>(?<=:\d{1,2}:\d{1,2})\.\d{1,9})?)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Local();
}

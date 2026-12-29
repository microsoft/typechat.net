// Copyright (c) Microsoft. All rights reserved.

using System.Globalization;

namespace Microsoft.TypeChat;

internal static class RetryAfter
{
    internal static long GetDelayMs(HttpResponseHeaders headers, int pauseMs, int maxRetries, DateTimeOffset utcNow)
    {
        if (pauseMs <= 0 || maxRetries <= 0)
        {
            return 0;
        }
#if NET8_0_OR_GREATER
        // The typed header parser also accepts email dates and can change the two-digit year.
        if (!headers.NonValidated.TryGetValues("Retry-After", out var values) || values.Count != 1)
        {
            return pauseMs;
        }
        string value = values.ToString();
#else
        if (!headers.TryGetValues("Retry-After", out var values))
        {
            return pauseMs;
        }
        string value = string.Join(",", values);
#endif
        value = value.Trim(' ', '\t');
        long cap = (long)pauseMs * maxRetries;
        if (value.Length > 0 && value.All(c => c is >= '0' and <= '9'))
        {
            return long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long seconds) &&
                seconds <= cap / 1000 ? seconds * 1000 : cap;
        }
        if (!TryParseDate(value, utcNow, out DateTimeOffset date))
        {
            return pauseMs;
        }
        return Math.Min(cap, Math.Max(0, (long)Math.Ceiling((date - utcNow).TotalMilliseconds)));
    }

    private static bool TryParseDate(string text, DateTimeOffset now, out DateTimeOffset date)
    {
        date = default;
        if (text.Length is < 24 or > 33)
        {
            return false;
        }

        bool leap = text.Contains("23:59:60");
        if (leap)
        {
            text = text.Replace("23:59:60", "23:59:59");
        }
        if (text.Length == 24)
        {
            // asctime pads single-digit days with a space instead of a zero.
            string format = text[8] == ' ' ? "ddd MMM  d HH:mm:ss yyyy" : "ddd MMM dd HH:mm:ss yyyy";
            if (!TryParseExact(text, format, out date))
            {
                return false;
            }
        }
        else if (text.Length == 29)
        {
            if (!TryParseExact(text, "r", out date))
            {
                return false;
            }
        }
        else if (!TryParseRfc850(text, now, out date))
        {
            return false;
        }

        if (leap)
        {
            if (!HasLeapSecond(date))
            {
                return false;
            }
            date = date.AddSeconds(1);
        }
        return true;
    }

    private static bool TryParseExact(string text, string format, out DateTimeOffset date)
    {
        return DateTimeOffset.TryParseExact(text, format, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out date) &&
            date.Year >= 1900 && date.ToString(format, CultureInfo.InvariantCulture) == text;
    }

    private static bool TryParseRfc850(string text, DateTimeOffset now, out DateTimeOffset date)
    {
        date = default;
        int yearIndex = text.Length - "yy HH:mm:ss GMT".Length;
        if (!int.TryParse(text.Substring(yearIndex, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int year))
        {
            return false;
        }
        // RFC 9110: resolve the century within 50 years. At the boundary the weekday
        // can distinguish the centuries. Compare fields so February 29 is not rounded.
        int cutoff = now.Year + 50;
        year += (cutoff - year) / 100 * 100;
        bool TryYear(int candidate, out DateTimeOffset result) =>
            TryParseExact(text.Insert(yearIndex, (candidate / 100).ToString("D2", CultureInfo.InvariantCulture)),
                "dddd, dd-MMM-yyyy HH:mm:ss 'GMT'", out result);

        if (TryYear(year, out date) && (year < cutoff ||
            (date.Month, date.Day, date.TimeOfDay).CompareTo((now.Month, now.Day, now.TimeOfDay)) <= 0))
        {
            return true;
        }
        return year == cutoff && TryYear(year - 100, out date);
    }

    // UTC positive leap seconds: https://www.nist.gov/pml/time-and-frequency-division/time-realization/leap-seconds
    private static bool HasLeapSecond(DateTimeOffset date) => (date.Month, date.Day) switch
    {
        (6, 30) => date.Year is 1972 or 1981 or 1982 or 1983 or 1985 or 1992 or 1993 or 1994 or 1997 or 2012 or 2015,
        (12, 31) => date.Year is 1972 or 1973 or 1974 or 1975 or 1976 or 1977 or 1978 or 1979 or 1987 or 1989 or
            1990 or 1995 or 1998 or 2005 or 2008 or 2016,
        _ => false
    };
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Nova.Core
{
    /// <summary>Small, culture-independent helpers for common text operations.</summary>
    public static class TextUtil
    {
        /// <summary>
        /// Splits on an exact, non-empty separator and retains empty fields, including
        /// fields created by adjacent separators or separators at either end.
        /// </summary>
        public static string[] Split(string value, string separator)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            if (string.IsNullOrEmpty(separator)) throw new ArgumentException("Separator must not be empty.", nameof(separator));

            var fields = new List<string>();
            var start = 0;
            var match = value.IndexOf(separator, start, StringComparison.Ordinal);
            while (match >= 0)
            {
                fields.Add(value.Substring(start, match - start));
                start = match + separator.Length;
                match = value.IndexOf(separator, start, StringComparison.Ordinal);
            }

            fields.Add(value.Substring(start));
            return fields.ToArray();
        }

        /// <summary>
        /// Replaces numbered placeholders such as {0} and {1}. Unknown placeholders
        /// remain unchanged, and replacement values are formatted invariantly.
        /// </summary>
        public static string FormatIndexed(string format, params object[] values)
        {
            if (format == null) throw new ArgumentNullException(nameof(format));
            if (values == null || values.Length == 0 || format.IndexOf('{') < 0)
                return format;

            var result = new StringBuilder(format.Length);
            for (var index = 0; index < format.Length;)
            {
                if (format[index] != '{')
                {
                    result.Append(format[index++]);
                    continue;
                }

                var close = format.IndexOf('}', index + 1);
                if (close < 0 || !TryReadPlaceholder(format, index + 1, close, out var argumentIndex))
                {
                    result.Append(format[index++]);
                    continue;
                }

                if (argumentIndex < values.Length)
                    result.Append(ToInvariantString(values[argumentIndex]));
                else
                    result.Append(format, index, close - index + 1);

                index = close + 1;
            }

            return result.ToString();
        }

        private static bool TryReadPlaceholder(string format, int start, int end, out int argumentIndex)
        {
            argumentIndex = 0;
            if (start >= end) return false;
            for (var i = start; i < end; i++)
            {
                var digit = format[i] - '0';
                if (digit < 0 || digit > 9 || argumentIndex > (int.MaxValue - digit) / 10)
                    return false;
                argumentIndex = argumentIndex * 10 + digit;
            }

            return true;
        }

        private static string ToInvariantString(object value)
        {
            if (value == null) return string.Empty;
            return value is IFormattable formattable
                ? formattable.ToString(null, CultureInfo.InvariantCulture)
                : value.ToString();
        }
    }
}

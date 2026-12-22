using System;

namespace Nova.Core
{
    /// <summary>Small numeric conversion helpers with explicit rounding and range behavior.</summary>
    public static class NumericUtil
    {
        /// <summary>
        /// Truncates toward zero and converts to Int32. A missing nullable value maps to zero.
        /// NaN, infinities, and values outside the Int32 range throw <see cref="ArgumentOutOfRangeException"/>.
        /// </summary>
        public static int TruncateToInt32(double? value)
        {
            if (!value.HasValue) return 0;

            var number = value.Value;
            if (double.IsNaN(number) || double.IsInfinity(number))
                throw new ArgumentOutOfRangeException(nameof(value), "Value must be finite.");

            var truncated = Math.Truncate(number);
            if (truncated < int.MinValue || truncated > int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(value), "Value is outside the Int32 range.");

            return (int)truncated;
        }
    }
}

using System;
using System.Globalization;

namespace Nova.Core.Timing
{
    /// <summary>
    /// Pure helpers for Unix-second day boundaries, countdown display, and fixed-offset config times.
    /// </summary>
    public static class TimeUtil
    {
        public const long SecondsPerDay = 86400L;
        private const long SecondsPerHour = 3600L;
        private const long SecondsPerMinute = 60L;
        private const long TicksPerSecond = TimeSpan.TicksPerSecond;
        private const long UnixEpochTicks = 621355968000000000L;

        /// <summary>
        /// Returns the UTC Unix second at the start of the local calendar day containing the timestamp.
        /// The offset is fixed and expressed as a difference from UTC, such as UTC+08:00.
        /// </summary>
        public static long GetDayStartUnixSeconds(long unixSeconds, TimeSpan utcOffset)
        {
            ValidateOffset(utcOffset);
            var remainder = FloorMod(unixSeconds, SecondsPerDay);
            var shiftedRemainder = remainder + (utcOffset.Ticks / TicksPerSecond);
            var localDayRemainder = FloorMod(shiftedRemainder, SecondsPerDay);
            return checked(unixSeconds - localDayRemainder);
        }

        /// <summary>Returns whether two Unix timestamps fall on the same fixed-offset calendar day.</summary>
        public static bool IsSameDay(long firstUnixSeconds, long secondUnixSeconds, TimeSpan utcOffset)
        {
            return GetLocalDayIndex(firstUnixSeconds, utcOffset) == GetLocalDayIndex(secondUnixSeconds, utcOffset);
        }

        /// <summary>
        /// Returns the signed calendar-day difference, second timestamp day minus first timestamp day.
        /// Times on the same local calendar date return zero.
        /// </summary>
        public static long GetDayDifference(long firstUnixSeconds, long secondUnixSeconds, TimeSpan utcOffset)
        {
            return GetLocalDayIndex(secondUnixSeconds, utcOffset) - GetLocalDayIndex(firstUnixSeconds, utcOffset);
        }

        /// <summary>
        /// Formats a whole-second countdown as HH:MM:SS. Hours can exceed 23, and non-positive values display zero.
        /// </summary>
        public static string FormatCountdown(long remainingSeconds)
        {
            if (remainingSeconds <= 0)
                return "00:00:00";

            var hours = remainingSeconds / SecondsPerHour;
            var minutes = remainingSeconds / SecondsPerMinute % 60;
            var seconds = remainingSeconds % 60;
            return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}:{2:00}", hours, minutes, seconds);
        }

        /// <summary>
        /// Parses Y-M-D-H:M or Y-M-D-H:M:S as a wall-clock time at an explicit fixed UTC offset.
        /// Returns false for malformed fields, invalid calendar dates, invalid offsets, or out-of-range results.
        /// </summary>
        public static bool TryParseConfigTimestamp(string value, TimeSpan utcOffset, out long unixSeconds)
        {
            unixSeconds = 0;
            if (string.IsNullOrEmpty(value) || !IsValidOffset(utcOffset))
                return false;

            var dateAndTime = value.Split('-');
            if (dateAndTime.Length != 4)
                return false;

            var clock = dateAndTime[3].Split(':');
            if (clock.Length != 2 && clock.Length != 3)
                return false;

            if (!TryParseComponent(dateAndTime[0], out var year) ||
                !TryParseComponent(dateAndTime[1], out var month) ||
                !TryParseComponent(dateAndTime[2], out var day) ||
                !TryParseComponent(clock[0], out var hour) ||
                !TryParseComponent(clock[1], out var minute))
                return false;

            var second = 0;
            if (clock.Length == 3 && !TryParseComponent(clock[2], out second))
                return false;

            try
            {
                var localDateTime = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Unspecified);
                var utcDateTime = new DateTimeOffset(localDateTime, utcOffset).UtcDateTime;
                unixSeconds = (utcDateTime.Ticks - UnixEpochTicks) / TicksPerSecond;
                return true;
            }
            catch (ArgumentException)
            {
                return false;
            }
            catch (OverflowException)
            {
                return false;
            }
        }

        private static long GetLocalDayIndex(long unixSeconds, TimeSpan utcOffset)
        {
            ValidateOffset(utcOffset);

            var utcDay = FloorDivide(unixSeconds, SecondsPerDay);
            var utcRemainder = FloorMod(unixSeconds, SecondsPerDay);
            var shiftedRemainder = utcRemainder + utcOffset.Ticks / TicksPerSecond;
            return utcDay + FloorDivide(shiftedRemainder, SecondsPerDay);
        }

        private static long FloorDivide(long value, long divisor)
        {
            var quotient = value / divisor;
            var remainder = value % divisor;
            return remainder < 0 ? quotient - 1 : quotient;
        }

        private static long FloorMod(long value, long divisor)
        {
            var remainder = value % divisor;
            return remainder < 0 ? remainder + divisor : remainder;
        }

        private static bool TryParseComponent(string value, out int result)
        {
            return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out result);
        }

        private static void ValidateOffset(TimeSpan utcOffset)
        {
            if (!IsValidOffset(utcOffset))
                throw new ArgumentOutOfRangeException(nameof(utcOffset), "UTC offset must be within +/-14 hours and aligned to a whole minute.");
        }

        private static bool IsValidOffset(TimeSpan utcOffset)
        {
            return utcOffset.Ticks >= -TimeSpan.FromHours(14).Ticks &&
                   utcOffset.Ticks <= TimeSpan.FromHours(14).Ticks &&
                   utcOffset.Ticks % TimeSpan.TicksPerMinute == 0;
        }
    }
}


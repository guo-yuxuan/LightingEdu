using System;
using System.Globalization;

namespace RuntimeData
{
    /// <summary>
    /// Central clock for timestamps persisted in Runtime Session folders and JSON.
    /// Elapsed-time calculations should still use UTC; this class only converts
    /// recorded/displayed timestamps to the project's required UTC+8 offset.
    /// </summary>
    public static class RuntimeJsonClock
    {
        public const string TimeZoneLabel = "UTC+08:00";
        public static readonly TimeSpan Offset = TimeSpan.FromHours(8);

        public static DateTimeOffset Now => DateTimeOffset.UtcNow.ToOffset(Offset);

        public static string NowString()
        {
            return Now.ToString("o", CultureInfo.InvariantCulture);
        }

        public static string FormatUtc(DateTime utcTime)
        {
            if (utcTime.Kind != DateTimeKind.Utc)
                utcTime = utcTime.ToUniversalTime();

            return new DateTimeOffset(utcTime)
                .ToOffset(Offset)
                .ToString("o", CultureInfo.InvariantCulture);
        }

        public static string SessionTimestamp()
        {
            return Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
        }
    }
}

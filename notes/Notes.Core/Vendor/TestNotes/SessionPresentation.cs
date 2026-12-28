using System.Globalization;

namespace TestNotes.D4B.Core;

/// <summary>
/// D4-B FIX2 display-only formatting. All recording instants stay DateTimeOffset
/// and all measured audio durations stay TimeSpan. Never write formatted output
/// back to WAV/JSON, metadata or the document.
/// </summary>
public static class SessionPresentation
{
    /// <summary>Present an instant using the Windows user's local time zone.</summary>
    public static string FormatLocalCreatedAt(DateTimeOffset createdAt) =>
        FormatCreatedAtInZone(createdAt, TimeZoneInfo.Local);

    /// <summary>Injected time zone makes UTC/local conversion verifiable without modifying the host clock.</summary>
    public static string FormatCreatedAtInZone(DateTimeOffset createdAt, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var converted = TimeZoneInfo.ConvertTime(createdAt, zone);
        return converted.ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture);
    }

    /// <summary>Hours are cumulative (no 24h wrap); show exactly three millisecond digits.</summary>
    public static string FormatDuration(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(duration), "Recording duration cannot be negative.");
        long hours = (long)duration.Days * 24 + duration.Hours;
        // Only presentation is truncated to milliseconds; playback/seek retains full precision.
        int milliseconds = (int)((duration.Ticks % TimeSpan.TicksPerSecond) / TimeSpan.TicksPerMillisecond);
        return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}:{2:00}.{3:000}",
            hours, duration.Minutes, duration.Seconds, milliseconds);
    }
}

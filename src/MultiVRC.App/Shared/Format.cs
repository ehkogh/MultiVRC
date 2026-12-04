namespace MultiVRC.App.Shared;

public static class Format
{
    public static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0} MB",
        _ => $"{bytes / 1024.0:0} KB",
    };

    public static string Ago(DateTimeOffset? when)
    {
        if (when is not { } value) return "never";
        var span = DateTimeOffset.UtcNow - value;
        return span.TotalMinutes < 1 ? "just now"
            : span.TotalHours < 1 ? $"{(int)span.TotalMinutes} min ago"
            : span.TotalDays < 2 ? $"{(int)span.TotalHours} h ago"
            : span.TotalDays < 60 ? $"{(int)span.TotalDays} days ago"
            : value.LocalDateTime.ToString("d MMM yyyy");
    }

    /// <summary>Steam's "Last played": Today, Yesterday, then the date.</summary>
    public static string LastPlayed(DateTimeOffset? when)
    {
        if (when is not { } value) return "Never";
        var day = value.LocalDateTime.Date;
        var today = DateTime.Now.Date;
        return day == today ? "Today"
            : day == today.AddDays(-1) ? "Yesterday"
            : day.Year == today.Year ? day.ToString("MMM d") : day.ToString("MMM d, yyyy");
    }

    /// <summary>Steam's "Play time": minutes under an hour, then hours to a tenth.</summary>
    public static string PlayTime(TimeSpan span) =>
        span.TotalHours >= 1 ? $"{span.TotalHours:#,0.0} hours"
        : span.TotalMinutes >= 1 ? $"{(int)span.TotalMinutes} minutes"
        : span > TimeSpan.Zero ? "Under a minute" : "None yet";

    public static string Played(TimeSpan span) =>
        span.TotalHours >= 1 ? $"{(int)span.TotalHours} h {span.Minutes} min" : $"{(int)span.TotalMinutes} min";
}

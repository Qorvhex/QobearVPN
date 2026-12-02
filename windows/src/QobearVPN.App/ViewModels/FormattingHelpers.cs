using System.Globalization;

namespace QobearVPN.App.ViewModels;

public static class FormattingHelpers
{
    public static string FormatRate(long bps)
    {
        if (bps >= 1_048_576L) return string.Format(CultureInfo.InvariantCulture, "{0:0.0} MB/s", bps / 1_048_576.0);
        if (bps >= 1024L) return string.Format(CultureInfo.InvariantCulture, "{0} KB/s", bps / 1024L);
        return $"{bps} B/s";
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes >= 1_073_741_824L) return string.Format(CultureInfo.InvariantCulture, "{0:0.00} GB", bytes / 1_073_741_824.0);
        if (bytes >= 1_048_576L) return string.Format(CultureInfo.InvariantCulture, "{0:0.0} MB", bytes / 1_048_576.0);
        if (bytes >= 1024L) return string.Format(CultureInfo.InvariantCulture, "{0:0} KB", bytes / 1024.0);
        return $"{bytes} B";
    }

    public static string FormatDuration(long totalSec)
    {
        long h = totalSec / 3600;
        long m = (totalSec % 3600) / 60;
        long s = totalSec % 60;
        return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}:{2:00}", h, m, s);
    }
}

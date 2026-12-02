using System.Collections.Concurrent;
using System.Globalization;

namespace QobearVPN.Core.Storage;

public sealed record LogEntry(
    long Id,
    string Timestamp,
    string Tag,
    string Message,
    bool IsError = false
);

public static class ConnectionLogStore
{
    private const int MaxEntries = 350;
    private static long _sequence;
    private static readonly object Gate = new();
    private static readonly List<LogEntry> Buffer = new(MaxEntries);

    public static event Action<IReadOnlyList<LogEntry>>? LogsChanged;

    public static IReadOnlyList<LogEntry> Snapshot()
    {
        lock (Gate)
        {
            return Buffer.ToArray();
        }
    }

    public static void Append(string tag, string message, bool isError = false)
    {
        var cleanMsg = message.Trim();
        if (string.IsNullOrEmpty(cleanMsg)) return;

        var entry = new LogEntry(
            Id: Interlocked.Increment(ref _sequence),
            Timestamp: DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
            Tag: tag,
            Message: cleanMsg,
            IsError: isError);

        LogEntry[] snap;
        lock (Gate)
        {
            Buffer.Add(entry);
            if (Buffer.Count > MaxEntries)
            {
                Buffer.RemoveRange(0, Buffer.Count - MaxEntries);
            }
            snap = Buffer.ToArray();
        }
        LogsChanged?.Invoke(snap);
    }

    public static void Clear()
    {
        lock (Gate)
        {
            Buffer.Clear();
        }
        LogsChanged?.Invoke(Array.Empty<LogEntry>());
    }
}

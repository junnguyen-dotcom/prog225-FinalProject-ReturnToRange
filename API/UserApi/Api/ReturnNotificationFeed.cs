using System.Text.Json;

namespace UserApi.Api;

public sealed class ReturnNotificationFeed
{
    private readonly ReturnHistoryLog _history;
    private readonly string _readFilePath;
    private readonly object _lock = new();
    private readonly HashSet<ReadReceipt> _read = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private sealed record ReadReceipt(string Driver, Guid ReturnId, string Event);

    public sealed record Notification(
        Guid ReturnId, string Event, string RoverId, DateTimeOffset Timestamp,
        string? Outcome, string? Detail, bool IsRead);

    public ReturnNotificationFeed(ReturnHistoryLog history, string readFilePath)
    {
        _history = history;
        _readFilePath = readFilePath;

        // A receipt identifies one driver's started or finished event, not the whole return.
        // Reload receipts so previously read notifications stay read after an API restart.
        if (File.Exists(_readFilePath))
        {
            int lineNumber = 0;
            foreach (string line in File.ReadLines(_readFilePath))
            {
                lineNumber++;
                ReadReceipt? receipt;
                try
                {
                    receipt = JsonSerializer.Deserialize<ReadReceipt>(line, JsonOptions);
                }
                catch (JsonException ex)
                {
                    throw new InvalidDataException($"Invalid notification read receipt at line {lineNumber}.", ex);
                }
                if (receipt is null || string.IsNullOrWhiteSpace(receipt.Driver) ||
                    receipt.ReturnId == Guid.Empty || receipt.Event is not ("started" or "finished"))
                    throw new InvalidDataException($"Invalid notification read receipt at line {lineNumber}.");
                _read.Add(receipt);
            }
        }
    }

    // Extension: each signed-in driver can see only their own return events.
    public IReadOnlyList<Notification> GetForDriver(string driver, bool unreadOnly)
    {
        lock (_lock)
        {
            // Return history is the source of events; the receipt set supplies their read status.
            return _history.GetForDriver(driver)
                .Select(entry => new Notification(entry.ReturnId, entry.Event, entry.RoverId,
                    entry.Timestamp, entry.Outcome, entry.Detail,
                    _read.Contains(new ReadReceipt(driver, entry.ReturnId, entry.Event))))
                .Where(notification => !unreadOnly || !notification.IsRead)
                .ToArray();
        }
    }

    // Extension: persist a receipt only for a notification belonging to this driver.
    public bool MarkRead(string driver, Guid returnId, string eventName)
    {
        lock (_lock)
        {
            if (!_history.GetForDriver(driver).Any(entry =>
                entry.ReturnId == returnId && entry.Event == eventName))
                return false;

            var receipt = new ReadReceipt(driver, returnId, eventName);
            if (_read.Contains(receipt))
                return true;

            // Save before updating memory so a failed write cannot pretend the receipt was stored.
            string? directory = Path.GetDirectoryName(_readFilePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            File.AppendAllText(_readFilePath, JsonSerializer.Serialize(receipt, JsonOptions) + Environment.NewLine);
            _read.Add(receipt);
            return true;
        }
    }
}

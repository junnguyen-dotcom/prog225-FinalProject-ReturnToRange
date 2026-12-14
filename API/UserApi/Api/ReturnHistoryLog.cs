using System.Text.Json;

namespace UserApi.Api
{
    public sealed class ReturnHistoryLog
    {
        private readonly string _filePath;
        private readonly object _writeLock = new();
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        public sealed record HistoryEntry(
            string Event,
            Guid ReturnId,
            string RoverId,
            DateTimeOffset Timestamp,
            string? Driver,
            string? Outcome,
            string? Detail,
            string? Reason = null,
            double? DistanceCm = null);

        // Combine the two saved events into one API-friendly record per return.
        public sealed record ReturnRecord(Guid ReturnId, string RoverId, DateTimeOffset StartedAt,
            DateTimeOffset? FinishedAt, string? Driver, string? Reason, double? DistanceCm,
            string? Outcome, string? Detail);

        public ReturnHistoryLog(string filePath)
        {
            _filePath = filePath;
            RecoverInterruptedReturns();
        }

        // Requirement 7: save the start before moving, so even an interrupted return has a record.
        public void Start(Guid returnId, string roverId, string? driver, string? reason = null)
        {
            Append(new HistoryEntry("started", returnId, roverId, DateTimeOffset.UtcNow, driver, null, null, reason));
        }

        // Requirement 7: link the final outcome to its start using the same return ID.
        public void Finish(Guid returnId, string roverId, string? driver, string outcome, string? detail,
            string? reason = null, double? distanceCm = null)
        {
            Append(new HistoryEntry("finished", returnId, roverId, DateTimeOffset.UtcNow, driver, outcome, detail, reason, distanceCm));
        }

        private void Append(HistoryEntry entry)
        {
            string line = JsonSerializer.Serialize(entry, JsonOptions) + Environment.NewLine;
            // One JSON object per line allows starts and finishes to be appended independently.
            lock (_writeLock)
            {
                string? directory = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);
                File.AppendAllText(_filePath, line);
            }
        }

        private void RecoverInterruptedReturns()
        {
            List<HistoryEntry> entries = ReadEntries();
            // Starts enter this dictionary; their matching finishes remove them.
            var pending = new Dictionary<Guid, HistoryEntry>();
            foreach (HistoryEntry entry in entries)
            {
                if (entry.Event == "started")
                    pending.Add(entry.ReturnId, entry);
                else
                    pending.Remove(entry.ReturnId);
            }

            // Requirement 7: a start with no finish means the previous API process was interrupted.
            foreach (HistoryEntry entry in pending.Values)
                Finish(entry.ReturnId, entry.RoverId, entry.Driver, "interrupted",
                    "API stopped before the return finished.", entry.Reason);
        }

        // Old records have no reason or distance; leave those values unknown rather than inventing them.
        public IReadOnlyList<ReturnRecord> GetAll()
        {
            List<HistoryEntry> entries = ReadEntries();
            Dictionary<Guid, HistoryEntry> finishes = entries
                .Where(entry => entry.Event == "finished")
                .ToDictionary(entry => entry.ReturnId);
            return entries.Where(entry => entry.Event == "started")
                .Select(start =>
                {
                    finishes.TryGetValue(start.ReturnId, out HistoryEntry? finish);
                    return new ReturnRecord(start.ReturnId, start.RoverId, start.Timestamp,
                        finish?.Timestamp, start.Driver, start.Reason ?? finish?.Reason,
                        finish?.DistanceCm, finish?.Outcome, finish?.Detail);
                })
                .Reverse()
                .ToArray();
        }

        // Extension: read a consistent snapshot so the feed never sees a partially written line.
        public IReadOnlyList<HistoryEntry> GetForDriver(string driver)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(driver);
            return ReadEntries()
                .Where(entry => string.Equals(entry.Driver, driver, StringComparison.Ordinal))
                .ToArray();
        }

        private List<HistoryEntry> ReadEntries()
        {
            lock (_writeLock)
            {
                var entries = new List<HistoryEntry>();
                if (!File.Exists(_filePath))
                    return entries;

                var pending = new HashSet<Guid>();
                var seen = new HashSet<Guid>();
                int lineNumber = 0;
                foreach (string line in File.ReadLines(_filePath))
                {
                    lineNumber++;
                    HistoryEntry entry;
                    try
                    {
                        entry = JsonSerializer.Deserialize<HistoryEntry>(line, JsonOptions)
                            ?? throw new InvalidDataException($"Invalid return history at line {lineNumber}.");
                    }
                    catch (JsonException ex)
                    {
                        throw new InvalidDataException($"Invalid return history at line {lineNumber}.", ex);
                    }

                    // Reject duplicate starts and finishes without a preceding start.
                    if (entry.ReturnId == Guid.Empty || string.IsNullOrWhiteSpace(entry.RoverId))
                        throw new InvalidDataException($"Invalid return history at line {lineNumber}.");
                    if (entry.Event == "started" && seen.Add(entry.ReturnId))
                        pending.Add(entry.ReturnId);
                    else if (entry.Event == "finished" && !string.IsNullOrWhiteSpace(entry.Outcome) &&
                             pending.Remove(entry.ReturnId))
                    {
                        // Requirement 7: a finished return must match an earlier start.
                    }
                    else
                        throw new InvalidDataException($"Invalid return history sequence at line {lineNumber}.");

                    entries.Add(entry);
                }
                return entries;
            }
        }
    }
}

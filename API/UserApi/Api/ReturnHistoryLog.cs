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

        private sealed record HistoryEntry(
            string Event,
            Guid ReturnId,
            string RoverId,
            DateTimeOffset Timestamp,
            string? Driver,
            string? Outcome,
            string? Detail);

        public ReturnHistoryLog(string filePath)
        {
            _filePath = filePath;
            RecoverInterruptedReturns();
        }

        // Requirement 7: save the start before moving, so even an interrupted return has a record.
        public void Start(Guid returnId, string roverId, string? driver)
        {
            Append(new HistoryEntry("started", returnId, roverId, DateTimeOffset.UtcNow, driver, null, null));
        }

        // Requirement 7: link the final outcome to its start using the same return ID.
        public void Finish(Guid returnId, string roverId, string? driver, string outcome, string? detail)
        {
            Append(new HistoryEntry("finished", returnId, roverId, DateTimeOffset.UtcNow, driver, outcome, detail));
        }

        private void Append(HistoryEntry entry)
        {
            string line = JsonSerializer.Serialize(entry, JsonOptions) + Environment.NewLine;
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
            if (!File.Exists(_filePath))
                return;

            var pending = new Dictionary<Guid, HistoryEntry>();
            var seen = new HashSet<Guid>();
            int lineNumber = 0;
            foreach (string line in File.ReadLines(_filePath))
            {
                lineNumber++;
                HistoryEntry entry;
                try
                {
                    entry = JsonSerializer.Deserialize<HistoryEntry>(line, JsonOptions)
                        ?? throw new InvalidDataException("A history entry cannot be null.");
                }
                catch (JsonException ex)
                {
                    throw new InvalidDataException($"Invalid return history at line {lineNumber}.", ex);
                }

                if (entry.ReturnId == Guid.Empty || string.IsNullOrWhiteSpace(entry.RoverId))
                    throw new InvalidDataException($"Invalid return history at line {lineNumber}.");
                if (entry.Event == "started" && seen.Add(entry.ReturnId))
                    pending.Add(entry.ReturnId, entry);
                else if (entry.Event == "finished" && !string.IsNullOrWhiteSpace(entry.Outcome) &&
                         pending.Remove(entry.ReturnId))
                {
                    // This return already has its final outcome.
                }
                else
                    throw new InvalidDataException($"Invalid return history sequence at line {lineNumber}.");
            }

            // Requirement 7: a start with no finish means the previous API process was interrupted.
            foreach (HistoryEntry entry in pending.Values)
                Finish(entry.ReturnId, entry.RoverId, entry.Driver, "interrupted", "API stopped before the return finished.");
        }
    }
}

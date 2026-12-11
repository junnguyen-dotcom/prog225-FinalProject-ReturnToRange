using System;
using System.IO;
using System.Text.Json;

namespace UserApi.Api
{
    public sealed class DriveLog
    {
        private readonly string _filePath;
        private readonly object _writeLock = new();

        public DriveLog(string filePath)
        {
            _filePath = filePath;
        }

        // Append exactly one JSON object per line.
        public void Append(
            string action,
            string roverId,
            string userId,
            int? left = null,
            int? right = null)
        {
            var entry = new
            {
                timestamp = DateTimeOffset.UtcNow,
                user = userId,
                rover = roverId,
                action,
                left,
                right
            };

            string line = JsonSerializer.Serialize(entry) + Environment.NewLine;

            // Prevent simultaneous requests from writing over each other.
            lock (_writeLock)
            {
                string? directory = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);

                File.AppendAllText(_filePath, line);
            }
        }
    }
    }

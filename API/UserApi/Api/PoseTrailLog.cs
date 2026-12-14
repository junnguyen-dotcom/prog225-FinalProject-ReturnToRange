using System;
using System.IO;
using System.Text.Json;
using RoverProject;

namespace UserApi.Api
{
    public sealed class PoseTrailLog
    {
        private readonly string _filePath;
        private readonly object _writeLock = new();

        public PoseTrailLog(string filePath) => _filePath = filePath;

        // Persist a record of each pose; this log does not restore the active trail on restart.
        public void Append(string roverId, RoverPose pose, bool isHome = false)
        {
            var entry = new
            {
                timestamp = DateTimeOffset.UtcNow,
                rover = roverId,
                isHome,
                xCm = pose.XCm,
                yCm = pose.YCm,
                headingDegrees = pose.HeadingDegrees
            };
            string line = JsonSerializer.Serialize(entry) + Environment.NewLine;

            // Keep concurrent updates from interleaving their JSON lines.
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

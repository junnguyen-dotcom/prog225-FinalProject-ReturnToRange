using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.Extensions.Configuration;
using RoverProject;
using UserApi.Api;

namespace UserApi
{
    public sealed class RoverManager : IAsyncDisposable
    {
        private readonly Dictionary<string, Rover> _rovers = new(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<string, string> _hosts = new(StringComparer.OrdinalIgnoreCase);

        // Protects ownership changes when multiple API requests arrive together.
        private readonly object _driveLock = new();

        // Stores the current driver's identity and most recent command time per rover.
        private readonly Dictionary<string, DriveOwner> _driveOwners =
            new(StringComparer.OrdinalIgnoreCase);

        // Records who currently controls a rover and when they last sent a drive command.
        private sealed class DriveOwner
        {
            public string UserId { get; init; } = "";
            public DateTime LastCommandUtc { get; set; }
        }
        private readonly DriveLog _driveLog;

        public RoverManager(IConfiguration configuration, DriveLog driveLog)
        {
            _driveLog = driveLog;
            foreach (IConfigurationSection section in
                     configuration.GetSection("Rovers").GetChildren())
            {
                string? id = section["Id"];
                string? host = section["Host"];

                if (string.IsNullOrWhiteSpace(id) ||
                    string.IsNullOrWhiteSpace(host))
                {
                    throw new InvalidOperationException(
                        "Each configured rover must have an Id and Host.");
                }

                if (_rovers.ContainsKey(id))
                {
                    throw new InvalidOperationException(
                        $"Duplicate rover ID: {id}");
                }

                _rovers.Add(id, new Rover());
                _hosts.Add(id, host);
            }

            if (_rovers.Count == 0)
            {
                throw new InvalidOperationException(
                    "No rovers are configured in appsettings.json.");
            }
        }

        public IReadOnlyCollection<string> RoverIds => _rovers.Keys;

        public bool TryGetRover(string id, out Rover? rover)
        {
            return _rovers.TryGetValue(id, out rover);
        }

        // Sends a drive command unless another user still holds the active control window.
        public bool TryDrive(string id, string userId, int left, int right)
        {
            if (!TryGetRover(id, out Rover? rover) || rover is null)
                return false;

            lock (_driveLock)
            {
                DateTime now = DateTime.UtcNow;

                // A different user may take control only after the current driver goes quiet.
                if (_driveOwners.TryGetValue(id, out DriveOwner? owner) &&
                    !string.Equals(owner.UserId, userId, StringComparison.Ordinal) &&
                    now - owner.LastCommandUtc < Rover.DriveTimeout)
                {
                    return false;
                }

                // Log the command, send it to the rover, then record who owns control.
                _driveLog.Append("drive", id, userId, left, right);
                rover.Drive(left, right);

                _driveOwners[id] = new DriveOwner
                {
                    UserId = userId,
                    LastCommandUtc = DateTime.UtcNow
                };

                return true;
            }
        
        }

        // Stop the rover and release its driver lock.
        // The API route controls who is allowed to call this method.
        public bool StopAndRelease(string id, string userId)
        {
            if (!TryGetRover(id, out Rover? rover) || rover is null)
                return false;

            lock (_driveLock)
            {
                rover.Stop();
                _driveOwners.Remove(id);

                // Record who stopped the rover.
                _driveLog.Append("stop", id, userId);

                return true;
            }
        }

        public async Task ConnectAllAsync(CancellationToken cancellationToken = default)
        {
            foreach (KeyValuePair<string, Rover> entry in _rovers)
            {
                await entry.Value.ConnectAsync(_hosts[entry.Key], cancellationToken);
            }
        }

        public async ValueTask DisposeAsync()
        {
            foreach (Rover rover in _rovers.Values)
            {
                await rover.DisposeAsync();
            }
        }
    }

}

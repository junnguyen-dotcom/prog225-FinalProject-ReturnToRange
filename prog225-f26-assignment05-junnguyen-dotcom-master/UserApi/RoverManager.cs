using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.Extensions.Configuration;
using RoverProject;

namespace UserApi
{
    public sealed class RoverManager : IAsyncDisposable
    {
        private readonly Dictionary<string, Rover> _rovers =
            new(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<string, string> _hosts =
            new(StringComparer.OrdinalIgnoreCase);

        public RoverManager(IConfiguration configuration)
        {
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

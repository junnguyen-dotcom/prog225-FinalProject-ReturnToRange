using System;
using System.Collections.Generic;
using System.Security.Cryptography;

namespace UserApi
{
    public sealed class CameraTicketStore
    {
        private readonly TimeSpan _lifetime;

        public CameraTicketStore() : this(TimeSpan.FromSeconds(30)) { }
        public CameraTicketStore(TimeSpan lifetime) => _lifetime = lifetime;
        private readonly object _lock = new();
        private readonly Dictionary<string, TicketInfo> _tickets = new();

        private sealed record TicketInfo(string RoverId, DateTimeOffset ExpiresAt);

        public (string Token, DateTimeOffset ExpiresAt) Issue(string roverId)
        {
            // Use a random, hard-to-guess value instead of an access token in the image URL.
            string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            DateTimeOffset now = DateTimeOffset.UtcNow;
            DateTimeOffset expiresAt = now.Add(_lifetime);

            lock (_lock)
            {
                // Remove expired tickets so the in-memory store doesn't grow indefinitely.
                List<string> expired = new();
                foreach (KeyValuePair<string, TicketInfo> entry in _tickets)
                {
                    if (entry.Value.ExpiresAt <= now)
                        expired.Add(entry.Key);
                }

                foreach (string oldToken in expired)
                    _tickets.Remove(oldToken);

                _tickets[token] = new TicketInfo(roverId, expiresAt);
            }

            return (token, expiresAt);
        }

        public bool IsValid(string token, string roverId)
        {
            lock (_lock)
            {
                if (!_tickets.TryGetValue(token, out TicketInfo? info))
                    return false;

                if (info.ExpiresAt <= DateTimeOffset.UtcNow)
                {
                    _tickets.Remove(token);
                    return false;
                }

                // A ticket issued for one rover cannot open another rover's stream.
                return string.Equals(info.RoverId, roverId, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    }

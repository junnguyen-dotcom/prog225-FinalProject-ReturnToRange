using System;
using System.Collections.Generic;
using System.Text;
using System.Collections.Generic;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace RoverApp.Services
{
    public sealed class RoverApiClient
    {
        private readonly HttpClient _http;
        private string? _accessToken;

        public RoverApiClient(HttpClient http)
        {
            _http = http;
        }

        // Log in through UserApi and keep its access token for later requests.
        public async Task LoginAsync(
            string username,
            string password,
            CancellationToken cancellationToken = default)
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "password",
                ["client_id"] = "classes-gui",
                ["username"] = username,
                ["password"] = password,
                ["scope"] = "profile rover.read rover.drive"
            });

            using HttpResponseMessage response =
                await _http.PostAsync("oauth/token", form, cancellationToken);

            response.EnsureSuccessStatusCode();

            using JsonDocument tokenJson =
                await response.Content.ReadFromJsonAsync<JsonDocument>(
                    cancellationToken: cancellationToken)
                ?? throw new InvalidOperationException("The login response was empty.");

            if (!tokenJson.RootElement.TryGetProperty("access_token", out JsonElement token) ||
                string.IsNullOrWhiteSpace(token.GetString()))
            {
                throw new InvalidOperationException("The login response did not contain an access token.");
            }

            _accessToken = token.GetString();
        }

        // Send motor values through the protected UserApi drive endpoint.
        public async Task DriveAsync(
            string roverId,
            int left,
            int right,
            CancellationToken cancellationToken = default)
        {
            using HttpRequestMessage request = CreateAuthorizedRequest(
                HttpMethod.Post,
                $"api/rovers/{Uri.EscapeDataString(roverId)}/drive");

            request.Content = JsonContent.Create(new { left, right });

            using HttpResponseMessage response =
                await _http.SendAsync(request, cancellationToken);

            if (response.StatusCode == HttpStatusCode.Conflict)
                throw new InvalidOperationException("Another user currently controls this rover.");

            response.EnsureSuccessStatusCode();
        }

        // Stop through UserApi; this endpoint uses the rover.read permission.
        public async Task StopAsync(
            string roverId,
            CancellationToken cancellationToken = default)
        {
            using HttpRequestMessage request = CreateAuthorizedRequest(
                HttpMethod.Post,
                $"api/rovers/{Uri.EscapeDataString(roverId)}/stop");

            using HttpResponseMessage response =
                await _http.SendAsync(request, cancellationToken);

            response.EnsureSuccessStatusCode();
        }

        // Add the saved access token to an API request.
        private HttpRequestMessage CreateAuthorizedRequest(HttpMethod method, string path)
        {
            if (string.IsNullOrWhiteSpace(_accessToken))
                throw new InvalidOperationException("Log in before sending rover commands.");

            var request = new HttpRequestMessage(method, path);
            request.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", _accessToken);

            return request;
        }
    }
    }

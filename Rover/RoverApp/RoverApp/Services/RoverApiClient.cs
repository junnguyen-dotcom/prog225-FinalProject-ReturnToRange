using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace RoverApp.Services
{
    // Matches the JSON returned by GET /api/rovers/{id}/status.
    public sealed record RoverStatus(
        string Id,
        bool IsConnected,
        string? Host,
        int FramesReceived,
        int BadFrames);

    public sealed class RoverApiClient
    {
        private readonly HttpClient _http;
        private string? _accessToken;

        public RoverApiClient(HttpClient http)
        {
            _http = http;
        }

        // Log in through UserApi and keep its access token for later requests.
        //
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

            using JsonDocument body =
                await response.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: cancellationToken)
                ?? throw new InvalidOperationException("The login response was empty.");

            if (!body.RootElement.TryGetProperty("access_token", out JsonElement token) ||
                string.IsNullOrWhiteSpace(token.GetString()))
            {
                throw new InvalidOperationException("The login response did not contain an access token.");
            }

            _accessToken = token.GetString();
        }

        //Friday 12/11 
        // Forget the token when the user logs out of the MAUI app.
        public void Logout() => _accessToken = null;

        // Get configured rover IDs so the UI can let the user choose a rover.
        public async Task<string[]> GetRoverIdsAsync(CancellationToken cancellationToken = default)
        {
            using HttpRequestMessage request = CreateAuthorizedRequest(
                HttpMethod.Get, "api/rovers");

            using HttpResponseMessage response = await _http.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();

            return await response.Content.ReadFromJsonAsync<string[]>(cancellationToken: cancellationToken)
                ?? Array.Empty<string>();
        }

        // Get the current connection and frame counters for a rover.
        public async Task<RoverStatus> GetStatusAsync(string roverId, CancellationToken cancellationToken = default)
        {
            using HttpRequestMessage request = CreateAuthorizedRequest(
                HttpMethod.Get, $"api/rovers/{Uri.EscapeDataString(roverId)}/status");

            using HttpResponseMessage response = await _http.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();

            return await response.Content.ReadFromJsonAsync<RoverStatus>(cancellationToken: cancellationToken)
                ?? throw new InvalidOperationException("The status response was empty.");
        }

        // Return the sensor response as JSON for the UI to display.
        public async Task<string> GetTelemetryJsonAsync(string roverId, CancellationToken cancellationToken = default)
        {
            using HttpRequestMessage request = CreateAuthorizedRequest(
                HttpMethod.Get, $"api/rovers/{Uri.EscapeDataString(roverId)}/telemetry");

            using HttpResponseMessage response = await _http.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();

            return await response.Content.ReadAsStringAsync(cancellationToken: cancellationToken);
        }


        // Send motor values through the protected UserApi drive endpoint.
        public async Task DriveAsync(
            string roverId,
            int left,
            int right,
            CancellationToken cancellationToken = default
            )
        {
            using HttpRequestMessage request = CreateAuthorizedRequest(
                HttpMethod.Post, $"api/rovers/{Uri.EscapeDataString(roverId)}/drive");

            request.Content = JsonContent.Create(new { left, right });

            using HttpResponseMessage response =
                await _http.SendAsync(request, cancellationToken);

            if (response.StatusCode == HttpStatusCode.Conflict)
                throw new InvalidOperationException("Another user currently controls this rover.");

            response.EnsureSuccessStatusCode();
        }

        // Stop through UserApi; this endpoint uses the rover.read permission.
        public async Task StopAsync(string roverId, CancellationToken cancellationToken = default)
        {
            using HttpRequestMessage request = CreateAuthorizedRequest(
                HttpMethod.Post, $"api/rovers/{Uri.EscapeDataString(roverId)}/stop");

            using HttpResponseMessage response = await _http.SendAsync(request, cancellationToken);

            response.EnsureSuccessStatusCode();
        }

        // Ask the API for a temporary ticket that an image URL can use without a bearer header.
        public async Task<string> GetCameraStreamUrlAsync(string roverId, CancellationToken cancellationToken = default)
        {
            using HttpRequestMessage request = CreateAuthorizedRequest(
                HttpMethod.Post, $"api/rovers/{Uri.EscapeDataString(roverId)}/camera-ticket");

            using HttpResponseMessage response = await _http.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();

            using JsonDocument body =
                await response.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: cancellationToken)
                ?? throw new InvalidOperationException("The camera-ticket response was empty.");

            string? path = body.RootElement.GetProperty("streamUrl").GetString();
            if (string.IsNullOrWhiteSpace(path))
                throw new InvalidOperationException("The camera-ticket response had no stream URL.");

            // The API returns a relative URL; combine it with the API's base address.
            return new Uri(_http.BaseAddress!, path).AbsoluteUri;
        }

        // Attach the saved bearer token to a protected API request
        private HttpRequestMessage CreateAuthorizedRequest(HttpMethod method, string path)
        {
            if (string.IsNullOrWhiteSpace(_accessToken))
                throw new InvalidOperationException("Log in before sending rover commands.");

            var request = new HttpRequestMessage(method, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);

            return request;
        }
    }
    }

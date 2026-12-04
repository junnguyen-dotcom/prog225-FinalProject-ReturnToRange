using System;
using System.Collections.Generic;
using System.Text;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using System.Security.Cryptography.X509Certificates;

namespace ClassesGUI.Services
{
    //Talks to /oauth/token and /oauth/revoke, and remembers the tokens.
    //Everything else in the app just calls GetAccessTokenAsync();
    public class AuthService
    {
        private const string ClientId = "classes-gui";
        private readonly HttpClient http;

        private string? accessToken;
        private string? refreshToken;
        private DateTime accessTokenExpiresUtc;
        public AuthService(HttpClient http)
        {
            this.http = http;
        }

        public bool HasTokens => refreshToken != null;

        //Shape of a successful /oauth/token answer
        private record TokenResponse(
            [property: JsonPropertyName("access_token")] string AccessToken,
            [property: JsonPropertyName("refresh_token")] string? RefreshToken,
            [property: JsonPropertyName("expires_in")] int ExpiresIn,
            [property: JsonPropertyName("scope")] string Scope);

        //Shape of an OAuth error answer
        private record ErrorResponse(
            [property: JsonPropertyName("error")] string Error,
            [property: JsonPropertyName("error_description")] string? Description
            );

        //Returns null on success, or an error message
        public async Task<string?> LoginAsync(string username, string password)
        {
            var form = new Dictionary<string, string>
            {
                ["grant_type"] = "password",
                ["client_id"] = ClientId,
                ["username"] = username,
                ["password"] = password,
                ["scope"] = "profile users.admin" //server drops users.admin if we're not admin
            };
            return await RequestTokensAsync(form);
        }
        public async Task LogoutAsync()
        {
            if(refreshToken != null)
            {
                var form = new Dictionary<string, string> { ["client_id"] = ClientId, ["token"] = refreshToken };
                try { await http.PostAsync("oauth/revoke", new FormUrlEncodedContent(form)); }
                catch (HttpRequestException)
                {
                    /* server down? we forget the tokens anyway */
                }
            }
            accessToken = refreshToken = null;
        }

        // Hands out a valid access token, quietly refreshing it if it's about to expire
        public async Task<string?> GetAccessTokenAsync()
        {
            if(accessToken != null && DateTime.UtcNow < accessTokenExpiresUtc.AddSeconds(-30))
            {
                return accessToken;
            }

            if(refreshToken == null)
            {
                return null;
            }

            var form = new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["client_id"] = ClientId,
                ["refresh_token"] = refreshToken
            };

            string? error = await RequestTokensAsync(form);
            return error == null ? accessToken : null;
        }

        private async Task<string?> RequestTokensAsync(Dictionary<string, string> form)
        {
            HttpResponseMessage resp;
            try
            {
                //OAuth wants form fields, so FormUrlEncodedContent - NOT JSON
                resp = await http.PostAsync("oauth/token", new FormUrlEncodedContent(form));
            }
            catch (HttpRequestException ex)
            {
                return "Can't reach the server: " + ex.Message;
            }

            if (!resp.IsSuccessStatusCode)
            {
                accessToken = refreshToken = null;
                ErrorResponse? err = await resp.Content.ReadFromJsonAsync<ErrorResponse>();
                return err?.Description ?? "Login failed";
            }

            TokenResponse tokens = (await resp.Content.ReadFromJsonAsync<TokenResponse>())!;
            accessToken = tokens.AccessToken;
            refreshToken = tokens.RefreshToken;
            accessTokenExpiresUtc = DateTime.UtcNow.AddSeconds(tokens.ExpiresIn);
            return null;
        }
    }
    
}

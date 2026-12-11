using System.Text;
using UserProject;

namespace UserApi.OAuth
{
    //The OAuth 2.0 "Authorization Server" part of our API.
    // POST/oauth/token .- trade credentials for tokens (RFC 6748)
    // POST/oath/revoke - throw away a refresh token (logout) (RFC 7009)
    public static class TokenEndpoints
    {
       public static void MapOAuthEndpoints(this WebApplication app)
       {
            app.MapPost("/oauth/token", HandleToken).DisableAntiforgery();
            app.MapPost("/oauth/revoke", HandleRevoke).DisableAntiforgery();
       }

       private static async Task<IResult> HandleToken(
           HttpRequest request, 
           ClientStore clients, 
           RefreshTokenStore refreshTokens, 
           JwtTokenService jwt, 
           UserManagement users)
       {
            if (!request.HasFormContentType)
            {
                return Error("invalid_request", "Use Content-Type: application/x-www-form-urlencoded");
            }

            IFormCollection form = await request.ReadFormAsync();
            string grantType = form["grant_type"].ToString();

            //----Step 1: Which APP is asking ? -----
            (string? clientId, string? clientSecret) = ReadClientCredentials(request, form);
            OAuthClient? client = await clients.FindAsync(clientId);
            if(client == null || !ClientStore.CheckSecret(client, clientSecret))
            {
                return Error("invalid_client", "Unknown client or bad client secret", 401);

            }

            if (!client.AllowedGrantTypes.Contains(grantType))
            {
                return Error("unauthorized_client", $"Client may not use grant_type '{grantType}'");
            }

            // ----Step 2: What kind of request is it ? ---- 
            switch (grantType)
            {
                case "password":
                    {
                        //A USER typed their username + password into OUR OWN app
                        User? user = users.LoginUser(form["username"].ToString(), form["password"].ToString());
                        if(user == null)
                        {
                            return Error("invalid_grant", "Invalid username or password");
                        }

                        string? scope = DecideScope(form["scope"].ToString(), client, user);
                        if(scope == null)
                        {
                            return Error("invalid_scope", "Requested scope is not allowed for this client");
                        }
                        return await IssueTokens(user.Username, user.Role, client, scope, refreshTokens, jwt);
                    }

                case "refresh_token":
                    {
                        //The app's access token expiredl trade the refresh token for a new pair
                        RefreshTokenRecord? rec = await refreshTokens.RedeemAsync(form["refresh_token"].ToString(), client.ClientId);
                        if (rec == null)
                        {
                            return Error("invalid_grant", "Refresh token is invalid, expired or already used");
                        }


                        //Reload the userL they may have been deleted or demoted since last time
                        User? user = users.GetUser(rec.Username);
                        if(user == null)
                        {
                            return Error("invalid_grant", "User no longer exists");
                        }

                        string scope = DecideScope(rec.Scope, client, user) ?? "";
                        return await IssueTokens(user.Username, user.Role, client, scope, refreshTokens, jwt);
                    }

                case "client_credentials":
                    {
                        //No user at all: a PROGRAM is acting as itself. Must be a confidential client.
                        if(client.ClientSecretHash == null)
                        {
                            return Error("unauthorized_client", "Public clients cannot use client_credentials");
                        }

                        string? scope = DecideScope(form["scope"].ToString(), client, null);

                        if(scope == null)
                        {
                            return Error("invalid_scope", "Requested scope is not allowed for this client");
                        }

                        string access = jwt.CreateAccessToken(client.ClientId, client.ClientId, scope, role: null);
                        //No refresh tokenL the robot can just ask again with its secret
                        return TokenResponse(access, null, scope, jwt.AccessTokenSeconds);
                    }

                default:
                    return Error("unsupported_grant_type", $"grant_type '{grantType}' is not supported");
            }
       }

        private static async Task<IResult> IssueTokens (
            string username, 
            string role, 
            OAuthClient client, 
            string scope, 
            RefreshTokenStore refreshTokens, 
            JwtTokenService jwt)
        {
            string access = jwt.CreateAccessToken(username, client.ClientId, scope, role);
            string refresh = await refreshTokens.IssueAsync(username, client.ClientId, scope);
            return TokenResponse(access, refresh, scope, jwt.AccessTokenSeconds);
        }

        private static async Task<IResult> HandleRevoke(HttpRequest request, ClientStore clients, RefreshTokenStore refreshTokens)
        {
            IFormCollection form = await request.ReadFormAsync();
            (string? clientId, string? clientSecret) = ReadClientCredentials(request, form);
            OAuthClient? client = await clients.FindAsync(clientId);
            if(client == null || !ClientStore.CheckSecret(client, clientSecret))
            {
                return Error("invalid_client", "Unkown client or bad client secret", 401);

            }
            await refreshTokens.RevokeAsync(form["token"].ToString());
            //RFC 7009: always 200, even for unknown tokens ( don't leak which tokens exist)
            return Results.Ok();
        }

        //Which scopes does the caller actually get?
        //- nothing requested -> everything the client is allowed
        // - asks for a scope the client isn't allowed -> null (error)
        // -"users.admin" is silently dropped for non-admin users
        private static string? DecideScope(string requested, OAuthClient client, User? user)
        {
            List<string> wanted = string.IsNullOrWhiteSpace(requested)
                ? new List<string>(client.AllowedScopes)
                : requested.Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct().ToList();

            if(wanted.Any(s => !client.AllowedScopes.Contains(s)))
            {
                return null;
            }
            if(user != null && !user.IsAdmin)
            {
                wanted.Remove("users.admin");
                wanted.Remove("rover.admin"); 
            }

            return string.Join(' ', wanted);
        }

        //Clients may send credentials in an "Authorization: Basic base 64(id:secret)" header
        //(preffered by the spec) or as client_id / client_secret form fields.

        private static (string? id, string? secret) ReadClientCredentials(HttpRequest request, IFormCollection form)
        {
            string auth = request.Headers.Authorization.ToString();
            if(auth.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    string decoded = Encoding.UTF8.GetString(Convert.FromBase64String(auth.Substring(6).Trim()));
                    int colon = decoded.IndexOf(':');
                    if (colon > 0)
                    {
                        return (Uri.UnescapeDataString(decoded[..colon]), Uri.UnescapeDataString(decoded[(colon + 1)..]));
                    }

                }
                catch (FormatException) { }
            }

            string? secret = form["client_secret"].ToString();
            return (form["client_id"].ToString(), string.IsNullOrEmpty(secret) ? null : secret);
        }

        private static IResult TokenResponse(string accessToken, string? refreshToken, string scope, int expiresIn)
        {
            var body = new Dictionary<string, object>
            {
                ["access_token"] = accessToken,
                ["token_type"] = "Bearer",
                ["expires_in"] = expiresIn,
                ["scope"] = scope
            };

            if(refreshToken != null)
            {
                body["refresh_token"] = refreshToken;
            }
            return new NoStoreResult(Results.Json(body));
        }

        //OAuth errors have a standard shape: {"error": "...", "error_description": "..."}
        private static IResult Error(string error, string description, int status = 400)
        {
            return new NoStoreResult(Results.Json(new { error, error_description = description }, statusCode: status));
        }

        ////Tokens must never be cached by browsers or proxies (RFC 6749 section 5.1)
        private class NoStoreResult(IResult inner) : IResult
        {
            public Task ExecuteAsync(HttpContext context)
            {
                context.Response.Headers.CacheControl = "no-store";
                context.Response.Headers.Pragma = "no-cache";
                return inner.ExecuteAsync(context);
            }
        }
    }
}

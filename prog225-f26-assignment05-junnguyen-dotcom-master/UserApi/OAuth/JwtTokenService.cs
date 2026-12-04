using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace UserApi.OAuth
{
    //Builds a JSON Web.Token (JWT) BY HAND so we can see exactly what's inside.
    // base64url(header).base64url(payload).base64rl(HMAC-SHA256(signature))
    //Anyone can READ a JWT (it's only base64). Only someone with the key can MAKE one.
    public class JwtTokenService
    {
        private readonly byte[] signingKey;
        private readonly OAuthOptions options;

        public JwtTokenService(byte[] signingKey, OAuthOptions options)
        {
            this.signingKey = signingKey;
            this.options = options;
        }

        public int AccessTokenSeconds => options.AccessTokenMinutes * 60;

        //subject = who the token is about ( a username, or a client id for robots)
        public string CreateAccessToken(string subject, string clientId, string scope, string? role)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var header = new Dictionary<string, object>
            {
                ["alg"] = "HS256",
                ["typ"] = " JWT"
            };

            //Claims - facts about the caller that the API can trust because they're signed 
            var payload = new Dictionary<string, object>
            {
                ["iss"] = options.Issuer, // who made this token
                ["aud"] = options.Audience, // who it is meant for 
                ["sub"] = subject, // who it is about
                ["client_id"] = clientId, // which app asked for it
                ["scope"] = scope, // what it is allowed to do
                ["iat"] = now, // issued at
                ["nbf"] = now, //not valid before
                ["exp"] = now + AccessTokenSeconds, // expires
                ["jti"] = Guid.NewGuid().ToString("N") // unique id for this otken

            }; 
            if (role != null)
            {
                payload["role"] = role;
            }

            string headerPart = RefreshTokenStore.Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(header));
            string payloadPart = RefreshTokenStore.Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(payload));
            string unsigned = headerPart + "." + payloadPart;

            byte[] signature = HMACSHA256.HashData(signingKey, Encoding.ASCII.GetBytes(unsigned));
            return unsigned + "." + RefreshTokenStore.Base64UrlEncode(signature);

        }
    }
}

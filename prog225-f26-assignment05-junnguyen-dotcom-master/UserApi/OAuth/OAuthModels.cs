using System.Text.Json.Serialization;

namespace UserApi.OAuth
{
    //One row in Data/clients.json : an APPLICATION that is allowed to ask for tokens
    public class OAuthClient
    {
        public string ClientId { get; set; } = "";
        public string Name { get; set; } = "";
        // null = "public" client (a desktop/phone app can't keep a secret)
        //Otherwise a PBKDF2 hash, exactly like user passwords.
        public string? ClientSecretHash { get; set; }
        public List<string> AllowedGrantTypes { get; set; } = new();
        public List<string> AllowedScopes { get; set; } = new();
    }

    //One row in Data/refresh_tokens.json
    public class RefreshTokenRecord
    {
        //We store a SHA-2566 of the token, never the token itself.
        //If someone steals this file, they still can't use the tokens
        public string TokenHash { get; set; } = "";

        public string Username { get; set; } = "";
        public string ClientId { get; set; } = "";

        public string Scope { get; set; } = "";
        public DateTime CreatedUtc { get; set; }
        public DateTime ExpiresUtc { get; set; }

        public DateTime? RevokedUtc { get; set; }

        [JsonIgnore]
        public bool IsActive => RevokedUtc == null && DateTime.UtcNow < ExpiresUtc;
    }

    //Values from the "OAuth" section of appsettings.json
    public class OAuthOptions
    {
        public string Issuer { get; set; } = "";
        public string Audience { get; set; } = "";
        public int AccessTokenMinutes { get; set; } = 15;
        public int RefreshTokenDays { get; set; } = 7;
        public string DataFolder { get; set; } = "Data"; 
    }
}

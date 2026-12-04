using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Razor.Runtime.TagHelpers;
using System.Security.Cryptography;
using System.Text;

namespace UserApi.OAuth
{
    public class RefreshTokenStore
    {
        private readonly JsonFileStore<RefreshTokenRecord> store;
        private readonly int lifetimeDays;

        public RefreshTokenStore(string dataFolder, int lifetimeDays)
        {
            store = new JsonFileStore<RefreshTokenRecord>(Path.Combine(dataFolder, "refresh_tokens.json"));
            this.lifetimeDays = lifetimeDays;
        }

        private static string Hash(string token)
        {
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        }

        //Makes a new random refresh token, saves its HASH, returns the real token
        public async Task<string> IssueAsync(string username, string clientId, string scope)
        {
            string token = Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
            await store.UpdateAsync(list =>
            {
                //Housekeeping: throw away expired / revoke rows so the file doesn't grow forever
                list.RemoveAll(r => !r.IsActive);
                list.Add(new RefreshTokenRecord
                {
                    TokenHash = Hash(token),
                    Username = username,
                    ClientId = clientId,
                    Scope = scope,
                    CreatedUtc = DateTime.UtcNow,
                    ExpiresUtc = DateTime.UtcNow.AddDays(lifetimeDays)
                });
                return true;
            });
            return token;

        }

        //ROTATION: a refresh token works exactly once. Using it revokes it.
        //Returns the record if it was valid, or null.
        public Task<RefreshTokenRecord?> RedeemAsync(string token, string clientId)
        {
            string hash = Hash(token);
            return store.UpdateAsync(list =>
            {
                RefreshTokenRecord? rec = list.FirstOrDefault(r => r.TokenHash == hash);
                if (rec == null || !rec.IsActive || rec.ClientId != clientId)
                {
                    return null;
                }
                rec.RevokedUtc = DateTime.UtcNow;
                return rec;
            });
        }

        public Task<bool> RevokeAsync(string token)
        {
            string hash = Hash(token);
            return store.UpdateAsync(list =>
            {
                RefreshTokenRecord? rec = list.FirstOrDefault(r => r.TokenHash == hash);
                if (rec == null)
                {
                    return false;
                }
                rec.RevokedUtc ??= DateTime.UtcNow;
                return true;
            });
        }

        //Used when a user is deleted or changes their password: log them out everywhere
        public Task<int> RevokeAllForUserAsync(string username)
        {
            return store.UpdateAsync(list =>
            {
                int count = 0;
                foreach (RefreshTokenRecord r in list.Where(r => r.Username == username && r.RevokedUtc == null))
                {
                    r.RevokedUtc = DateTime.UtcNow;
                    count++;
                }
                return count;
            });
        }

        public static string Base64UrlEncode(byte[] bytes)
        {
            //Base64url = base64 that is safe inside URLs: + -> -, / -> _, no '=' padding
            return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }
    }
}

using System.Security.Cryptography;
using System.Text.Json;

namespace UserApi.OAuth
{
    //The secret used to SIGN every token. Whoever has it can mint tokens for anyone,
    //so it never goes in source control. We generate it once and keep it in 
    //Data/signing-key.json (the Data folder is in . gitignore).

    public static class SigningKeyStore
    {
        private record KeyFile(string Algorithm, string Key, DateTime CreatedUtc);
        public static byte[] LoadOrCreate(string dataFolder)
        {
            Directory.CreateDirectory(dataFolder);
            string path = Path.Combine(dataFolder, "signing-key.json");
            if (File.Exists(path))
            {
                KeyFile existing = JsonSerializer.Deserialize<KeyFile>(File.ReadAllText(path))!;
                return Convert.FromBase64String(existing.Key);
            }
            byte[] key = RandomNumberGenerator.GetBytes(64); //512 random bits for HMAC-SHA256
            KeyFile file = new("HS256", Convert.ToBase64String(key), DateTime.UtcNow);
            File.WriteAllText(path, JsonSerializer.Serialize(file, new JsonSerializerOptions { WriteIndented = true }));
            return key;
        }
    }

   
}

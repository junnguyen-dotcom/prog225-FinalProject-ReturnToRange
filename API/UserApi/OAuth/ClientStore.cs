using UserProject;

namespace UserApi.OAuth
{
    public class ClientStore
    {
        private readonly JsonFileStore<OAuthClient> store;

        public ClientStore(string dataFolder)
        {
            store = new JsonFileStore<OAuthClient>(Path.Combine(dataFolder, "clients.json"));
        }

        //First run only: put two example clients in clients.json
        public async Task SeedAsync()
        {
            await store.UpdateAsync(clients =>
            {
                if (clients.Count > 0) return 0;
                //Our MAUI App. Pulbic client: it lives on the user's device and cannot hide a secret
                clients.Add(new OAuthClient
                {
                    ClientId = "classes-gui",
                    Name = "ClasesGUI MAUI app",
                    ClientSecretHash = null,
                    AllowedGrantTypes = new() { "password", "refresh_token" },
                    AllowedScopes = new() { "profile", "users.admin", "rover.read", "rover.drive", "rover.admin" }
                });

                //A server-side "robot" (e.g) a nightly report). Confidential clientL has a secret.
                clients.Add(new OAuthClient
                {
                    ClientId = "report-bot",
                    Name = "Nightly user report",
                    ClientSecretHash = EncHelper.HashPassword("report-bot-secret"),
                    AllowedGrantTypes = new() { "client_credentials" },
                    AllowedScopes = new() { "users.read" }
                });
                return clients.Count;
            });
        }

        public async Task<OAuthClient?> FindAsync(string? clientId)
        {
            if(string.IsNullOrEmpty(clientId))
            {
                return null;
            }
            List<OAuthClient> all = await store.ReadAllAsync();
            return all.FirstOrDefault(c => c.ClientId == clientId);
        }

        //Public clients pass with no secret; confidential clients must send the right one
        public static bool CheckSecret(OAuthClient client, string? secret)
        {
            if(client.ClientSecretHash == null)
            {
                return true;
            }
            return secret != null && EncHelper.VerifyPassword(secret, client.ClientSecretHash);
        }
    }
}

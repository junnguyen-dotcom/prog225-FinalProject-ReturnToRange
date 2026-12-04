using System.Text.Json;
using System.Xml.Linq;

namespace UserApi.OAuth
{
    //A tiny "table" that lives in ONE json file holding a List<T>.
    //This is our replacement for a database table.
    public class JsonFileStore<T>
    {
        private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

        private readonly string path;
        //A web server handles many requests AT THE SAME TIME.
        //SemaphoreSlim(1) = only one request may read-modify-write this file at once.
        private readonly SemaphoreSlim gate = new(1, 1);

        public JsonFileStore(string path)
        {
            this.path = path;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            if (!File.Exists(path))
            {
                File.WriteAllText(path, "[]");
            }
        }
        public async Task<List<T>> ReadAllAsync()
        {
            await gate.WaitAsync();
            try { return Load(); }
            finally { gate.Release();  }
        }

        //Load the list, let the caller change it, the save it - all inside the lock.
        //Returns whatever the caller's function returns
        public async Task<TResult> UpdateAsync<TResult>(Func<List<T>, TResult> change)
        {
            await gate.WaitAsync();
            try
            {
                List<T> items = Load();
                TResult result = change(items);
                Save(items);
                return result;
            }
            finally { gate.Release(); }
        }

        private List<T> Load()
        {
            string json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<List<T>>(json, Options) ?? new List<T>();
        }

        private void Save(List<T> items)
        {
            //Same trick as UserManagement: write a temp file, then swap it in
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(items, Options));
            File.Move(tmp, path, overwrite: true);
        }
    }
}

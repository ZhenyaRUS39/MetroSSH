using System.Security.Cryptography;
using System.Text.Json;

namespace MetroSSH;

internal sealed class UserError(string message) : Exception(message);

internal sealed record Profile(string Id, string Name, string Group, string Host, int Port,
    string Login, string Password, int Color, bool Favorite = false)
{
    internal string Endpoint => $"[{Host.ToLowerInvariant()}]:{Port}";
    internal object ForUi() => new { Id, Name, Group, Host, Port, Login, Color, Favorite, hasPassword = Password.Length > 0 };

    internal static string Clean(string? input, int limit)
    {
        var value = input?.Trim() ?? "";
        if (value.Length > limit || value.Any(char.IsControl))
            throw new UserError("Проверьте длину полей и уберите управляющие символы.");
        return value;
    }

    internal static Profile Parse(JsonElement data, Profile? old = null)
    {
        string Read(string key) => data.TryGetProperty(key, out var item) ? item.GetString() ?? "" : "";
        var host = Clean(Read("host"), 253);
        if (host.StartsWith('[') && host.EndsWith(']')) host = host[1..^1];
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown || host.Contains('%') || host.Any(char.IsWhiteSpace))
            throw new UserError("Укажите IP-адрес или имя сервера без протокола и порта.");
        var port = data.GetProperty("port").GetInt32();
        if (port is < 1 or > 65535) throw new UserError("Укажите порт от 1 до 65535.");
        var name = Clean(Read("name"), 80);
        if (name.Length == 0) name = host;
        var login = Clean(Read("login"), 128);
        if (login.Length == 0) throw new UserError("Укажите логин.");
        var password = Read("password");
        if (password.Length > 4096) throw new UserError("Пароль слишком длинный.");
        if (old != null)
        {
            bool endpointChanged = !host.Equals(old.Host, StringComparison.OrdinalIgnoreCase) || old.Port != port;
            var unlocked = data.TryGetProperty("unlocked", out var edit) && edit.GetBoolean();
            if (!unlocked) {
                if (endpointChanged || login != old.Login || password.Length != 0)
                    throw new UserError("Откройте замок для изменения адреса или данных входа.");
                password = old.Password;
            }
            else if (password.Length == 0 && !(data.TryGetProperty("clear", out var clear) && clear.GetBoolean()))
            {
                if ((endpointChanged || old.Login != login) && old.Password.Length != 0)
                    throw new UserError("Введите пароль для нового адреса или логина либо выберите запрос при входе.");
                password = old.Password;
            }
        }
        return new Profile(old?.Id ?? Guid.NewGuid().ToString("N"), name, Clean(Read("group"), 50),
            host, port, login, password, Math.Clamp(data.GetProperty("color").GetInt32(), 0, 7), old?.Favorite ?? false);
    }
}

internal sealed record VaultData(List<Profile> Profiles, Dictionary<string,string> Keys, int Theme = 0);

internal sealed class Vault
{
    private readonly string file;
    private VaultData data = new([], []);
    public Vault(string dir)
    {
        Directory.CreateDirectory(dir);
        file = Path.Combine(dir, "profiles.dat");
        if (!File.Exists(file)) return;
        byte[] plain = ProtectedData.Unprotect(File.ReadAllBytes(file), null, DataProtectionScope.CurrentUser);
        try { data = JsonSerializer.Deserialize<VaultData>(plain) ?? throw new InvalidDataException(); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    // Only the UI thread reads and commits snapshots. Replace the previous file only on success.
    private void Commit(VaultData next)
    {
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(next);
        try
        {
            var bytes = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(file + ".tmp", bytes);
            File.Move(file + ".tmp", file, true);
            data = next;
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    internal object State() => new { profiles = data.Profiles.Select(p => p.ForUi()).ToArray(), data.Theme };
    internal Profile Get(string id) => data.Profiles.Find(p => p.Id == id) ?? throw new UserError("Подключение не найдено.");
    internal void Update(Profile p) => Commit(data with { Profiles = [..data.Profiles.Where(x => x.Id != p.Id), p] });
    internal void Delete(string id) => Commit(data with { Profiles = data.Profiles.Where(x => x.Id != id).ToList() });
    internal void Theme(int index) => Commit(data with { Theme = Math.Clamp(index, 0, 3) });
    internal string? Fingerprint(string endpoint) => data.Keys.GetValueOrDefault(endpoint);
    internal void Trust(string endpoint, string digest)
    {
        if (Fingerprint(endpoint) is string known && known != digest)
            throw new UserError("Ключ сервера изменился. Подключение остановлено.");
        Commit(data with { Keys = new(data.Keys) { [endpoint] = digest } });
    }
    internal object Keys() => data.Keys.Select(pair => new { endpoint = pair.Key, digest = pair.Value }).ToList();
    internal void Forget(string endpoint)
    {
        var keys = new Dictionary<string, string>(data.Keys);
        keys.Remove(endpoint);
        Commit(data with { Keys = keys });
    }
    internal int AddImported(IEnumerable<Profile> items)
    {
        var all = new List<Profile>(data.Profiles);
        var known = all.Select(p => (p.Endpoint, p.Login)).ToHashSet();
        foreach (var item in items)
            if (known.Add((item.Endpoint, item.Login))) all.Add(item);
        int count = all.Count - data.Profiles.Count;
        if (count != 0) Commit(data with { Profiles = all });
        return count;
    }
}

using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace MetroSSH;

internal static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        using var mutex = new Mutex(true, @"Local\MetroSSH." +
            System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value, out var first);
        if (!first)
        {
            MessageBox.Show("Окно Metro SSH уже открыто.", "Metro SSH");
            return;
        }
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MetroSSH");
            Application.Run(new Desktop(dir, new Vault(dir)));
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex is CryptographicException or JsonException or InvalidDataException
                ? "Не удалось расшифровать или прочитать profiles.dat. Файл оставлен без изменений. Проверьте учётную запись Windows."
                : "Не удалось открыть приложение. Проверьте доступ к папке %LOCALAPPDATA%\\MetroSSH.",
                "Metro SSH", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}

internal sealed class Desktop : Form
{
    const string Origin = "https://metrossh.invalid/";
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    readonly WebView2 web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(33,24,84) };
    readonly Dictionary<string,Session> sessions = new();
    readonly Dictionary<string,(string endpoint, string digest)> questions = new();
    readonly Vault vault;
    readonly string folder;
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public Desktop(string dir, Vault store)
    {
        folder = dir;
        vault = store;
        Text = "Metro SSH";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        var area = Screen.PrimaryScreen!.WorkingArea;
        int ScalePx(int value) => (int)(value * (DeviceDpi / 96.0));
        MinimumSize = new Size(Math.Min(area.Width,ScalePx(710)), Math.Min(area.Height,ScalePx(510)));
        Size = new Size(Math.Min(area.Width,ScalePx(1190)), Math.Min(area.Height,ScalePx(790)));
        BackColor = web.DefaultBackgroundColor;
        Controls.Add(web);
        Shown += async (_, _) => await LoadWeb();
        FormClosing += (_, e) =>
        {
            if (sessions.Count == 0) return;
            if (e.CloseReason == CloseReason.UserClosing &&
                MessageBox.Show(this, "Завершить все открытые сеансы SSH и выйти?", Text,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            { e.Cancel = true; return; }
            foreach (var s in sessions.Values) s.Stop();
            sessions.Clear();
        };
    }

    async Task LoadWeb()
    {
        try
        {
            int dark = 1;
            DwmSetWindowAttribute(Handle, 20, ref dark, 4);
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(folder,"WebView"));
            await web.EnsureCoreWebView2Async(env);
            var view = web.CoreWebView2;
            var settings = view.Settings;
            settings.AreDefaultContextMenusEnabled = false;
            settings.AreDevToolsEnabled = false;
            settings.AreBrowserAcceleratorKeysEnabled = false;
            settings.AreHostObjectsAllowed = false;
            settings.IsPasswordAutosaveEnabled = false;
            settings.IsGeneralAutofillEnabled = false;
            settings.IsStatusBarEnabled = false;
            settings.IsZoomControlEnabled = false;
            view.NewWindowRequested += (_,e) => e.Handled = true;
            view.DownloadStarting += (_,e) => e.Cancel = true;
            view.PermissionRequested += (_,e) => e.State = CoreWebView2PermissionState.Deny;
            bool launched = false;
            view.NavigationStarting += (_,e) =>
            {
                e.Cancel = launched || e.Uri != Origin;
                if (!e.Cancel) launched = true;
            };
            var assembly = typeof(Desktop).Assembly;
            var resources = assembly.GetManifestResourceNames().Where(n => n.StartsWith("Web/"))
                .ToDictionary(n => Origin + n[4..].Replace('\\','/'), n => n);
            view.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            view.WebResourceRequested += (_,e) =>
            {
                string uri = e.Request.Uri == Origin ? Origin+"index.html" : e.Request.Uri;
                if (!resources.TryGetValue(uri, out var name))
                {
                    e.Response = env.CreateWebResourceResponse(null,404,"Not Found",""); return;
                }
                string type = Path.GetExtension(name) switch {
                    ".html" => "text/html", ".js" => "text/javascript", ".css" => "text/css",
                    ".svg" => "image/svg+xml", _ => "text/plain"
                };
                e.Response = env.CreateWebResourceResponse(assembly.GetManifestResourceStream(name),200,"OK",
                    $"Content-Type: {type}; charset=utf-8\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff");
            };
            view.WebMessageReceived += (_, e) =>
            {
                if (e.Source != Origin) return;
                try
                {
                    using var doc = JsonDocument.Parse(e.WebMessageAsJson);
                    Receive(doc.RootElement);
                }
                catch (Exception error) { Report(error); }
            };
            view.Navigate(Origin);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Не удалось открыть интерфейс. Проверьте установку Microsoft Edge WebView2.\n{ex.Message}", Text);
            Close();
        }
    }

    void Report(Exception error) => Post(new { type = "error", message = error is UserError
        ? error.Message : "Операция не выполнена. Проверьте введённые данные и доступ к папке MetroSSH." });
    void Post(object message) => web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message, Json));
    void State(string? saved = null, bool connect = false, string? note = null) =>
        Post(new { type = "state", state = vault.State(), saved, connect, note });

    static uint SizeOf(JsonElement obj,string key) => Math.Clamp(obj.GetProperty(key).GetUInt32(), 1u, 1000u);
    void Receive(JsonElement d)
    {
        string Read(string key) => d.TryGetProperty(key, out var item) ? item.GetString() ?? "" : "";
        var id = Read("id");
        var sid = Read("sid");
        sessions.TryGetValue(sid, out var session);
        switch (Read("type"))
        {
            case "load": State(); break;
            case "save":
                var profile = Profile.Parse(d, id == "" ? null : vault.Get(id));
                vault.Update(profile);
                State(profile.Id, d.GetProperty("connect").GetBoolean(), "Подключение сохранено");
                break;
            case "delete": vault.Delete(id); State(note:"Подключение удалено"); break;
            case "star":
                var p = vault.Get(id);
                vault.Update(p with { Favorite = !p.Favorite }); State(); break;
            case "theme": vault.Theme(d.GetProperty("index").GetInt32()); State(); break;
            case "import":
                var items = d.GetProperty("items").EnumerateArray().Select(i => Profile.Parse(i));
                var count = vault.AddImported(items);
                State(note: $"Добавлено подключений — {count}. Повторы пропущены."); break;
            case "connect":
                try
                {
                    var target = id == "" ? Profile.Parse(d) : vault.Get(id);
                    if (target.Password.Length == 0) target = target with { Password = Read("password") };
                    if (target.Password.Length == 0) throw new UserError("Введите пароль.");
                    if (sid.Length is 0 or > 64 || sessions.ContainsKey(sid)) throw new UserError("Сеанс уже открыт.");
                    Start(sid, target, SizeOf(d,"cols"), SizeOf(d,"rows"));
                }
                catch (Exception ex)
                {
                    Post(new {type = "end", sid, message = ex is UserError ? ex.Message : "Не удалось открыть сеанс."});
                }
                break;
            case "copy":
                if (Read("text") is {Length: > 0} text) Clipboard.SetText(text);
                break;
            case "paste":
                if (session != null && Clipboard.ContainsText())
                {
                    var clip = Clipboard.GetText();
                    if (clip.Length > 262144) throw new UserError("Вставляйте не более 256 тысяч символов за раз.");
                    Post(new {type = "paste", sid, text = clip});
                }
                break;
            case "input": session?.Send(Read("text")); break;
            case "resize": session?.Send(null, SizeOf(d,"cols"), SizeOf(d,"rows")); break;
            case "ack": session?.Ack(); break;
            case "close":
                sessions.Remove(sid); questions.Remove(sid); session?.Stop(); break;
            case "trust":
                if (questions.Remove(sid, out var key) && session != null)
                {
                    bool ok = false;
                    try
                    {
                        if (d.GetProperty("allow").GetBoolean()) {vault.Trust(key.endpoint,key.digest); ok = true;}
                    }
                    finally {session.Decide(ok);}
                }
                break;
            case "keys":
                Post(new { type = "keys", keys = vault.Keys() }); break;
            case "forget":
                vault.Forget(Read("endpoint")); Post(new {type = "keys", keys = vault.Keys()}); break;
        }
    }

    void Start(string sid, Profile profile, uint cols, uint rows)
    {
        var current = new Session();
        sessions.Add(sid, current);
        void Ui(Action action)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(() => { if (sessions.GetValueOrDefault(sid) == current) action(); }); }
            catch (InvalidOperationException) { }
        }
        void Verify(string digest, string algorithm) => Ui(() =>
        {
            var known = vault.Fingerprint(profile.Endpoint);
            if (known == digest) {current.Decide(true); return;}
            if (known != null) current.Decide(false);
            else questions[sid] = (profile.Endpoint, digest);
            Post(new {type = "verify", sid, profile.Endpoint, algorithm, digest, known});
        });
        _ = Task.Run(async () =>
        {
            string message = await current.Run(profile, cols, rows, Verify,
                () => Ui(() => Post(new {type = "ready", sid})),
                chunk => Ui(() => Post(new {type = "data", sid, chunk})));
            Ui(() =>
            {
                sessions.Remove(sid);
                questions.Remove(sid);
                Post(new {type = "end", sid, message});
            });
        });
    }
}

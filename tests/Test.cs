using MetroSSH;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;

static void Check(bool success, string name)
{
    if (!success) throw new Exception(name);
    Console.WriteLine("OK " + name);
}
static void Rejected(Action operation, string name)
{
    try { operation(); }
    catch (UserError) { Check(true, name); return; }
    throw new Exception("Allowed: " + name);
}
using var server = Process.Start(new ProcessStartInfo(args[0], "tests/server.py") {
    UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true
})!;
string tmp = Path.Combine(Environment.CurrentDirectory, ".local", "test-" + Guid.NewGuid());
try
{
    var port = int.Parse((await server.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(60)))!);
    int attempts = 0;
    _ = Task.Run(async () => {
        while (await server.StandardOutput.ReadLineAsync() is string line)
            if (line == "AUTH") Interlocked.Increment(ref attempts);
    });
    var vault = new Vault(tmp);
    var p = new Profile("one","demo-host","Group","127.0.0.1",port,"тест","тестовый-123",0);
    vault.Update(p);
    var loaded = new Vault(tmp);
    var file = Path.Combine(tmp, "profiles.dat");
    Check(!Encoding.UTF8.GetString(File.ReadAllBytes(file)).Contains(p.Name) && loaded.Get("one")==p, "DPAPI and reload");
    Check(!JsonSerializer.Serialize(loaded.State()).Contains("Password\":\""), "UI receives no saved secret");
    JsonElement Info(string login="тест", bool unlocked=false, string host="127.0.0.1", string password="", bool clear=false) =>
        JsonSerializer.SerializeToElement(new {login,unlocked,host,port,password,clear,name="Changed",color=2});
    Check(Profile.Parse(Info(),p).Password == p.Password, "rename with credentials locked");
    Rejected(()=>Profile.Parse(Info("wrong"),p),"locked login");
    Rejected(()=>Profile.Parse(Info(password:"changed"),p),"locked password");
    Rejected(()=>Profile.Parse(Info(host:"localhost"),p),"locked address");
    Rejected(()=>Profile.Parse(Info(host:"localhost",unlocked:true),p),"no reuse at new address");
    Check(Profile.Parse(Info(unlocked:true,password:"changed"),p).Password=="changed", "explicit password change");
    Check(Profile.Parse(Info(unlocked:true,clear:true),p).Password=="","explicit password removal");
    Check(vault.AddImported([p])==0, "duplicate suppressed");
    var refused = new Session();
    string result = await refused.Run(p, 90, 30, (_,_) => refused.Decide(false), ()=>{}, _=>{}).WaitAsync(TimeSpan.FromSeconds(12));
    await Task.Delay(150);
    Check(attempts==0 && result.Contains("не подтверждён"),"rejected key stops authentication, attempts="+attempts+" "+result);
    async Task Connect(int index)
    {
        var session = new Session();
        var output = new MemoryStream();
        var reason = await session.Run(p, 90, 30, (hash,algo) => {
            lock(vault) {
                if (vault.Fingerprint(p.Endpoint)==null) vault.Trust(p.Endpoint,hash);
                session.Decide(vault.Fingerprint(p.Endpoint)==hash);
            }
        }, () => {
            session.Send(null,105,34);
            session.Send("привет"+index+"\r");
        }, chunk => {output.Write(Convert.FromBase64String(chunk));session.Ack();});
        string actual = Encoding.UTF8.GetString(output.ToArray());
        Check(actual.Contains("Готово") && actual.Contains("echo=привет"+index) && actual.Contains("RESIZED"),"shell "+index+" UTF-8 / resize: "+reason+" "+actual);
    }
    await Task.WhenAll(Task.Run(()=>Connect(1)),Task.Run(()=>Connect(2))).WaitAsync(TimeSpan.FromSeconds(20));
    Rejected(()=>vault.Trust(p.Endpoint,"different"),"changed fingerprint");
    Check(new Vault(tmp).Fingerprint(p.Endpoint)==vault.Fingerprint(p.Endpoint),"remembered host key");
    var bad = new Session();
    var error = await bad.Run(p with {Password="incorrect"},80,24,(_,_)=>bad.Decide(true),()=>{},_=>{});
    Check(error.Contains("отклонил вход"),"bad password handled");
    Check(attempts==3,"authentication count");
    vault.Delete(p.Id);
    Rejected(()=>new Vault(tmp).Get(p.Id),"persistent deletion");
    File.WriteAllBytes(file,[0,1,2]);
    try { _ = new Vault(tmp); throw new Exception("Corrupt file accepted"); }
    catch(CryptographicException) {Check(File.ReadAllBytes(file).Length==3,"corrupt file preserved");}
}
finally
{
    if (!server.HasExited) server.Kill();
    if (File.Exists(Path.Combine(tmp,"profiles.dat"))) File.Delete(Path.Combine(tmp,"profiles.dat"));
    if (Directory.Exists(tmp) && !Directory.EnumerateFileSystemEntries(tmp).Any()) Directory.Delete(tmp);
}

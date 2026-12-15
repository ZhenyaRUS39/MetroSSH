using Microsoft.Web.WebView2.WinForms;
using Microsoft.Web.WebView2.Core;
using System.Diagnostics;
using System.Text.Json;

namespace MetroSSH;

// Test entry point only when publishing with -p:DesktopSmoke=true
internal static class Smoke
{
    static string folder = Path.GetFullPath(".local/smoke-" + Guid.NewGuid().ToString("N"));
    static readonly string log = ".local/desktop.log";
    static void Log(string message) => File.AppendAllText(log, message + Environment.NewLine);
    [STAThread]
    static int Main(string[] args)
    {
        File.WriteAllText(log, "Desktop test\n");
        ApplicationConfiguration.Initialize();
        using var server = Process.Start(new ProcessStartInfo(args[0],"tests/server.py") {
            UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true
        })!;
        int exitCode=1;
        try
        {
            var port = int.Parse(server.StandardOutput.ReadLine()!);
            var vault = new Vault(folder);
            using var form = new Desktop(folder, vault){ShowInTaskbar=false,Opacity=0.01};
            form.Shown += async (_,_) =>
            {
                try
                {
                    var web=(WebView2)form.Controls[0];
                    for(int i=0; i<200 && web.CoreWebView2==null;i++) await Task.Delay(100);
                    var core=web.CoreWebView2!;
                    Log("WebView loaded");
                    Task<string> Js(string expression) => core.ExecuteScriptAsync(expression);
                    async Task Wait(string test)
                    {
                        for(int i=0;i<130;i++)
                        {
                            if(await Js("Boolean("+test+")")=="true"){Log("OK "+test);return;}
                            await Task.Delay(100);
                        }
                        Log("Page "+await Js("document.body.innerText.slice(0,800)"));
                        throw new Exception(test);
                    }
                    await Wait("document.querySelector('#editor')?.hidden===false && typeof Terminal==='function'");
                    await Task.Delay(300);
                    await using(var file=File.Create(".local/window.png"))
                        await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,file);
                    await Js("$('name').value='SSH test';$('host').value='127.0.0.1';$('port').value='"+port+"';$('login').value='тест';$('password').value='тестовый-123';$('save').click()");
                    await Wait("document.querySelectorAll('.connection').length===1");
                    await Js("document.querySelector('.controls button:last-child').click()");
                    await Wait("$('login').readOnly && $('password').readOnly && !$('password').value && $('login').value==='тест'");
                    await Js("$('name').value='New name';$('saveOpen').click()");
                    await Wait("$('dialog').open && $('modalTitle').textContent==='Доверять серверу?'");
                    await Js("$('confirm').click()");
                    await Wait("document.querySelector('.xterm-rows')?.textContent.includes('Готово')");
                    await Js(@"sessions.get(active).term.input('проверка\r',true)");
                    await Wait("document.querySelector('.xterm-rows')?.textContent.includes('echo=проверка')");
                    await Wait("sessions.get(active).status==='end'");
                    await Js("removeTab(active);document.querySelector('.connect').click()");
                    await Wait("sessions.get(active)?.status==='ready' && !$('dialog').open");
                    await Js("removeTab(active)");
                    await Task.Delay(400);
                    Log("PASS");
                    exitCode=0;
                }
                catch(Exception ex) {Log(ex.ToString());}
                finally {form.Dispose();Application.ExitThread();}
            };
            Application.Run(form);
        }
        catch(Exception ex){Log(ex.ToString());}
        finally {if(!server.HasExited)server.Kill();}
        return exitCode;
    }
}

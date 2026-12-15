using Renci.SshNet;
using Renci.SshNet.Common;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;

namespace MetroSSH;

internal sealed class Session
{
    readonly CancellationTokenSource stop = new();
    readonly Channel<(string? Text,uint Cols,uint Rows)> input =
        Channel.CreateBounded<(string?,uint,uint)>(512);
    readonly SemaphoreSlim window = new(32,32);
    TaskCompletionSource<bool>? pending;
    int unconfirmed;
    string? failure;

    public void Stop() => stop.Cancel();
    public void Decide(bool trust) => pending?.TrySetResult(trust);
    public void Ack()
    {
        if (Volatile.Read(ref unconfirmed) <= 0) return;
        Interlocked.Decrement(ref unconfirmed);
        window.Release();
    }

    public void Send(string? text, uint cols = 0, uint rows = 0)
    {
        if (input.Writer.TryWrite((text, cols, rows))) return;
        failure = "Ввод не успевает дойти до сервера. Откройте сеанс заново.";
        Stop();
    }

    async Task WriteInput(ShellStream shell)
    {
        try
        {
            await foreach (var item in input.Reader.ReadAllAsync(stop.Token))
            {
                if (item.Text == null) shell.ChangeWindowSize(item.Cols, item.Rows, 0, 0);
                else
                {
                    var bytes = Encoding.UTF8.GetBytes(item.Text);
                    await shell.WriteAsync(bytes.AsMemory(), stop.Token);
                    shell.Flush();
                }
            }
        }
        catch (Exception) when (stop.IsCancellationRequested) { }
        catch (Exception) { failure = "Не удалось передать данные на сервер."; Stop(); }
    }

    // Runs on a worker. Verification happens during key exchange, before password authentication.
    internal async Task<string> Run(Profile p, uint cols, uint rows, Action<string,string> verify,
        Action ready, Action<string> output)
    {
        var token = stop.Token;
        try
        {
            using var auth = new PasswordAuthenticationMethod(p.Login, p.Password);
            var info = new ConnectionInfo(p.Host, p.Port, p.Login, auth) { Timeout = TimeSpan.FromSeconds(60) };
            using var client = new SshClient(info) { KeepAliveInterval = TimeSpan.FromSeconds(25) };
            string? verified = null;
            client.HostKeyReceived += (_, e) =>
            {
                e.CanTrust = false;
                string hash = "SHA256:" + Convert.ToBase64String(SHA256.HashData(e.HostKey)).TrimEnd('=');
                if (verified != null)
                {
                    e.CanTrust = verified == hash;
                    if (!e.CanTrust) failure = "Ключ сервера изменился.";
                    return;
                }
                pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
                verify(hash, e.HostKeyName);
                try { e.CanTrust = pending.Task.WaitAsync(TimeSpan.FromSeconds(50), token).GetAwaiter().GetResult(); }
                catch (TimeoutException) { failure = "Время подтверждения ключа истекло."; }
                catch (OperationCanceledException) { }
                if (e.CanTrust) verified = hash;
                else failure ??= "Ключ сервера не подтверждён.";
                pending = null;
            };
            await client.ConnectAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            using var shell = client.CreateShellStream("xterm-256color", cols, rows, 0, 0, 32768);
            using var close = token.Register(() => { _ = Task.Run(() => { try { client.Disconnect(); } catch { } }); });
            ready();
            Task writer = WriteInput(shell);
            try
            {
                byte[] buffer = new byte[32768];
                while (!token.IsCancellationRequested)
                {
                    var n = shell.Read(buffer, 0, buffer.Length);
                    if (n == 0) break;
                    await window.WaitAsync(token);
                    Interlocked.Increment(ref unconfirmed);
                    output(Convert.ToBase64String(buffer, 0, n));
                }
            }
            finally
            {
                input.Writer.TryComplete();
                await writer;
            }
            return failure ?? "Сеанс завершён.";
        }
        catch (Exception ex)
        {
            return failure ?? (ex switch
            {
                OperationCanceledException => "Подключение отменено.",
                SshAuthenticationException => "Сервер отклонил вход. Проверьте логин, пароль и разрешение входа по паролю.",
                SshOperationTimeoutException or TimeoutException => "Сервер не ответил вовремя.",
                SocketException { SocketErrorCode: SocketError.HostNotFound } => "Не удалось найти сервер. Проверьте адрес.",
                SocketException { SocketErrorCode: SocketError.ConnectionRefused } => "Сервер отклонил подключение. Проверьте порт SSH.",
                SocketException => "Сервер недоступен. Проверьте адрес и соединение с сетью.",
                _ => "Соединение прервано. Проверьте, что на этом порту работает SSH."
            });
        }
    }
}

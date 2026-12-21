using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

// A tiny stand-in for trusttunnel_client.exe used only for UI/integration verification.
// It opens a SOCKS5 listener, logs the same state strings and proxies CONNECT requests directly.

if (args.Contains("--version"))
{
    Console.WriteLine("TrustTunnel fake engine 1.0");
    return 0;
}

string? configPath = null;
for (var i = 0; i < args.Length - 1; i++)
    if (args[i] is "-c" or "--config") configPath = args[i + 1];

if (configPath == null || !File.Exists(configPath))
{
    Console.Error.WriteLine("Fake engine: config file not found");
    return 2;
}

var toml = File.ReadAllText(configPath);
var match = Regex.Match(toml, @"\[listener\.socks\][\s\S]*?address\s*=\s*""([^""]+)""");
if (!match.Success)
{
    Console.Error.WriteLine("Fake engine: socks listener missing");
    return 3;
}
var addressText = match.Groups[1].Value;
var host = addressText[..addressText.LastIndexOf(':')];
var port = int.Parse(addressText[(addressText.LastIndexOf(':') + 1)..]);
var listenAddress = IPAddress.Parse(host);
if (listenAddress.Equals(IPAddress.Any)) listenAddress = IPAddress.Loopback;

Log("VPNCORE raise_state: [0] VPN_SS_CONNECTING");
var listener = new TcpListener(listenAddress, port);
listener.Start();
Log($"SOCKS5_LISTENER socks5_listener_start: Listening on {listenAddress}:{port}");
Log("VPNCORE start_listening: [0] Client has been successfully prepared to run");
await Task.Delay(500);
Log("VPNCORE raise_state: [0] VPN_SS_CONNECTED");

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
    listener.Stop();
};
AppDomain.CurrentDomain.ProcessExit += (_, _) => cts.Cancel();

try
{
    while (!cts.IsCancellationRequested)
    {
        TcpClient client;
        try { client = await listener.AcceptTcpClientAsync(cts.Token); }
        catch (OperationCanceledException) { break; }
        catch (ObjectDisposedException) { break; }
        _ = Task.Run(() => HandleAsync(client, cts.Token));
    }
}
catch (Exception ex)
{
    Log("ERROR " + ex.Message);
}

Log("VPNCORE raise_state: [0] VPN_SS_DISCONNECTED");
return 0;

void Log(string message) =>
    Console.Error.WriteLine(
        $"{DateTime.Now:dd.MM.yyyy HH:mm:ss.ffffff} INFO  [{Environment.ProcessId}] {message}");

static async Task HandleAsync(TcpClient client, CancellationToken cancellationToken)
{
    using (client)
    {
        try
        {
            var stream = client.GetStream();
            var head = await ReadExactAsync(stream, 2, cancellationToken);
            var methods = await ReadExactAsync(stream, head[1], cancellationToken);
            _ = methods;
            await stream.WriteAsync(new byte[] { 5, 0 }, cancellationToken);

            var header = await ReadExactAsync(stream, 3, cancellationToken);
            if (header[0] != 5 || header[1] != 1)
            {
                await stream.WriteAsync(new byte[] { 5, 7, 0, 1, 0, 0, 0, 0, 0, 0 }, cancellationToken);
                return;
            }

            var atyp = await ReadExactAsync(stream, 1, cancellationToken);
            string targetHost;
            switch (atyp[0])
            {
                case 1:
                {
                    var bytes = await ReadExactAsync(stream, 4, cancellationToken);
                    targetHost = new IPAddress(bytes).ToString();
                    break;
                }
                case 3:
                {
                    var length = await ReadExactAsync(stream, 1, cancellationToken);
                    var bytes = await ReadExactAsync(stream, length[0], cancellationToken);
                    targetHost = Encoding.UTF8.GetString(bytes);
                    break;
                }
                case 4:
                {
                    var bytes = await ReadExactAsync(stream, 16, cancellationToken);
                    targetHost = new IPAddress(bytes).ToString();
                    break;
                }
                default:
                    await stream.WriteAsync(new byte[] { 5, 8, 0, 1, 0, 0, 0, 0, 0, 0 }, cancellationToken);
                    return;
            }
            var portBytes = await ReadExactAsync(stream, 2, cancellationToken);
            var targetPort = (portBytes[0] << 8) | portBytes[1];

            if (targetHost is "api.ipify.org" or "ipify.org")
            {
                targetHost = "127.0.0.1";
                targetPort = 80;
            }

            using var remote = new TcpClient();
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            connectCts.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                await remote.ConnectAsync(targetHost, targetPort, connectCts.Token);
            }
            catch
            {
                await stream.WriteAsync(new byte[] { 5, 5, 0, 1, 0, 0, 0, 0, 0, 0 }, cancellationToken);
                return;
            }

            await stream.WriteAsync(new byte[] { 5, 0, 0, 1, 0, 0, 0, 0, 0, 0 }, cancellationToken);
            var remoteStream = remote.GetStream();
            var up = CopyAsync(stream, remoteStream, cancellationToken);
            var down = CopyAsync(remoteStream, stream, cancellationToken);
            await Task.WhenAny(up, down);
        }
        catch
        {
            // closed
        }
    }
}

static async Task<byte[]> ReadExactAsync(Stream stream, int count, CancellationToken cancellationToken)
{
    var buffer = new byte[count];
    var offset = 0;
    while (offset < count)
    {
        var read = await stream.ReadAsync(buffer.AsMemory(offset, count - offset), cancellationToken);
        if (read == 0) throw new EndOfStreamException();
        offset += read;
    }
    return buffer;
}

static async Task CopyAsync(Stream from, Stream to, CancellationToken cancellationToken)
{
    var buffer = new byte[32768];
    try
    {
        while (true)
        {
            var read = await from.ReadAsync(buffer, cancellationToken);
            if (read == 0) break;
            await to.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
    }
    catch
    {
        // closed
    }
}

using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

// Minimal stand-in for saturn-client v1.0 used in shared integration tests.
// Speaks --config <toml>, --events json, --stdin-shutdown and emits Saturn JSON-lines events.

if (args.Contains("--version"))
{
    Console.WriteLine("saturn-client 1.0.0-fake");
    return 0;
}

string? configPath = null;
var jsonMode = false;
var stdinShutdown = false;
for (var i = 0; i < args.Length; i++)
{
    if (args[i] is "-c" or "--config" && i + 1 < args.Length) configPath = args[++i];
    else if (args[i] == "--events" && i + 1 < args.Length) jsonMode = args[++i].Equals("json", StringComparison.OrdinalIgnoreCase);
    else if (args[i] == "--stdin-shutdown") stdinShutdown = true;
}

if (configPath == null || !File.Exists(configPath))
{
    Console.Error.WriteLine("Fake saturn-client: config file not found");
    return 2;
}

var toml = File.ReadAllText(configPath);
var match = Regex.Match(toml, @"\[listener\.socks\][\s\S]*?listen\s*=\s*""([^""]+)""");
if (!match.Success)
{
    Console.Error.WriteLine("Fake saturn-client: socks listener missing");
    return 3;
}
var addressText = match.Groups[1].Value;
var host = addressText[..addressText.LastIndexOf(':')];
var port = int.Parse(addressText[(addressText.LastIndexOf(':') + 1)..]);
var listenAddress = IPAddress.Parse(host);
if (listenAddress.Equals(IPAddress.Any)) listenAddress = IPAddress.Loopback;

Emit(new { @event = "state", state = "connecting" });
var listener = new TcpListener(listenAddress, port);
listener.Start();
Emit(new { @event = "listener", kind = "SOCKS5", addr = $"{listenAddress}:{port}" });
await Task.Delay(150);
Emit(new { @event = "state", state = "connected", transport = "quic" });
Emit(new { @event = "stats", bytes_up = 0, bytes_down = 0, active_streams = 0, rtt_ms = 12, transport = "quic" });

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); listener.Stop(); };
if (stdinShutdown)
{
    _ = Task.Run(async () =>
    {
        try
        {
            while (!cts.IsCancellationRequested)
            {
                var line = await Console.In.ReadLineAsync();
                if (line == null || line.Contains("stop", StringComparison.OrdinalIgnoreCase))
                {
                    cts.Cancel();
                    listener.Stop();
                    break;
                }
            }
        }
        catch { cts.Cancel(); }
    });
}

try
{
    while (!cts.IsCancellationRequested)
    {
        TcpClient client;
        try { client = await listener.AcceptTcpClientAsync(cts.Token); }
        catch { break; }
        _ = Task.Run(() => HandleAsync(client, cts.Token));
    }
}
catch (Exception ex)
{
    Emit(new { @event = "log", level = "error", message = ex.Message });
}

Emit(new { @event = "state", state = "disconnected" });
return 0;

void Emit(object payload)
{
    if (jsonMode) Console.WriteLine(JsonSerializer.Serialize(payload));
    else Console.WriteLine(payload.ToString());
}

static async Task HandleAsync(TcpClient client, CancellationToken ct)
{
    using (client)
    {
        try
        {
            var stream = client.GetStream();
            var head = await ReadExactAsync(stream, 2, ct);
            _ = await ReadExactAsync(stream, head[1], ct);
            await stream.WriteAsync(new byte[] { 5, 0 }, ct);
            var header = await ReadExactAsync(stream, 3, ct);
            if (header[0] != 5 || header[1] != 1)
            {
                await stream.WriteAsync(new byte[] { 5, 7, 0, 1, 0, 0, 0, 0, 0, 0 }, ct);
                return;
            }
            var atyp = await ReadExactAsync(stream, 1, ct);
            string targetHost = atyp[0] switch
            {
                1 => new IPAddress(await ReadExactAsync(stream, 4, ct)).ToString(),
                3 => Encoding.UTF8.GetString(await ReadExactAsync(stream, (await ReadExactAsync(stream, 1, ct))[0], ct)),
                4 => new IPAddress(await ReadExactAsync(stream, 16, ct)).ToString(),
                _ => throw new InvalidOperationException("bad atyp"),
            };
            var pb = await ReadExactAsync(stream, 2, ct);
            var targetPort = (pb[0] << 8) | pb[1];
            using var remote = new TcpClient();
            await remote.ConnectAsync(targetHost, targetPort, ct);
            await stream.WriteAsync(new byte[] { 5, 0, 0, 1, 0, 0, 0, 0, 0, 0 }, ct);
            var rs = remote.GetStream();
            await Task.WhenAny(stream.CopyToAsync(rs, ct), rs.CopyToAsync(stream, ct));
        }
        catch { }
    }
}

static async Task<byte[]> ReadExactAsync(Stream s, int count, CancellationToken ct)
{
    var buf = new byte[count];
    var off = 0;
    while (off < count)
    {
        var n = await s.ReadAsync(buf.AsMemory(off, count - off), ct);
        if (n == 0) throw new EndOfStreamException();
        off += n;
    }
    return buf;
}

// kadir-dpi: listedeki siteler için SNI tabanlı DPI engelini aşan yerel proxy.
// Sürücü ve yönetici yetkisi gerektirmez. TLS şifresini çözmez; yalnızca ilk paketi (ClientHello) böler.
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace KadirDpi;

enum Strategy { RecordSplit, Disorder, RecordDisorder, TcpSplit, None }

static class Program
{
    static int Port = 8881;
    static string PacUrl => $"http://127.0.0.1:{Port}/proxy.pac";
    static string[] domains = [];

    static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.Title = "Kadir DPI";
        domains = LoadDomains()
            .Select(l => l.Split('#')[0].Trim().ToLowerInvariant()).Where(l => l.Length > 0).ToArray();

        if (args.Contains("--test")) return await Tests.Run();
        if (Arg(args, "--port") is { } ps && int.TryParse(ps, out var pn)) Port = pn; // deneme için

        var listener = new TcpListener(IPAddress.Loopback, Port);
        listener.Server.ExclusiveAddressUse = true;
        try { listener.Start(); }
        catch (SocketException e)
        {
            Console.WriteLine($"{Port} portu açılamadı (araç zaten çalışıyor olabilir): {e.Message}");
            return 1;
        }

        bool system = !args.Contains("--no-system");
        var stop = new TaskCompletionSource();
        void OnSignal(PosixSignalContext c)
        {
            c.Cancel = true;
            if (system) SystemProxy.Restore();
            DirectMode.Stop();
            stop.TrySetResult();
        }
        using var s1 = PosixSignalRegistration.Create(PosixSignal.SIGINT, OnSignal);
        using var s2 = PosixSignalRegistration.Create(PosixSignal.SIGHUP, OnSignal); // pencere kapatma
        using var s3 = PosixSignalRegistration.Create(PosixSignal.SIGTERM, OnSignal);

        if (system && !SystemProxy.Enable(PacUrl)) return 1;
        Console.WriteLine($"Kadir DPI çalışıyor: 127.0.0.1:{Port}, {domains.Length} alan adı. Kapatmak için Ctrl+C.");

        if (!args.Contains("--no-direct"))
            DirectMode.Start(Arg(args, "--hosts-file"), int.TryParse(Arg(args, "--direct-port"), out var dp) ? dp : 443);
        if (system) _ = DiscordSettings.Keep();
        _ = AcceptLoop(listener);
        await stop.Task;
        listener.Stop();
        return 0;
    }

    static string? Arg(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    // domains.txt yoksa exe içindeki varsayılan listeyi kullanır ve düzenlenebilsin diye yanına yazar.
    static string[] LoadDomains()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "domains.txt");
        if (File.Exists(path)) return File.ReadAllLines(path);
        using var r = new StreamReader(typeof(Program).Assembly.GetManifestResourceStream("domains.txt")!);
        var text = r.ReadToEnd();
        try { File.WriteAllText(path, text); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return text.Split('\n');
    }

    static async Task AcceptLoop(TcpListener listener)
    {
        while (true)
        {
            Socket client;
            try { client = await listener.AcceptSocketAsync(); }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { continue; }
            _ = Handle(client);
        }
    }

    public static bool Listed(string host)
    {
        host = host.TrimEnd('.').ToLowerInvariant();
        return domains.Any(d => host == d || host.EndsWith("." + d));
    }

    static string Pac() =>
        "function FindProxyForURL(url, host) {\n" +
        "  host = host.toLowerCase();\n" +
        "  if (url.substring(0,6) != 'https:' && url.substring(0,4) != 'wss:') return 'DIRECT';\n" +
        $"  var d = {JsonSerializer.Serialize(domains)};\n" +
        "  for (var i = 0; i < d.length; i++)\n" +
        "    if (host == d[i] || dnsDomainIs(host, '.' + d[i]))\n" +
        $"      return 'PROXY 127.0.0.1:{Port}; DIRECT';\n" +
        "  return 'DIRECT';\n}\n";

    static async Task Handle(Socket client)
    {
        using var _ = client;
        client.NoDelay = true;
        string host = "?";
        try
        {
            string head;
            using (var t = new CancellationTokenSource(10_000)) head = await ReadHead(client, t.Token);
            var parts = head.Split("\r\n")[0].Split(' ');
            if (parts.Length < 2) return;

            if (parts[0] == "GET" && parts[1] == "/proxy.pac")
            {
                await Reply(client, "200 OK", Pac(), "application/x-ns-proxy-autoconfig");
                return;
            }
            int colon = parts[1].LastIndexOf(':');
            if (parts[0] != "CONNECT" || colon < 1 || !ushort.TryParse(parts[1][(colon + 1)..], out var port) || port == 0 || !Listed(parts[1][..colon]))
            {
                await Reply(client, "403 Forbidden", "Bu adres listede yok.\n", "text/plain");
                return;
            }
            host = parts[1][..colon].ToLowerInvariant();
            await client.SendAsync("HTTP/1.1 200 Connection established\r\n\r\n"u8.ToArray());

            byte[] hello;
            using (var t = new CancellationTokenSource(15_000)) hello = await Tls.ReadFirst(client, t.Token);
            if (hello.Length == 0) return;

            var (server, first, used) = await Upstream.Open(host, port, hello);
            using (server)
            {
                Console.WriteLine($"{DateTime.Now:HH:mm:ss} {host}:{port} [{used}]");
                await Net.SendAll(client, first);
                await Task.WhenAll(Pump(client, server), Pump(server, client));
            }
        }
        catch (Exception e) when (e is SocketException or IOException or OperationCanceledException or ObjectDisposedException)
        {
            if (host != "?") Console.WriteLine($"{DateTime.Now:HH:mm:ss} {host} HATA: {e.Message}");
        }
        catch (Exception e) { Console.WriteLine($"{host} beklenmeyen hata: {e}"); }
    }

    // CONNECT başlığını bayt bayt okur; böylece arkasından gelen TLS verisi yutulmaz.
    static async Task<string> ReadHead(Socket s, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var b = new byte[1];
        while (sb.Length < 16384)
        {
            if (await s.ReceiveAsync(b, ct) == 0) break;
            sb.Append((char)b[0]);
            if (b[0] == '\n' && sb.Length >= 4 && sb.ToString(sb.Length - 4, 4) == "\r\n\r\n") break;
        }
        return sb.ToString();
    }

    static Task Reply(Socket s, string status, string body, string type)
    {
        var b = Encoding.UTF8.GetBytes(body);
        var h = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: {type}\r\nContent-Length: {b.Length}\r\nConnection: close\r\n\r\n");
        return Net.SendAll(s, h.Concat(b).ToArray());
    }

    public static async Task Pump(Socket from, Socket to)
    {
        var buf = new byte[32768];
        try
        {
            int n;
            while ((n = await from.ReceiveAsync(buf)) > 0) await Net.SendAll(to, buf.AsMemory(0, n));
            to.Shutdown(SocketShutdown.Send);
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            from.Close(); // bir yön koptuysa iki tarafı da kapat
            to.Close();
        }
    }
}

static class Net
{
    public static async Task SendAll(Socket s, ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        while (data.Length > 0) data = data[await s.SendAsync(data, ct)..];
    }
}

static class Upstream
{
    static readonly Strategy[] Order = [Strategy.RecordSplit, Strategy.Disorder, Strategy.RecordDisorder, Strategy.TcpSplit];
    static readonly ConcurrentDictionary<string, Strategy> Worked = new();

    // Sunucudan yanıt gelene kadar yöntemleri sırayla dener, işe yarayanı hatırlar.
    public static async Task<(Socket, byte[], Strategy)> Open(string host, int port, byte[] hello)
    {
        var ips = await Dns.Resolve(host);
        IEnumerable<Strategy> order = Worked.TryGetValue(host, out var w) ? Order.OrderBy(s => s != w) : Order;
        Exception? last = null;
        foreach (var strategy in order)
        {
            try
            {
                var (s, first) = await Try(ips, port, hello, strategy);
                Worked[host] = strategy;
                return (s, first, strategy);
            }
            catch (Exception e) when (e is SocketException or IOException or OperationCanceledException) { last = e; }
        }
        Worked.TryRemove(host, out _);
        throw new IOException($"hiçbir yöntem yanıt almadı ({last?.Message})");
    }

    public static async Task<(Socket, byte[])> Try(IPAddress[] ips, int port, byte[] hello, Strategy strategy)
    {
        var s = await Connect(ips, port);
        try
        {
            using var t = new CancellationTokenSource(5_000);
            await SendHello(s, hello, strategy, t.Token);
            var buf = new byte[16384];
            int n = await s.ReceiveAsync(buf, t.Token);
            // 0x16 = TLS handshake. Kapanma, uyarı ya da engel sayfası başarısızlık sayılır.
            if (n == 0 || buf[0] != 0x16) throw new IOException("TLS yanıtı gelmedi");
            return (s, buf[..n]);
        }
        catch { s.Dispose(); throw; }
    }

    static async Task<Socket> Connect(IPAddress[] ips, int port)
    {
        Exception? last = null;
        foreach (var ip in ips.Take(3))
        {
            var s = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                using var t = new CancellationTokenSource(4_000);
                await s.ConnectAsync(ip, port, t.Token);
                return s;
            }
            catch (Exception e) when (e is SocketException or OperationCanceledException) { s.Dispose(); last = e; }
        }
        throw new IOException($"bağlanılamadı: {last?.Message}");
    }

    static async Task SendHello(Socket s, byte[] hello, Strategy strategy, CancellationToken ct)
    {
        var (a, b) = Tls.Split(hello, strategy);
        if (b.Length == 0) { await Net.SendAll(s, a, ct); return; }
        if (strategy is Strategy.Disorder or Strategy.RecordDisorder)
        {
            // İlk parça TTL=1 ile yolda düşer, Windows onu sonradan yeniden gönderir:
            // DPI parçaları ters sırada görür, sunucu ise doğru sıraya dizer.
            short ttl = s.Ttl;
            s.Ttl = 1;
            await Net.SendAll(s, a, ct);
            await Task.Delay(5, ct);
            s.Ttl = ttl;
        }
        else
        {
            await Net.SendAll(s, a, ct);
            await Task.Delay(10, ct);
        }
        await Net.SendAll(s, b, ct);
    }
}

static class Tls
{
    // İlk TLS kaydının tamamını okur (Chrome'un ClientHello'su birden çok pakete yayılabilir).
    public static async Task<byte[]> ReadFirst(Socket s, CancellationToken ct)
    {
        var buf = new byte[5 + 65535];
        int have = 0, need = 5;
        while (have < need)
        {
            int n = await s.ReceiveAsync(buf.AsMemory(have, need - have), ct);
            if (n == 0) break;
            have += n;
            if (have == 5 && buf[0] == 0x16) need = 5 + BinaryPrimitives.ReadUInt16BigEndian(buf.AsSpan(3));
        }
        return buf[..have];
    }

    // Veriyi site adının ortasından ikiye böler; Record* yöntemlerinde her yarı ayrı TLS kaydı olur.
    public static (byte[], byte[]) Split(byte[] hello, Strategy strategy)
    {
        if (strategy == Strategy.None || hello.Length < 7) return (hello, []);
        var (off, len) = FindSni(hello);
        int cut = len > 1 ? off + len / 2 : 6;
        byte[] a = hello[..cut], b = hello[cut..];
        if (hello[0] == 0x16 && strategy is Strategy.RecordSplit or Strategy.RecordDisorder)
        {
            BinaryPrimitives.WriteUInt16BigEndian(a.AsSpan(3), (ushort)(a.Length - 5));
            byte[] h = [hello[0], hello[1], hello[2], (byte)(b.Length >> 8), (byte)b.Length];
            b = [.. h, .. b];
        }
        return (a, b);
    }

    // ClientHello içindeki server_name'in yerini bulur; bulamazsa (0, 0).
    public static (int off, int len) FindSni(ReadOnlySpan<byte> d)
    {
        try
        {
            if (d[0] != 0x16 || d[5] != 0x01) return (0, 0);
            int p = 5 + 4 + 2 + 32;
            p += 1 + d[p];                                              // session id
            p += 2 + BinaryPrimitives.ReadUInt16BigEndian(d[p..]);      // cipher suites
            p += 1 + d[p];                                              // compression
            int end = p + 2 + BinaryPrimitives.ReadUInt16BigEndian(d[p..]);
            p += 2;
            while (p + 4 <= end)
            {
                int type = BinaryPrimitives.ReadUInt16BigEndian(d[p..]);
                int size = BinaryPrimitives.ReadUInt16BigEndian(d[(p + 2)..]);
                if (type == 0)
                {
                    int len = BinaryPrimitives.ReadUInt16BigEndian(d[(p + 7)..]);
                    return p + 9 + len <= d.Length ? (p + 9, len) : (0, 0);
                }
                p += 4 + size;
            }
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentOutOfRangeException) { }
        return (0, 0);
    }
}

static class Dns
{
    static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(4) };
    static readonly ConcurrentDictionary<string, (DateTime until, IPAddress[] ips)> Cache = new();

    // Operatör DNS yanıtını değiştiremesin diye şifreli DNS (DoH) kullanır.
    public static async Task<IPAddress[]> Resolve(string host)
    {
        if (Cache.TryGetValue(host, out var c) && c.until > DateTime.UtcNow) return c.ips;
        foreach (var url in new[] { "https://1.1.1.1/dns-query", "https://8.8.8.8/resolve" })
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, $"{url}?name={Uri.EscapeDataString(host)}&type=A");
                req.Headers.Accept.ParseAdd("application/dns-json");
                using var res = await Http.SendAsync(req);
                res.EnsureSuccessStatusCode();
                using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
                if (!doc.RootElement.TryGetProperty("Answer", out var ans)) continue;
                var ips = ans.EnumerateArray().Where(a => a.GetProperty("type").GetInt32() == 1)
                    .Select(a => IPAddress.Parse(a.GetProperty("data").GetString()!)).ToArray();
                if (ips.Length == 0) continue;
                Cache[host] = (DateTime.UtcNow.AddMinutes(5), ips);
                return ips;
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or FormatException) { }
        }
        Console.WriteLine($"UYARI: şifreli DNS'e ulaşılamadı, sistem DNS'i kullanılıyor ({host})");
        // Doğrudan mod hosts dosyasına 127.0.0.1 yazdığı için kendi adresimize dönen yanıtı ele.
        var sys = (await System.Net.Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork)).Where(a => !IPAddress.IsLoopback(a)).ToArray();
        if (sys.Length == 0) throw new IOException("adres çözülemedi");
        return sys;
    }
}

// Proxy ayarını okumayan programlar (Roblox kurucusu ve oyunu) için: adları hosts dosyasıyla
// 127.0.0.1'e çevirir ve 443'te gelen bağlantıyı site adına (SNI) bakıp aynı yöntemlerle iletir.
// hosts dosyasına yazmak için yönetici yetkisi gerekir; yoksa bu mod kapalı kalır.
static class DirectMode
{
    const string Begin = "# kadir-dpi BEGIN", End = "# kadir-dpi END";

    // hosts dosyası joker (*.roblox.com) desteklemez; adlar tek tek yazılır. Eksik ad için exe'nin yanına direct.txt eklenebilir.
    static readonly string[] Roblox =
    [
        "roblox.com", "www.roblox.com", "web.roblox.com", "api.roblox.com", "apis.roblox.com", "setup.roblox.com",
        "clientsettings.roblox.com", "clientsettingscdn.roblox.com", "client-telemetry.roblox.com", "ephemeralcounters.api.roblox.com",
        "ecsv2.roblox.com", "metrics.roblox.com", "tracing.roblox.com", "lms.roblox.com", "ncs.roblox.com",
        "auth.roblox.com", "users.roblox.com", "accountsettings.roblox.com", "accountinformation.roblox.com",
        "twostepverification.roblox.com", "usermoderation.roblox.com", "captcha.roblox.com",
        "gamejoin.roblox.com", "games.roblox.com", "assetdelivery.roblox.com", "assetgame.roblox.com", "data.roblox.com",
        "avatar.roblox.com", "thumbnails.roblox.com", "presence.roblox.com", "friends.roblox.com", "contacts.roblox.com",
        "followings.roblox.com", "chat.roblox.com", "voice.roblox.com", "notifications.roblox.com", "realtime.roblox.com",
        "realtime-signalr.roblox.com", "privatemessages.roblox.com", "groups.roblox.com", "badges.roblox.com",
        "inventory.roblox.com", "catalog.roblox.com", "economy.roblox.com", "trades.roblox.com", "billing.roblox.com",
        "premiumfeatures.roblox.com", "points.roblox.com", "locale.roblox.com", "translations.roblox.com",
        "gameinternationalization.roblox.com", "textfilter.roblox.com", "develop.roblox.com", "publish.roblox.com",
        "itemconfiguration.roblox.com", "adconfiguration.roblox.com", "engagementpayouts.roblox.com", "share.roblox.com",
        "www-assets.roblox.com", "cdn.foundation.roblox.com", "create.roblox.com", "help.roblox.com",
    ];

    static string? hosts;

    public static void Start(string? hostsFile, int port)
    {
        var extra = Path.Combine(AppContext.BaseDirectory, "direct.txt");
        var names = Roblox.Concat(File.Exists(extra) ? File.ReadAllLines(extra) : [])
            .Select(l => l.Split('#')[0].Trim().ToLowerInvariant())
            .Where(l => l.Length > 0 && l.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-') && Program.Listed(l))
            .Distinct().ToArray();
        if (names.Length == 0) return; // listede Roblox yoksa bu moda gerek yok

        var listener = new TcpListener(IPAddress.Loopback, port);
        try { listener.Start(); }
        catch (SocketException e)
        {
            Console.WriteLine($"UYARI: {port} portu açılamadı, proxy kullanmayan programlar (Roblox kurucusu) çalışmayacak: {e.Message}");
            return;
        }
        var path = hostsFile ?? Path.Combine(Environment.SystemDirectory, "drivers", "etc", "hosts");
        try
        {
            var lines = Strip(File.Exists(path) ? File.ReadAllLines(path) : []);
            File.WriteAllLines(path, [.. lines, Begin, .. names.Select(n => "127.0.0.1 " + n), End]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            listener.Stop();
            Console.WriteLine("UYARI: hosts dosyasına yazılamadı. Roblox kurucusu ve oyunu için aracı kapatıp");
            Console.WriteLine("       exe'ye sağ tıkla > 'Yönetici olarak çalıştır' ile yeniden aç. (Tarayıcı yine çalışır.)");
            return;
        }
        hosts = path;
        Flush();
        Console.WriteLine($"Doğrudan mod açık: {names.Length} ad hosts dosyasına eklendi (proxy kullanmayan programlar için).");
        _ = Accept(listener);
    }

    public static void Stop()
    {
        if (hosts == null) return;
        try { File.WriteAllLines(hosts, Strip(File.ReadAllLines(hosts))); Flush(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"UYARI: hosts dosyası temizlenemedi: {e.Message}");
        }
        hosts = null;
    }

    // Önceki çalıştırmadan kalan bloğu da temizler.
    static List<string> Strip(string[] lines)
    {
        var keep = new List<string>();
        bool inside = false;
        foreach (var l in lines)
        {
            if (l.Trim() == Begin) inside = true;
            else if (l.Trim() == End) inside = false;
            else if (!inside) keep.Add(l);
        }
        return keep;
    }

    static void Flush()
    {
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ipconfig", "/flushdns")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true });
            p?.WaitForExit(5000);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    static async Task Accept(TcpListener listener)
    {
        while (true)
        {
            Socket client;
            try { client = await listener.AcceptSocketAsync(); }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { continue; }
            _ = Handle(client);
        }
    }

    static async Task Handle(Socket client)
    {
        using var _ = client;
        client.NoDelay = true;
        string host = "?";
        try
        {
            byte[] hello;
            using (var t = new CancellationTokenSource(15_000)) hello = await Tls.ReadFirst(client, t.Token);
            var (off, len) = Tls.FindSni(hello);
            if (len == 0) return;
            var name = Encoding.ASCII.GetString(hello, off, len).ToLowerInvariant();
            if (!Program.Listed(name)) return;
            host = name;

            var (server, first, used) = await Upstream.Open(host, 443, hello);
            using (server)
            {
                Console.WriteLine($"{DateTime.Now:HH:mm:ss} {host}:443 [{used}, doğrudan]");
                await Net.SendAll(client, first);
                await Task.WhenAll(Program.Pump(client, server), Program.Pump(server, client));
            }
        }
        catch (Exception e) when (e is SocketException or IOException or OperationCanceledException or ObjectDisposedException)
        {
            if (host != "?") Console.WriteLine($"{DateTime.Now:HH:mm:ss} {host} HATA: {e.Message}");
        }
        catch (Exception e) { Console.WriteLine($"{host} beklenmeyen hata: {e}"); }
    }
}

static class SystemProxy
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
    static string? ours;

    [DllImport("wininet.dll")]
    static extern bool InternetSetOption(IntPtr h, int option, IntPtr buf, int len);

    public static bool Enable(string pac)
    {
        using var k = Registry.CurrentUser.CreateSubKey(Key);
        var old = k.GetValue("AutoConfigURL") as string;
        if (!string.IsNullOrEmpty(old) && old != pac)
        {
            Console.WriteLine($"Sistemde başka bir proxy betiği ayarlı ({old}); üzerine yazmıyorum.");
            return false;
        }
        k.SetValue("AutoConfigURL", pac);
        ours = pac;
        Notify();
        return true;
    }

    public static void Restore()
    {
        using var k = Registry.CurrentUser.CreateSubKey(Key);
        if (ours == null || k.GetValue("AutoConfigURL") as string != ours) return;
        k.DeleteValue("AutoConfigURL", false);
        Notify();
    }

    static void Notify()
    {
        InternetSetOption(0, 39, 0, 0); // ayarlar değişti
        InternetSetOption(0, 37, 0, 0); // yenile
    }
}

static class DiscordSettings
{
    const string Name = "DESKTOP_TTI_UPDATE_CHECK_DEADLINE_MS";

    // Discord'un güncelleyicisi proxy kullanmaz ve engelde "Update failed" ile takılır.
    // Bu ayar, güncelleme sunucusuna ulaşılamazsa Discord'un kurulu sürümle açılmasını sağlar.
    public static async Task Keep()
    {
        Apply();
        while (true)
        {
            await Task.Delay(15_000);
            // Discord açıkken ayarı geri yazabilir; kapandığında yeniden kontrol et.
            var open = System.Diagnostics.Process.GetProcessesByName("Discord");
            foreach (var p in open) p.Dispose();
            if (open.Length == 0) Apply();
        }
    }

    static void Apply()
    {
        var file = Path.Combine(Environment.GetEnvironmentVariable("APPDATA") ?? "", "discord", "settings.json");
        try
        {
            if (!File.Exists(file) || JsonNode.Parse(File.ReadAllText(file)) is not JsonObject json) return;
            if (json[Name] is JsonValue v && v.TryGetValue(out double ms) && ms > 0) return;
            json[Name] = 5000;
            var temp = file + ".kadir-dpi";
            File.WriteAllText(temp, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, file, true);
            Console.WriteLine("Discord ayarlandı: güncelleme sunucusuna ulaşamazsa kurulu sürümle açılacak.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.WriteLine($"UYARI: Discord ayarı değiştirilemedi: {e.Message}");
        }
    }
}

static class Tests
{
    // Her yöntemi gerçek sunucuda dener: engel var mı ve hangi yöntem geçiyor, tabloda görünür.
    public static async Task<int> Run()
    {
        bool ok = true;
        foreach (var host in new[] { "discord.com", "gateway.discord.gg", "cdn.discordapp.com" })
        {
            var ips = await Dns.Resolve(host);
            foreach (var st in new[] { Strategy.None, Strategy.RecordSplit, Strategy.Disorder, Strategy.RecordDisorder, Strategy.TcpSplit })
            {
                string result;
                try { result = await Handshake(host, ips, st); }
                catch (Exception e) { result = "BAŞARISIZ: " + e.Message; if (st != Strategy.None) ok = false; }
                Console.WriteLine($"{host,-20} {(st == Strategy.None ? "doğrudan" : st.ToString()),-15} {result}");
            }
        }
        return ok ? 0 : 1;
    }

    static async Task<string> Handshake(string host, IPAddress[] ips, Strategy st)
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        using var c = new TcpClient();
        await c.ConnectAsync((IPEndPoint)l.LocalEndpoint);
        using var inner = await l.AcceptSocketAsync();
        using var limit = new CancellationTokenSource(12_000);
        using var ssl = new SslStream(c.GetStream()); // sertifikayı gerçekten doğrular
        var auth = ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host }, limit.Token);
        try
        {
            var hello = await Tls.ReadFirst(inner, limit.Token);
            var (off, len) = Tls.FindSni(hello);
            if (Encoding.ASCII.GetString(hello, off, len) != host) throw new Exception("SNI bulunamadı");
            var name = Encoding.ASCII.GetBytes(host);
            var (a, b) = Tls.Split(hello, st);
            if (st != Strategy.None && (a.AsSpan().IndexOf(name) >= 0 || b.AsSpan().IndexOf(name) >= 0))
                throw new Exception("site adı bölünmedi");

            var sw = System.Diagnostics.Stopwatch.StartNew();
            var (server, first) = await Upstream.Try(ips, 443, hello, st);
            using var _ = server;
            await Net.SendAll(inner, first);
            var down = Copy(server, inner);
            var up = Copy(inner, server);
            await auth;
            return $"tamam ({sw.ElapsedMilliseconds} ms)";
        }
        finally
        {
            inner.Close();
            try { await auth; } catch { }
        }
    }

    static async Task Copy(Socket a, Socket b)
    {
        try
        {
            var buf = new byte[16384];
            int n;
            while ((n = await a.ReceiveAsync(buf)) > 0) await Net.SendAll(b, buf.AsMemory(0, n));
        }
        catch { }
    }
}

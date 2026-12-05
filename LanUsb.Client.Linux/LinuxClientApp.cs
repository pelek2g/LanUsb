using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using LanUsb.Shared;

namespace LanUsb.Client.Linux;

public sealed class DiscoveredServer
{
    public string Key { get; set; } = string.Empty;
    public string HostName { get; set; } = string.Empty;
    public string PrimaryIp { get; set; } = string.Empty;
    public bool IsManual { get; set; }
    public bool AllowRemoteBind { get; set; }
    public int ControlPort { get; set; } = LanUsbConstants.ControlTcpPort;
    public List<UsbDeviceInfo> Devices { get; set; } = new();
    public DateTime LastSeenUtc { get; set; } = DateTime.UtcNow;
}

public sealed record DeviceEntry(
    int Index,
    DiscoveredServer Server,
    UsbDeviceInfo Device,
    AttachedPortInfo? AttachedPort);

public sealed class LinuxClientApp : IDisposable
{
    private readonly LinuxClientSettings _settings = LinuxClientSettings.Load();
    private readonly ConcurrentDictionary<string, DiscoveredServer> _servers = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _logs = new();
    private readonly object _logLock = new();
    private readonly CancellationTokenSource _cts = new();

    private List<AttachedPortInfo> _attachedPorts = new();
    private List<DeviceEntry> _lastEntries = new();
    private bool _usbipInstalled;
    private bool _vhciLoaded;
    private DateTime _lastAutoConnectAttempt = DateTime.MinValue;

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
    }

    public async Task RunInteractiveAsync()
    {
        Console.OutputEncoding = Encoding.UTF8;
        Log("Uruchomiono LanUsb Client dla systemu Linux.");

        if (!Environment.IsPrivilegedProcess)
            Log("[Uwaga] Brak uprawnień root. Uruchom z 'sudo ./lanusb-client' lub skonfiguruj sudo bez hasła dla usbip/modprobe.");

        var udpTask = Task.Run(() => ListenUdpBeaconsAsync(_cts.Token), _cts.Token);
        var refreshTask = Task.Run(() => BackgroundRefreshLoopAsync(_cts.Token), _cts.Token);

        await RefreshOnceAsync();
        RenderDashboard();

        while (!_cts.IsCancellationRequested)
        {
            Console.Write("\n\x1b[36mlanusb>\x1b[0m ");
            var input = Console.ReadLine();
            if (input == null) break;

            var trimmed = input.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                RenderDashboard();
                continue;
            }

            var parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var cmd = parts[0].ToLowerInvariant();
            var arg = parts.Length > 1 ? parts[1] : null;

            switch (cmd)
            {
                case "q":
                case "quit":
                case "exit":
                    _cts.Cancel();
                    break;

                case "r":
                case "refresh":
                    await RefreshOnceAsync();
                    RenderDashboard();
                    break;

                case "s":
                case "scan":
                    await ScanLocalSubnetAsync();
                    await RefreshOnceAsync();
                    RenderDashboard();
                    break;

                case "m":
                case "modprobe":
                    var modRes = await LinuxUsbipCli.EnsureVhciLoadedAsync(_cts.Token);
                    Log(modRes.Success ? "OK: Moduł vhci-hcd załadowany." : $"Błąd modprobe: {modRes.CombinedOutput}");
                    await RefreshOnceAsync();
                    RenderDashboard();
                    break;

                case "+":
                case "add":
                    if (string.IsNullOrWhiteSpace(arg))
                        Log("Użycie: + <adres_ip>");
                    else
                        await AddManualServerAsync(arg);
                    RenderDashboard();
                    break;

                case "-":
                case "del":
                case "remove":
                    if (string.IsNullOrWhiteSpace(arg))
                        Log("Użycie: - <adres_ip>");
                    else
                        RemoveManualServer(arg);
                    RenderDashboard();
                    break;

                case "a":
                case "attach":
                    if (!int.TryParse(arg, out var attachIdx))
                        Log("Użycie: a <numer_urządzenia>");
                    else
                        await AttachByIndexAsync(attachIdx);
                    RenderDashboard();
                    break;

                case "d":
                case "detach":
                    if (!int.TryParse(arg, out var detachNum))
                        Log("Użycie: d <numer_urządzenia>");
                    else
                        await DetachByIndexOrPortAsync(detachNum);
                    RenderDashboard();
                    break;

                case "t":
                case "auto":
                    if (!int.TryParse(arg, out var autoIdx))
                        Log("Użycie: t <numer_urządzenia>");
                    else
                        ToggleAutoConnect(autoIdx);
                    RenderDashboard();
                    break;

                case "h":
                case "help":
                case "?":
                    PrintInteractiveHelp();
                    break;

                default:
                    Log($"Nieznane polecenie: '{trimmed}'. Wpisz 'h' aby zobaczyć pomoc.");
                    RenderDashboard();
                    break;
            }
        }

        _cts.Cancel();
        try { await Task.WhenAll(udpTask, refreshTask); } catch { }
    }

    public async Task<int> RunDaemonAsync()
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.WriteLine("[LanUsb Daemon] Uruchamianie klienta w trybie auto-łącz...");

        if (!Environment.IsPrivilegedProcess)
            Console.WriteLine("[LanUsb Daemon] Uwaga: zalecane uruchomienie jako root (sudo) dla automatycznego attach.");

        var modRes = await LinuxUsbipCli.EnsureVhciLoadedAsync(_cts.Token);
        if (!modRes.Success && !LinuxUsbipCli.IsVhciLoaded())
            Console.WriteLine($"[LanUsb Daemon] Ostrzeżenie vhci-hcd: {modRes.CombinedOutput}");

        ConsoleCancelEventHandler cancelHandler = (_, e) =>
        {
            e.Cancel = true;
            _cts.Cancel();
        };
        Console.CancelKeyPress += cancelHandler;

        var udpTask = Task.Run(() => ListenUdpBeaconsAsync(_cts.Token), _cts.Token);

        while (!_cts.IsCancellationRequested)
        {
            await RefreshOnceAsync();
            try { await Task.Delay(3000, _cts.Token); } catch { break; }
        }

        Console.CancelKeyPress -= cancelHandler;
        try { await udpTask; } catch { }
        return 0;
    }

    public async Task<int> RunListOnceAsync(bool scanFirst, string? extraServerIp)
    {
        if (!string.IsNullOrWhiteSpace(extraServerIp))
            await AddManualServerAsync(extraServerIp);

        if (scanFirst)
            await ScanLocalSubnetAsync();

        using var listenCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        var udpTask = Task.Run(() => ListenUdpBeaconsAsync(listenCts.Token), listenCts.Token);

        // Wait briefly for UDP beacons
        await Task.Delay(2500, _cts.Token);
        listenCts.Cancel();
        try { await udpTask; } catch { }

        await RefreshOnceAsync();
        RenderDashboard(clearScreen: false);
        return 0;
    }

    public async Task<int> RunAttachDirectAsync(string host, string busId)
    {
        var resp = await NetworkHelper.SendControlRequestAsync(
            host,
            LanUsbConstants.ControlTcpPort,
            new ControlRequest { Action = "list" },
            2500,
            _cts.Token);

        if (resp.Success && resp.Devices != null)
        {
            var target = resp.Devices.FirstOrDefault(d => string.Equals(d.BusId, busId, StringComparison.OrdinalIgnoreCase));
            if (target != null && target.State == UsbDeviceState.NotShared)
            {
                Console.WriteLine($"Wysyłanie zdalnego BIND do {host} dla {busId}...");
                var bindResp = await NetworkHelper.SendControlRequestAsync(
                    host,
                    LanUsbConstants.ControlTcpPort,
                    new ControlRequest { Action = "bind", BusId = busId },
                    5000,
                    _cts.Token);

                if (!bindResp.Success)
                {
                    Console.Error.WriteLine($"Zdalne BIND nie powiodło się: {bindResp.Message}");
                    return 1;
                }
            }
        }

        Console.WriteLine($"Podłączanie {busId} z {host}...");
        var res = await LinuxUsbipCli.AttachAsync(host, busId, _cts.Token);
        bool ok = res.Success || res.CombinedOutput.Contains("attached", StringComparison.OrdinalIgnoreCase);
        Console.WriteLine(ok ? $"OK: Urządzenie {busId} podłączone." : $"Błąd attach: {res.CombinedOutput}");
        return ok ? 0 : 1;
    }

    public async Task<int> RunDetachDirectAsync(int port)
    {
        var res = await LinuxUsbipCli.DetachAsync(port, _cts.Token);
        bool ok = res.Success || res.CombinedOutput.Contains("detached", StringComparison.OrdinalIgnoreCase);
        Console.WriteLine(ok ? $"OK: Odłączono port {port}." : $"Błąd detach: {res.CombinedOutput}");
        return ok ? 0 : 1;
    }

    public async Task<int> RunShowPortsAsync()
    {
        var ports = await LinuxUsbipCli.GetAttachedPortsAsync(_cts.Token);
        if (ports.Count == 0)
        {
            Console.WriteLine("Brak podłączonych zdalnych urządzeń USB/IP.");
            return 0;
        }

        foreach (var p in ports)
            Console.WriteLine($"Port {p.Port:00}: {p.RemoteHost} / {p.BusId}  {p.Description}");
        return 0;
    }

    private async Task ListenUdpBeaconsAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            UdpClient? udp = null;
            try
            {
                udp = new UdpClient();
                try { udp.Client.ExclusiveAddressUse = false; } catch { }
                udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                udp.EnableBroadcast = true;
                udp.Client.Bind(new IPEndPoint(IPAddress.Any, LanUsbConstants.DiscoveryUdpPort));
                Log($"[Sieć] Nasłuchiwanie rozgłoszeń serwerów UDP {LanUsbConstants.DiscoveryUdpPort} aktywne.");

                while (!ct.IsCancellationRequested)
                {
                    try
                    {
                        var result = await udp.ReceiveAsync(ct);
                        var json = Encoding.UTF8.GetString(result.Buffer);
                        var beacon = JsonSerializer.Deserialize<ServerBeacon>(json, NetworkHelper.JsonOptions);
                        if (beacon == null || beacon.Magic != LanUsbConstants.ProtocolMagic)
                            continue;

                        var remoteIp = result.RemoteEndPoint.Address.ToString();
                        var key = string.IsNullOrWhiteSpace(beacon.ServerId) ? remoteIp : beacon.ServerId;

                        _servers.AddOrUpdate(
                            key,
                            _ => new DiscoveredServer
                            {
                                Key = key,
                                HostName = beacon.HostName,
                                PrimaryIp = remoteIp,
                                AllowRemoteBind = beacon.AllowRemoteBind,
                                ControlPort = beacon.ControlPort,
                                Devices = beacon.Devices,
                                LastSeenUtc = DateTime.UtcNow
                            },
                            (_, existing) =>
                            {
                                existing.HostName = beacon.HostName;
                                existing.PrimaryIp = remoteIp;
                                existing.AllowRemoteBind = beacon.AllowRemoteBind;
                                existing.ControlPort = beacon.ControlPort;
                                existing.Devices = beacon.Devices;
                                existing.LastSeenUtc = DateTime.UtcNow;
                                return existing;
                            });
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch
                    {
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log($"[UDP] Port {LanUsbConstants.DiscoveryUdpPort} niedostępny: {ex.Message}. Ponowna próba za 5s...");
                try { await Task.Delay(5000, ct); } catch { break; }
            }
            finally
            {
                try { udp?.Dispose(); } catch { }
            }
        }
    }

    private async Task BackgroundRefreshLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(3000, ct); } catch { break; }
            await RefreshOnceAsync();
        }
    }

    private async Task RefreshOnceAsync()
    {
        _usbipInstalled = LinuxUsbipCli.FindUsbipPath() != null;
        _vhciLoaded = LinuxUsbipCli.IsVhciLoaded();
        _attachedPorts = _usbipInstalled
            ? await LinuxUsbipCli.GetAttachedPortsAsync(_cts.Token)
            : new List<AttachedPortInfo>();

        foreach (var ip in _settings.ManualServers.ToList())
        {
            var resp = await NetworkHelper.SendControlRequestAsync(
                ip,
                LanUsbConstants.ControlTcpPort,
                new ControlRequest { Action = "list" },
                2000,
                _cts.Token);

            List<UsbDeviceInfo> devs;
            bool allowRemote = false;
            if (resp.Success && resp.Devices != null)
            {
                devs = resp.Devices;
                allowRemote = true;
            }
            else
            {
                var (_, _, rawDevs) = await LinuxUsbipCli.ListRemoteAsync(ip, _cts.Token);
                devs = rawDevs;
            }

            var key = "manual:" + ip;
            _servers.AddOrUpdate(
                key,
                _ => new DiscoveredServer
                {
                    Key = key,
                    HostName = ip,
                    PrimaryIp = ip,
                    IsManual = true,
                    AllowRemoteBind = allowRemote,
                    Devices = devs,
                    LastSeenUtc = DateTime.UtcNow
                },
                (_, existing) =>
                {
                    existing.Devices = devs;
                    existing.AllowRemoteBind = allowRemote;
                    existing.LastSeenUtc = DateTime.UtcNow;
                    return existing;
                });
        }

        var cutoff = DateTime.UtcNow.AddSeconds(-12);
        foreach (var kv in _servers.ToArray())
        {
            if (!kv.Value.IsManual && kv.Value.LastSeenUtc < cutoff)
                _servers.TryRemove(kv.Key, out _);
        }

        if (_usbipInstalled)
            await RunAutoConnectPassAsync();
    }

    private async Task RunAutoConnectPassAsync()
    {
        if ((DateTime.UtcNow - _lastAutoConnectAttempt).TotalSeconds < 6)
            return;

        foreach (var srv in _servers.Values)
        {
            foreach (var dev in srv.Devices)
            {
                var autoKey = LinuxClientSettings.MakeAutoKey(srv.PrimaryIp, dev.VidPid);
                if (!_settings.AutoConnectKeys.Contains(autoKey))
                    continue;

                bool alreadyAttached = _attachedPorts.Any(p =>
                    string.Equals(p.RemoteHost, srv.PrimaryIp, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(p.BusId, dev.BusId, StringComparison.OrdinalIgnoreCase));

                if (alreadyAttached)
                    continue;

                _lastAutoConnectAttempt = DateTime.UtcNow;

                if (dev.State == UsbDeviceState.NotShared && srv.AllowRemoteBind)
                {
                    await NetworkHelper.SendControlRequestAsync(
                        srv.PrimaryIp,
                        srv.ControlPort,
                        new ControlRequest { Action = "bind", BusId = dev.BusId },
                        4000,
                        _cts.Token);
                }

                var res = await LinuxUsbipCli.AttachAsync(srv.PrimaryIp, dev.BusId, _cts.Token);
                if (res.Success || res.CombinedOutput.Contains("attached", StringComparison.OrdinalIgnoreCase))
                    Log($"[Auto-łącz] Podłączono {dev.Description} ({srv.PrimaryIp}/{dev.BusId}).");
                else
                    Log($"[Auto-łącz] Błąd podłączania {dev.BusId}: {res.CombinedOutput}");
            }
        }
    }

    private async Task AttachByIndexAsync(int index)
    {
        var entry = _lastEntries.FirstOrDefault(e => e.Index == index);
        if (entry == null)
        {
            Log($"Nie znaleziono urządzenia o numerze [{index}].");
            return;
        }

        if (!_usbipInstalled)
        {
            Log("Brak narzędzia 'usbip'. Zainstaluj je przez: sudo apt install linux-tools-generic (lub uruchom install-linux.sh).");
            return;
        }

        if (entry.Device.State == UsbDeviceState.NotShared)
        {
            if (!entry.Server.AllowRemoteBind)
            {
                Log($"Urządzenie {entry.Device.BusId} nie jest udostępnione na serwerze i serwer blokuje zdalne BIND.");
                return;
            }

            Log($"Wysyłanie zdalnego BIND do {entry.Server.PrimaryIp} dla {entry.Device.BusId}...");
            var bindResp = await NetworkHelper.SendControlRequestAsync(
                entry.Server.PrimaryIp,
                entry.Server.ControlPort,
                new ControlRequest { Action = "bind", BusId = entry.Device.BusId },
                5000,
                _cts.Token);

            if (!bindResp.Success)
            {
                Log($"Zdalne BIND nie powiodło się: {bindResp.Message}");
                return;
            }
        }

        Log($"Podłączanie {entry.Device.Description} ({entry.Server.PrimaryIp} / {entry.Device.BusId})...");
        var res = await LinuxUsbipCli.AttachAsync(entry.Server.PrimaryIp, entry.Device.BusId, _cts.Token);
        bool ok = res.Success || res.CombinedOutput.Contains("attached", StringComparison.OrdinalIgnoreCase);
        Log(ok
            ? $"OK: Zamontowano {entry.Device.Description} w systemie Linux!"
            : $"Błąd attach: {res.CombinedOutput}");

        await RefreshOnceAsync();
    }

    private async Task DetachByIndexOrPortAsync(int num)
    {
        var entry = _lastEntries.FirstOrDefault(e => e.Index == num);
        int port = entry?.AttachedPort?.Port ?? num;

        Log($"Odłączanie portu {port}...");
        var res = await LinuxUsbipCli.DetachAsync(port, _cts.Token);
        bool ok = res.Success || res.CombinedOutput.Contains("detached", StringComparison.OrdinalIgnoreCase);
        Log(ok ? $"OK: Odłączono port {port}." : $"Błąd detach: {res.CombinedOutput}");
        await RefreshOnceAsync();
    }

    private void ToggleAutoConnect(int index)
    {
        var entry = _lastEntries.FirstOrDefault(e => e.Index == index);
        if (entry == null)
        {
            Log($"Nie znaleziono urządzenia o numerze [{index}].");
            return;
        }

        var key = LinuxClientSettings.MakeAutoKey(entry.Server.PrimaryIp, entry.Device.VidPid);
        if (_settings.AutoConnectKeys.Contains(key))
        {
            _settings.AutoConnectKeys.Remove(key);
            Log($"Wyłączono Auto-łącz dla {entry.Device.Description}.");
        }
        else
        {
            _settings.AutoConnectKeys.Add(key);
            Log($"Włączono Auto-łącz dla {entry.Device.Description}.");
        }
        _settings.Save();
    }

    private async Task AddManualServerAsync(string ip)
    {
        ip = ip.Trim();
        if (!_settings.ManualServers.Contains(ip, StringComparer.OrdinalIgnoreCase))
        {
            _settings.ManualServers.Add(ip);
            _settings.Save();
            Log($"Dodano serwer ręczny: {ip}");
        }
        await RefreshOnceAsync();
    }

    private void RemoveManualServer(string ip)
    {
        ip = ip.Trim();
        _settings.ManualServers.RemoveAll(s => string.Equals(s, ip, StringComparison.OrdinalIgnoreCase));
        _servers.TryRemove("manual:" + ip, out _);
        _settings.Save();
        Log($"Usunięto serwer ręczny: {ip}");
    }

    private async Task ScanLocalSubnetAsync()
    {
        var localIps = NetworkHelper.GetLocalLanIPv4Addresses();
        if (localIps.Count == 0)
        {
            Log("[Skaner LAN] Brak aktywnych kart sieciowych IPv4.");
            return;
        }

        Log($"[Skaner LAN] Skanowanie podsieci dla: {string.Join(", ", localIps)}...");
        var found = new ConcurrentBag<string>();
        var candidates = new List<string>();

        foreach (var localIp in localIps)
        {
            var parts = localIp.Split('.');
            if (parts.Length != 4) continue;
            var prefix = $"{parts[0]}.{parts[1]}.{parts[2]}.";
            for (int i = 1; i <= 254; i++)
            {
                var ip = prefix + i;
                if (ip != localIp) candidates.Add(ip);
            }
        }

        using var sem = new SemaphoreSlim(48);
        var tasks = candidates.Distinct().Select(async ip =>
        {
            await sem.WaitAsync(_cts.Token);
            try
            {
                if (await IsPortOpenAsync(ip, LanUsbConstants.ControlTcpPort, 300, _cts.Token) ||
                    await IsPortOpenAsync(ip, LanUsbConstants.UsbipTcpPort, 300, _cts.Token))
                {
                    found.Add(ip);
                }
            }
            catch { }
            finally { sem.Release(); }
        });

        await Task.WhenAll(tasks);

        if (found.IsEmpty)
        {
            Log("[Skaner LAN] Nie znaleziono serwerów na portach 32401/3240.");
            return;
        }

        foreach (var ip in found.Distinct())
        {
            if (!_settings.ManualServers.Contains(ip, StringComparer.OrdinalIgnoreCase))
                _settings.ManualServers.Add(ip);
            Log($"[Skaner LAN] Znaleziono serwer: {ip}");
        }
        _settings.Save();
    }

    private static async Task<bool> IsPortOpenAsync(string host, int port, int timeoutMs, CancellationToken ct)
    {
        using var tcp = new TcpClient();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeoutMs);
        try
        {
            await tcp.ConnectAsync(host, port, timeoutCts.Token);
            return tcp.Connected;
        }
        catch
        {
            return false;
        }
    }

    private void RenderDashboard(bool clearScreen = true)
    {
        if (clearScreen && !Console.IsOutputRedirected)
            Console.Write("\x1b[2J\x1b[H");

        Console.WriteLine("\x1b[1;36m╔══════════════════════════════════════════════════════════════════════╗\x1b[0m");
        Console.WriteLine("\x1b[1;36m║\x1b[0m  \x1b[1;37mLanUsb Client for Linux\x1b[0m \x1b[90mv1.0.1 (USB/IP Open Source)\x1b[0m              \x1b[1;36m║\x1b[0m");
        Console.WriteLine("\x1b[1;36m╚══════════════════════════════════════════════════════════════════════╝\x1b[0m");

        var usbipText = _usbipInstalled ? "\x1b[32mOK\x1b[0m" : "\x1b[31mBRAK (uruchom install-linux.sh)\x1b[0m";
        var vhciText = _vhciLoaded ? "\x1b[32mZaładowany\x1b[0m" : "\x1b[33mNiezaładowany (wpisz 'm')\x1b[0m";
        var rootText = Environment.IsPrivilegedProcess ? "\x1b[32mroot\x1b[0m" : "\x1b[33mużytkownik (użyje sudo -n)\x1b[0m";
        Console.WriteLine($"  usbip: {usbipText}  |  vhci-hcd: {vhciText}  |  uprawnienia: {rootText}");
        Console.WriteLine();

        var entries = new List<DeviceEntry>();
        int idx = 1;

        var servers = _servers.Values.OrderBy(s => s.HostName).ToList();
        if (servers.Count == 0)
        {
            Console.WriteLine("  \x1b[33mBrak wykrytych serwerów LanUsb w sieci LAN.\x1b[0m");
            Console.WriteLine("  Wpisz \x1b[1ms\x1b[0m aby przeskanować sieć lub \x1b[1m+ <IP>\x1b[0m aby dodać serwer ręcznie.");
        }
        else
        {
            foreach (var srv in servers)
            {
                var mode = srv.IsManual ? "ręczny" : "LAN UDP";
                Console.WriteLine($"  \x1b[1;34mSerwer: {srv.HostName}\x1b[0m ({srv.PrimaryIp}) [{mode}]");

                if (srv.Devices.Count == 0)
                {
                    Console.WriteLine("    \x1b[90m(brak urządzeń USB lub brak odpowiedzi)\x1b[0m");
                    continue;
                }

                foreach (var dev in srv.Devices)
                {
                    var attached = _attachedPorts.FirstOrDefault(p =>
                        string.Equals(p.RemoteHost, srv.PrimaryIp, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(p.BusId, dev.BusId, StringComparison.OrdinalIgnoreCase));

                    entries.Add(new DeviceEntry(idx, srv, dev, attached));

                    var isAuto = _settings.AutoConnectKeys.Contains(LinuxClientSettings.MakeAutoKey(srv.PrimaryIp, dev.VidPid));
                    var autoBadge = isAuto ? " \x1b[35m[AUTO]\x1b[0m" : "";

                    string stateLabel = attached != null
                        ? $"\x1b[32mPodłączone (Port {attached.Port:00})\x1b[0m"
                        : dev.State switch
                        {
                            UsbDeviceState.Shared => "\x1b[36mUdostępnione\x1b[0m",
                            UsbDeviceState.Attached => "\x1b[33mZajęte (inny klient)\x1b[0m",
                            UsbDeviceState.NotShared => "\x1b[90mNieudostępnione\x1b[0m",
                            _ => "\x1b[90mNieznane\x1b[0m"
                        };

                    Console.WriteLine($"    \x1b[1m[{idx,2}]\x1b[0m {dev.BusId,-8} {dev.VidPid,-10} {dev.Description,-34} {stateLabel}{autoBadge}");
                    idx++;
                }
            }
        }

        _lastEntries = entries;

        Console.WriteLine();
        Console.WriteLine("  \x1b[90mPolecenia: [a <nr>] Podłącz | [d <nr>] Odłącz | [t <nr>] Auto-łącz | [s] Skanuj LAN | [+ <IP>] Dodaj | [r] Odśwież | [q] Wyjdź\x1b[0m");

        lock (_logLock)
        {
            if (_logs.Count > 0)
            {
                Console.WriteLine("\n  \x1b[90mOstatnie zdarzenia:\x1b[0m");
                foreach (var line in _logs.TakeLast(5))
                    Console.WriteLine($"    \x1b[90m{line}\x1b[0m");
            }
        }
    }

    private static void PrintInteractiveHelp()
    {
        Console.WriteLine("\nDostępne polecenia:");
        Console.WriteLine("  a <nr>       - Podłącz urządzenie o numerze <nr> (wysyła też zdalne BIND jeśli trzeba)");
        Console.WriteLine("  d <nr>       - Odłącz urządzenie o numerze <nr> (lub podaj numer portu USB/IP)");
        Console.WriteLine("  t <nr>       - Włącz/wyłącz Auto-łącz dla urządzenia <nr>");
        Console.WriteLine("  s            - Skanuj lokalną podsieć /24 w poszukiwaniu serwerów");
        Console.WriteLine("  + <IP>       - Dodaj serwer ręcznie po adresie IP");
        Console.WriteLine("  - <IP>       - Usuń serwer ręczny");
        Console.WriteLine("  m            - Załaduj moduł jądra vhci-hcd (modprobe vhci-hcd)");
        Console.WriteLine("  r            - Odśwież listę serwerów i urządzeń");
        Console.WriteLine("  q            - Wyjdź");
    }

    private void Log(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        lock (_logLock)
        {
            _logs.Add(line);
            if (_logs.Count > 100)
                _logs.RemoveAt(0);
        }
    }
}

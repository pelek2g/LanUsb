using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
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

public sealed class DeviceRowViewModel
{
    public required DiscoveredServer Server { get; init; }
    public required UsbDeviceInfo Device { get; init; }
    public AttachedPortInfo? AttachedPort { get; init; }

    public string BusId => Device.BusId;
    public string VidPid => Device.VidPid;
    public string Description => Device.Description;
    public string ServerDisplay => Server.HostName == Server.PrimaryIp
        ? Server.PrimaryIp
        : $"{Server.HostName} ({Server.PrimaryIp})";
    public string Icon => GetIcon(Device.Description, Device.VidPid);
    public bool IsAutoConnect { get; init; }
    public string AutoBadge => "⭐ Auto-łącz włączone";
    public string StatusText { get; init; } = string.Empty;
    public IBrush StatusBg { get; init; } = Brushes.Gray;
    public IBrush StatusFg { get; init; } = Brushes.White;

    private static string GetIcon(string desc, string vidPid)
    {
        var t = (desc + " " + vidPid).ToLowerInvariant();
        if (t.Contains("stream deck") || t.Contains("0fd9:") || t.Contains("gamepad") || t.Contains("joystick")) return "🎛️";
        if (t.Contains("camera") || t.Contains("cam") || t.Contains("c920") || t.Contains("video")) return "📷";
        if (t.Contains("audio") || t.Contains("arctis") || t.Contains("mic") || t.Contains("headset")) return "🎙️";
        if (t.Contains("wlan") || t.Contains("wifi") || t.Contains("bluetooth") || t.Contains("802.11")) return "📶";
        if (t.Contains("storage") || t.Contains("disk") || t.Contains("flash") || t.Contains("seagate")) return "💾";
        if (t.Contains("keyboard") || t.Contains("mouse") || t.Contains("hid")) return "⌨️";
        return "🔌";
    }
}

public partial class MainWindow : Window
{
    private readonly LinuxClientSettings _settings = LinuxClientSettings.Load();
    private readonly ConcurrentDictionary<string, DiscoveredServer> _servers = new(StringComparer.OrdinalIgnoreCase);
    private readonly ObservableCollection<DeviceRowViewModel> _rows = new();
    private readonly List<string> _logs = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly DispatcherTimer _timer;

    private List<AttachedPortInfo> _attachedPorts = new();
    private bool _usbipInstalled;
    private bool _vhciLoaded;
    private bool _isTickBusy;
    private DateTime _lastAutoConnectAttempt = DateTime.MinValue;

    public MainWindow()
    {
        InitializeComponent();
        LvDevices.ItemsSource = _rows;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _timer.Tick += async (_, _) => await RefreshLoopTickAsync();

        Opened += async (_, _) =>
        {
            Log("Uruchomiono LanUsb Client GUI dla systemu Linux.");
            _ = Task.Run(() => ListenUdpBeaconsAsync(_cts.Token), _cts.Token);
            await RefreshLoopTickAsync();
            _timer.Start();
        };

        Closed += (_, _) =>
        {
            _timer.Stop();
            _cts.Cancel();
            _cts.Dispose();
        };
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
                Log($"[Sieć] Nasłuchiwanie serwerów LAN na UDP {LanUsbConstants.DiscoveryUdpPort} aktywne.");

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

                        Dispatcher.UIThread.Post(UpdateUi);
                    }
                    catch (OperationCanceledException) { break; }
                    catch { }
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                Log($"[UDP] Port {LanUsbConstants.DiscoveryUdpPort} zajęty/zablokowany: {ex.Message}. Ponowna próba za 5s...");
                try { await Task.Delay(5000, ct); } catch { break; }
            }
            finally
            {
                try { udp?.Dispose(); } catch { }
            }
        }
    }

    private async Task RefreshLoopTickAsync()
    {
        if (_isTickBusy) return;
        _isTickBusy = true;
        try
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

            UpdateUi();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log($"Błąd odświeżania: {ex.Message}");
        }
        finally
        {
            _isTickBusy = false;
        }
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

                if (alreadyAttached) continue;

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

    private void UpdateUi()
    {
        TxtUsbipStatus.Text = _usbipInstalled ? "usbip: OK" : "usbip: BRAK";
        BadgeUsbip.Background = Brush.Parse(_usbipInstalled ? "#064E3B" : "#7F1D1D");

        TxtVhciStatus.Text = _vhciLoaded ? "vhci-hcd: Aktywny" : "vhci-hcd: Wyłączony";
        BadgeVhci.Background = Brush.Parse(_vhciLoaded ? "#064E3B" : "#78350F");

        BtnSetupDriver.IsVisible = !_usbipInstalled || !_vhciLoaded;

        var servers = _servers.Values.OrderBy(s => s.HostName).ToList();
        TxtServerCount.Text = $"Wykryte serwery: {servers.Count} | Podłączone porty: {_attachedPorts.Count}";
        TxtStatusSummary.Text = servers.Count == 0
            ? "Brak wykrytych serwerów. Upewnij się, że LanUsb.Server działa i użyj 'Skanuj sieć LAN' lub dodaj IP ręcznie."
            : $"Połączono z {servers.Count} serwerem(ami) w sieci LAN.";

        var selectedKey = (LvDevices.SelectedItem as DeviceRowViewModel) is { } sel
            ? $"{sel.Server.Key}|{sel.BusId}"
            : null;

        _rows.Clear();
        DeviceRowViewModel? toReselect = null;

        foreach (var srv in servers)
        {
            foreach (var dev in srv.Devices)
            {
                var attached = _attachedPorts.FirstOrDefault(p =>
                    string.Equals(p.RemoteHost, srv.PrimaryIp, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(p.BusId, dev.BusId, StringComparison.OrdinalIgnoreCase));

                string statusText;
                string bgHex;
                string fgHex;

                if (attached != null)
                {
                    statusText = $"Podłączone (Port {attached.Port:00})";
                    bgHex = "#064E3B";
                    fgHex = "#34D399";
                }
                else
                {
                    switch (dev.State)
                    {
                        case UsbDeviceState.Shared:
                            statusText = "Udostępnione";
                            bgHex = "#1E3A8A";
                            fgHex = "#93C5FD";
                            break;
                        case UsbDeviceState.Attached:
                            statusText = "Zajęte (inny klient)";
                            bgHex = "#78350F";
                            fgHex = "#FCD34D";
                            break;
                        case UsbDeviceState.NotShared:
                            statusText = "Nieudostępnione";
                            bgHex = "#334155";
                            fgHex = "#CBD5E1";
                            break;
                        default:
                            statusText = "Nieznane";
                            bgHex = "#334155";
                            fgHex = "#94A3B8";
                            break;
                    }
                }

                var vm = new DeviceRowViewModel
                {
                    Server = srv,
                    Device = dev,
                    AttachedPort = attached,
                    IsAutoConnect = _settings.AutoConnectKeys.Contains(LinuxClientSettings.MakeAutoKey(srv.PrimaryIp, dev.VidPid)),
                    StatusText = statusText,
                    StatusBg = Brush.Parse(bgHex),
                    StatusFg = Brush.Parse(fgHex)
                };

                _rows.Add(vm);
                if (selectedKey == $"{srv.Key}|{dev.BusId}")
                    toReselect = vm;
            }
        }

        if (toReselect != null)
            LvDevices.SelectedItem = toReselect;
    }

    private async void OnAttachClick(object? sender, RoutedEventArgs e) => await AttachSelectedAsync();
    private async void OnDetachClick(object? sender, RoutedEventArgs e) => await DetachSelectedAsync();
    private async void OnRefreshClick(object? sender, RoutedEventArgs e) => await RefreshLoopTickAsync();

    private async void OnDeviceDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (LvDevices.SelectedItem is not DeviceRowViewModel row) return;
        if (row.AttachedPort != null)
            await DetachSelectedAsync();
        else
            await AttachSelectedAsync();
    }

    private async Task AttachSelectedAsync()
    {
        if (LvDevices.SelectedItem is not DeviceRowViewModel row) return;

        if (!_usbipInstalled)
        {
            Log("Brak narzędzia usbip. Kliknij 'Konfiguruj USB/IP' na górnym pasku.");
            LogPanel.IsVisible = true;
            return;
        }

        if (row.Device.State == UsbDeviceState.NotShared)
        {
            if (!row.Server.AllowRemoteBind)
            {
                Log($"Urządzenie {row.BusId} nie jest udostępnione na serwerze i serwer blokuje zdalne BIND.");
                return;
            }

            Log($"Wysyłanie zdalnego BIND do {row.Server.PrimaryIp} dla {row.BusId}...");
            var bindResp = await NetworkHelper.SendControlRequestAsync(
                row.Server.PrimaryIp,
                row.Server.ControlPort,
                new ControlRequest { Action = "bind", BusId = row.BusId },
                5000,
                _cts.Token);

            if (!bindResp.Success)
            {
                Log($"Zdalne BIND nie powiodło się: {bindResp.Message}");
                return;
            }
        }

        Log($"Podłączanie {row.Description} ({row.Server.PrimaryIp} / {row.BusId})...");
        var res = await LinuxUsbipCli.AttachAsync(row.Server.PrimaryIp, row.BusId, _cts.Token);
        bool ok = res.Success || res.CombinedOutput.Contains("attached", StringComparison.OrdinalIgnoreCase);
        Log(ok
            ? $"OK: Zamontowano {row.Description} w systemie Linux!"
            : $"Błąd attach: {res.CombinedOutput}");

        await RefreshLoopTickAsync();
    }

    private async Task DetachSelectedAsync()
    {
        if (LvDevices.SelectedItem is not DeviceRowViewModel row || row.AttachedPort == null)
        {
            Log("Wybierz podłączone urządzenie aby je odłączyć.");
            return;
        }

        Log($"Odłączanie portu {row.AttachedPort.Port} ({row.Description})...");
        var res = await LinuxUsbipCli.DetachAsync(row.AttachedPort.Port, _cts.Token);
        bool ok = res.Success || res.CombinedOutput.Contains("detached", StringComparison.OrdinalIgnoreCase);
        Log(ok ? $"OK: Odłączono port {row.AttachedPort.Port}." : $"Błąd detach: {res.CombinedOutput}");
        await RefreshLoopTickAsync();
    }

    private void OnToggleAutoClick(object? sender, RoutedEventArgs e)
    {
        if (LvDevices.SelectedItem is not DeviceRowViewModel row) return;

        var key = LinuxClientSettings.MakeAutoKey(row.Server.PrimaryIp, row.VidPid);
        if (_settings.AutoConnectKeys.Contains(key))
        {
            _settings.AutoConnectKeys.Remove(key);
            Log($"Wyłączono Auto-łącz dla {row.Description}.");
        }
        else
        {
            _settings.AutoConnectKeys.Add(key);
            Log($"Włączono Auto-łącz dla {row.Description}.");
        }
        _settings.Save();
        UpdateUi();
    }

    private async void OnAddServerClick(object? sender, RoutedEventArgs e)
    {
        var ip = (TxtServerIp.Text ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(ip)) return;

        if (!_settings.ManualServers.Contains(ip, StringComparer.OrdinalIgnoreCase))
        {
            _settings.ManualServers.Add(ip);
            _settings.Save();
            Log($"Dodano serwer ręczny: {ip}");
        }
        TxtServerIp.Text = string.Empty;
        await RefreshLoopTickAsync();
    }

    private void OnRemoveServerClick(object? sender, RoutedEventArgs e)
    {
        var ip = (TxtServerIp.Text ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(ip) && LvDevices.SelectedItem is DeviceRowViewModel row)
            ip = row.Server.PrimaryIp;

        if (string.IsNullOrEmpty(ip)) return;

        _settings.ManualServers.RemoveAll(s => string.Equals(s, ip, StringComparison.OrdinalIgnoreCase));
        _servers.TryRemove("manual:" + ip, out _);
        _settings.Save();
        Log($"Usunięto serwer ręczny: {ip}");
        UpdateUi();
    }

    private async void OnScanLanClick(object? sender, RoutedEventArgs e)
    {
        BtnScanLan.IsEnabled = false;
        BtnScanLan.Content = "⏳ Skanowanie...";
        LogPanel.IsVisible = true;

        try
        {
            var localIps = NetworkHelper.GetLocalLanIPv4Addresses();
            if (localIps.Count == 0)
            {
                Log("[Skaner LAN] Brak aktywnych kart IPv4.");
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
            }
            else
            {
                foreach (var ip in found.Distinct())
                {
                    if (!_settings.ManualServers.Contains(ip, StringComparer.OrdinalIgnoreCase))
                        _settings.ManualServers.Add(ip);
                    Log($"[Skaner LAN] Znaleziono serwer: {ip}");
                }
                _settings.Save();
                await RefreshLoopTickAsync();
            }
        }
        finally
        {
            BtnScanLan.IsEnabled = true;
            BtnScanLan.Content = "🔍 Skanuj sieć LAN";
        }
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

    private async void OnSetupDriverClick(object? sender, RoutedEventArgs e)
    {
        BtnSetupDriver.IsEnabled = false;
        LogPanel.IsVisible = true;
        Log("Konfigurowanie USB/IP (modprobe vhci-hcd + sprawdzenie pakietu usbip)...");

        try
        {
            var res = await LinuxUsbipCli.SetupUsbIpGuiAsync(_cts.Token);
            Log(res.Success
                ? "OK: Środowisko USB/IP jest gotowe!"
                : $"Uwaga podczas konfiguracji: {res.CombinedOutput}");
            await RefreshLoopTickAsync();
        }
        finally
        {
            BtnSetupDriver.IsEnabled = true;
        }
    }

    private void OnToggleLogsClick(object? sender, RoutedEventArgs e)
    {
        LogPanel.IsVisible = !LogPanel.IsVisible;
    }

    private void Log(string msg)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {msg}";
        Dispatcher.UIThread.Post(() =>
        {
            _logs.Add(line);
            if (_logs.Count > 120) _logs.RemoveAt(0);
            TxtLogs.Text = string.Join(Environment.NewLine, _logs);
            LogScroll.ScrollToEnd();
        });
    }
}

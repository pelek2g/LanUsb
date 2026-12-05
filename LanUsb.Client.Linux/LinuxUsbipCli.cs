using System.Text.RegularExpressions;
using LanUsb.Shared;

namespace LanUsb.Client.Linux;

public static class LinuxUsbipCli
{
    private static readonly Regex PortHeaderRegex = new(
        @"^Port\s+(\d+):",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex UsbipUriRegex = new(
        @"usbip://([^:/]+)(?::\d+)?/([^\s]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex RemoteBusRowRegex = new(
        @"^\s*(\d+-\d+(?:\.\d+)*)\s*:\s*(.+?)\s*\(([0-9a-fA-F]{4}:[0-9a-fA-F]{4})\)\s*$",
        RegexOptions.Compiled);

    public static string? FindUsbipPath()
    {
        var standard = ProcessRunner.FindExecutable(
            "usbip",
            "/usr/sbin/usbip",
            "/usr/bin/usbip",
            "/sbin/usbip",
            "/bin/usbip",
            "/usr/local/sbin/usbip",
            "/usr/local/bin/usbip");

        if (standard != null)
            return standard;

        return FindLinuxToolsFallbackUsbip();
    }

    private static string? FindLinuxToolsFallbackUsbip()
    {
        try
        {
            const string linuxToolsRoot = "/usr/lib/linux-tools";
            if (!Directory.Exists(linuxToolsRoot))
                return null;

            return Directory.GetDirectories(linuxToolsRoot)
                .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase)
                .Select(d => Path.Combine(d, "usbip"))
                .FirstOrDefault(File.Exists);
        }
        catch
        {
            return null;
        }
    }

    public static bool IsVhciLoaded()
    {
        return Directory.Exists("/sys/devices/platform/vhci_hcd.0") ||
               Directory.Exists("/sys/bus/platform/drivers/vhci_hcd");
    }

    public static async Task<CommandResult> EnsureVhciLoadedAsync(CancellationToken ct = default)
    {
        if (IsVhciLoaded())
            return new CommandResult { Success = true, ExitCode = 0, StdOut = "vhci-hcd jest już załadowany." };

        return await RunPrivilegedAsync("modprobe", "vhci-hcd", 10000, ct).ConfigureAwait(false);
    }

    public static async Task<CommandResult> AttachAsync(string host, string busId, CancellationToken ct = default)
    {
        var exe = FindUsbipPath();
        if (exe == null)
            return new CommandResult { Success = false, ExitCode = -1, StdErr = "Nie znaleziono polecenia 'usbip'. Zainstaluj pakiet usbip / linux-tools." };

        var modRes = await EnsureVhciLoadedAsync(ct).ConfigureAwait(false);
        if (!modRes.Success && !IsVhciLoaded())
            return new CommandResult
            {
                Success = false,
                ExitCode = modRes.ExitCode,
                StdErr = $"Nie udało się załadować modułu jądra vhci-hcd: {modRes.CombinedOutput}"
            };

        return await RunPrivilegedAsync(exe, $"attach -r {host} -b {busId}", 15000, ct).ConfigureAwait(false);
    }

    public static async Task<CommandResult> DetachAsync(int port, CancellationToken ct = default)
    {
        var exe = FindUsbipPath();
        if (exe == null)
            return new CommandResult { Success = false, ExitCode = -1, StdErr = "Nie znaleziono polecenia 'usbip'." };

        return await RunPrivilegedAsync(exe, $"detach -p {port}", 10000, ct).ConfigureAwait(false);
    }

    public static async Task<List<AttachedPortInfo>> GetAttachedPortsAsync(CancellationToken ct = default)
    {
        var list = new List<AttachedPortInfo>();
        var exe = FindUsbipPath();
        if (exe == null)
            return list;

        var res = await ProcessRunner.RunAsync(exe, "port", 8000, ct).ConfigureAwait(false);
        if (!res.Success && string.IsNullOrWhiteSpace(res.StdOut))
            return list;

        AttachedPortInfo? current = null;
        var lines = res.StdOut.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line))
                continue;

            var headerMatch = PortHeaderRegex.Match(line);
            if (headerMatch.Success && int.TryParse(headerMatch.Groups[1].Value, out var portNum))
            {
                current = new AttachedPortInfo { Port = portNum };
                list.Add(current);
                continue;
            }

            if (current == null)
                continue;

            var uriMatch = UsbipUriRegex.Match(line);
            if (uriMatch.Success)
            {
                current.RemoteHost = uriMatch.Groups[1].Value;
                current.BusId = uriMatch.Groups[2].Value;
            }
            else if (string.IsNullOrEmpty(current.Description) && !line.StartsWith("->", StringComparison.Ordinal))
            {
                current.Description = line;
            }
        }

        return list;
    }

    public static async Task<(bool Ok, string? Error, List<UsbDeviceInfo> Devices)> ListRemoteAsync(
        string host,
        CancellationToken ct = default)
    {
        var exe = FindUsbipPath();
        if (exe == null)
            return (false, "Nie znaleziono polecenia 'usbip'.", new List<UsbDeviceInfo>());

        var res = await ProcessRunner.RunAsync(exe, $"list -r {host}", 8000, ct).ConfigureAwait(false);
        if (!res.Success && string.IsNullOrWhiteSpace(res.StdOut))
            return (false, res.CombinedOutput, new List<UsbDeviceInfo>());

        var devices = new List<UsbDeviceInfo>();
        var lines = res.StdOut.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
        foreach (var line in lines)
        {
            var match = RemoteBusRowRegex.Match(line);
            if (!match.Success)
                continue;

            devices.Add(new UsbDeviceInfo
            {
                BusId = match.Groups[1].Value.Trim(),
                Description = match.Groups[2].Value.Trim(),
                VidPid = match.Groups[3].Value.Trim().ToLowerInvariant(),
                State = UsbDeviceState.Shared,
                RawState = "Shared"
            });
        }

        return (true, null, devices);
    }

    public static async Task<CommandResult> SetupUsbIpGuiAsync(CancellationToken ct = default)
    {
        if (FindUsbipPath() == null)
        {
            const string script =
                "if command -v apt-get >/dev/null 2>&1; then " +
                "apt-get update && (apt-get install -y linux-tools-$(uname -r) linux-tools-common linux-tools-generic hwdata || apt-get install -y usbip hwdata); " +
                "elif command -v dnf >/dev/null 2>&1; then dnf install -y usbip || dnf install -y usbip-utils; " +
                "elif command -v pacman >/dev/null 2>&1; then pacman -Sy --noconfirm usbip; " +
                "fi; modprobe vhci-hcd";

            return await RunPrivilegedAsync("/bin/sh", $"-c \"{script}\"", 120000, ct).ConfigureAwait(false);
        }

        return await EnsureVhciLoadedAsync(ct).ConfigureAwait(false);
    }

    private static async Task<CommandResult> RunPrivilegedAsync(
        string fileName,
        string arguments,
        int timeoutMs,
        CancellationToken ct)
    {
        if (Environment.IsPrivilegedProcess)
        {
            var rootRes = await ProcessRunner.RunAsync(fileName, arguments, timeoutMs, ct).ConfigureAwait(false);
            return await RetryLinuxToolsFallbackIfNeededAsync(rootRes, fileName, arguments, timeoutMs, ct).ConfigureAwait(false);
        }

        // Try passwordless sudo first; if it requires a password, use graphical pkexec prompt
        var sudoRes = await ProcessRunner.RunAsync("sudo", $"-n {fileName} {arguments}", timeoutMs, ct).ConfigureAwait(false);
        if (sudoRes.Success)
            return sudoRes;

        var pkexec = ProcessRunner.FindExecutable("pkexec", "/usr/bin/pkexec");
        if (pkexec != null && (sudoRes.CombinedOutput.Contains("password", StringComparison.OrdinalIgnoreCase) || sudoRes.ExitCode == 1))
        {
            var pkRes = await ProcessRunner.RunAsync(pkexec, $"{fileName} {arguments}", Math.Max(timeoutMs, 60000), ct).ConfigureAwait(false);
            return await RetryLinuxToolsFallbackIfNeededAsync(pkRes, fileName, arguments, timeoutMs, ct).ConfigureAwait(false);
        }

        return await RetryLinuxToolsFallbackIfNeededAsync(sudoRes, fileName, arguments, timeoutMs, ct).ConfigureAwait(false);
    }

    private static async Task<CommandResult> RetryLinuxToolsFallbackIfNeededAsync(
        CommandResult res,
        string fileName,
        string arguments,
        int timeoutMs,
        CancellationToken ct)
    {
        // Ubuntu / Linux Mint wrapper (/usr/bin/usbip) can fail if exact kernel version is missing in /usr/lib/linux-tools
        if (!res.Success &&
            res.CombinedOutput.Contains("not found for kernel", StringComparison.OrdinalIgnoreCase))
        {
            var fallback = FindLinuxToolsFallbackUsbip();
            if (fallback != null && !string.Equals(fallback, fileName, StringComparison.Ordinal))
            {
                if (Environment.IsPrivilegedProcess)
                    return await ProcessRunner.RunAsync(fallback, arguments, timeoutMs, ct).ConfigureAwait(false);

                var pkexec = ProcessRunner.FindExecutable("pkexec", "/usr/bin/pkexec");
                if (pkexec != null)
                    return await ProcessRunner.RunAsync(pkexec, $"{fallback} {arguments}", Math.Max(timeoutMs, 60000), ct).ConfigureAwait(false);
            }
        }

        return res;
    }
}

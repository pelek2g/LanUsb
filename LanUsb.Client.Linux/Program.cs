namespace LanUsb.Client.Linux;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        using var app = new LinuxClientApp();

        if (args.Length == 0)
        {
            await app.RunInteractiveAsync();
            return 0;
        }

        switch (args[0].ToLowerInvariant())
        {
            case "-h":
            case "--help":
                PrintCliHelp();
                return 0;

            case "-l":
            case "--list":
                string? ip = args.Length > 2 && args[1] == "--server" ? args[2] : null;
                return await app.RunListOnceAsync(scanFirst: false, extraServerIp: ip);

            case "-s":
            case "--scan":
                return await app.RunListOnceAsync(scanFirst: true, extraServerIp: null);

            case "--server":
                if (args.Length < 2)
                {
                    Console.Error.WriteLine("Użycie: lanusb-client --server <IP>");
                    return 1;
                }
                return await app.RunListOnceAsync(scanFirst: false, extraServerIp: args[1]);

            case "-a":
            case "--attach":
                if (args.Length < 3)
                {
                    Console.Error.WriteLine("Użycie: lanusb-client --attach <IP> <BUSID>");
                    return 1;
                }
                return await app.RunAttachDirectAsync(args[1], args[2]);

            case "-d":
            case "--detach":
                if (args.Length < 2 || !int.TryParse(args[1], out var port))
                {
                    Console.Error.WriteLine("Użycie: lanusb-client --detach <PORT>");
                    return 1;
                }
                return await app.RunDetachDirectAsync(port);

            case "-p":
            case "--ports":
                return await app.RunShowPortsAsync();

            case "--daemon":
                return await app.RunDaemonAsync();

            default:
                Console.Error.WriteLine($"Nieznana opcja: {args[0]}");
                PrintCliHelp();
                return 1;
        }
    }

    private static void PrintCliHelp()
    {
        Console.WriteLine("LanUsb Client for Linux v1.0.1 - Darmowy klient USB-over-LAN (USB/IP)");
        Console.WriteLine();
        Console.WriteLine("Użycie:");
        Console.WriteLine("  sudo lanusb-client                      Tryb interaktywny (TUI)");
        Console.WriteLine("  lanusb-client --list [--server <IP>]    Wykryj serwery i pokaż urządzenia");
        Console.WriteLine("  lanusb-client --scan                    Przeskanuj sieć LAN (/24) i pokaż urządzenia");
        Console.WriteLine("  sudo lanusb-client --attach <IP> <BUS>  Podłącz zdalne urządzenie USB");
        Console.WriteLine("  sudo lanusb-client --detach <PORT>      Odłącz wirtualny port USB/IP");
        Console.WriteLine("  lanusb-client --ports                   Pokaż aktualnie podłączone porty");
        Console.WriteLine("  sudo lanusb-client --daemon             Tryb tła z automatycznym podłączaniem");
    }
}

using System.Diagnostics;
using System.Security.Principal;

namespace LanUsb.Client;

internal static class Program
{
    private static Mutex? _singleInstanceMutex;

    [STAThread]
    static void Main(string[] args)
    {
        // 1. Sprawdzenie i żądanie uprawnień Administratora (wymagane dla sterownika usbip-win2)
        if (!IsAdministrator())
        {
            try
            {
                var exePath = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName;
                if (!string.IsNullOrEmpty(exePath))
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = exePath,
                        UseShellExecute = true,
                        Verb = "runas"
                    };
                    Process.Start(psi);
                    return;
                }
            }
            catch
            {
                // Użytkownik odrzucił monit UAC
            }
        }

        // 2. Obsługa nieobsłużonych wyjątków z zapisem do pliku i dialogiem
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => HandleException(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => HandleException(e.ExceptionObject as Exception);

        // 3. Sprawdzenie pojedynczej instancji
        _singleInstanceMutex = new Mutex(true, "LanUsb.Client.SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            MessageBox.Show(
                "Program LanUsb Client jest już uruchomiony!\n\nSprawdź ikonę programu w zasobniku systemowym (obok zegarka w prawym dolnym rogu).",
                "LanUsb Client",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.Run(new ClientForm());
    }

    private static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private static void HandleException(Exception? ex)
    {
        if (ex == null) return;
        try
        {
            var logPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LanUsb", "client-crash.log");
            var dir = Path.GetDirectoryName(logPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\n\n");
        }
        catch { }

        MessageBox.Show(
            $"Wystąpił nieoczekiwany błąd w aplikacji LanUsb Client:\n\n{ex.Message}\n\nSzczegóły zostały zapisane w logu.",
            "Błąd LanUsb Client",
            MessageBoxButtons.OK,
            MessageBoxIcon.Error);
    }
}

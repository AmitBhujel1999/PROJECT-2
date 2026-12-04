using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using Accounting.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.Web.WebView2.Core;

namespace Accounting.Desktop;

/// <summary>
/// The desktop program: starts the built-in server (the same API and web screens the Android app
/// uses) and shows those screens in its own window. One program per company file; starting it again
/// brings the open window to the front.
/// </summary>
public partial class App : Application
{
    public const int DefaultPort = 4173;
    private WebApplication? _server;
    private Mutex? _single;
    private EventWaitHandle? _showSignal;
    private string[] _args = [];

    /// <summary>True while closing to start again (after a restore): no "Quit?" question.</summary>
    public static bool Restarting { get; private set; }

    /// <summary>Where the window loads the screens from.</summary>
    public static Uri Home { get; private set; } = null!;

    /// <summary>Address to type in the phone app, or null when the phone cannot connect (no network, --local-only).</summary>
    public static string? PhoneAddress { get; private set; }

    public static CoreWebView2Environment WebEnvironment { get; private set; } = null!;

    /// <summary>%LOCALAPPDATA%\Accounting: company files, window position and the browser engine's data.</summary>
    public static string DataFolder
    {
        get
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Mero Lekhapal");
            Directory.CreateDirectory(folder);
            return folder;
        }
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _args = e.Args;
        var file = Path.GetFullPath(Arg(e.Args, "--file") ?? Path.Combine(DataFolder, "company.db"));
        var port = int.TryParse(Arg(e.Args, "--port"), out var p) ? p : DefaultPort;
        var localOnly = e.Args.Contains("--local-only");

        if (!TakeOver(file))
        {
            Shutdown();
            return;
        }

        var web = Path.Combine(AppContext.BaseDirectory, "web");
        while (true)
        {
            try
            {
                _server = ApiServer.Build(new ServerOptions(file, web, [$"http://{(localOnly ? "127.0.0.1" : "0.0.0.0")}:{port}"],
                    Cloud: Accounting.Server.Cloud.CloudConfig.MeroLekhapal, PickFolder: PickFolder, Restart: Restart));
                await _server.StartAsync();
                break;
            }
            catch (Exception ex) when (PortProblem(ex) is { } socket)
            {
                await DisposeServer();
                var next = PortProblemChoice(port, socket);
                if (next is null)
                {
                    Shutdown(1);
                    return;
                }
                port = next.Value;
            }
            catch (Exception ex)
            {
                Fail($"The company file could not be opened:\n{file}\n\n{ex.Message}");
                return;
            }
        }
        Home = new Uri($"http://127.0.0.1:{port}/");
        PhoneAddress = localOnly ? null : LanAddress() is { } ip ? $"http://{ip}:{port}" : null;

        try
        {
            // No touchpad "rubber band" scrolling past the edges of the screens.
            var options = new CoreWebView2EnvironmentOptions("--disable-features=ElasticOverscroll");
            WebEnvironment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(DataFolder, "WebView2"), options);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            const string download = "https://go.microsoft.com/fwlink/p/?LinkId=2124703";
            if (MessageBox.Show("Mero Lekhapal needs the Microsoft Edge WebView2 Runtime, which is missing on this computer.\n\n" +
                                "Open the Microsoft download page now?", "Mero Lekhapal", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                OpenExternal(new Uri(download));
            Shutdown(1);
            return;
        }

        var window = new WebWindow(Home);
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            // Long enough for the closing backup to a slow drive.
            _server?.StopAsync().Wait(TimeSpan.FromSeconds(20));
        }
        catch (AggregateException)
        {
            // Closing anyway.
        }
        _showSignal?.Dispose();
        _single?.Dispose();
        if (Restarting && Environment.ProcessPath is { } exe)
        {
            var start = new ProcessStartInfo(exe) { UseShellExecute = false };
            foreach (var arg in _args)
                start.ArgumentList.Add(arg);
            Process.Start(start);
        }
        base.OnExit(e);
    }

    /// <summary>Windows' folder chooser, on the window's thread (the server asks from its own).</summary>
    private string? PickFolder(string? current) => Dispatcher.Invoke(() =>
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose where to keep the backups" };
        if (current is not null && Directory.Exists(current))
            dialog.InitialDirectory = current;
        return dialog.ShowDialog(MainWindow) == true ? dialog.FolderName : null;
    });

    private void Restart() => Dispatcher.BeginInvoke(() =>
    {
        Restarting = true;
        Shutdown();
    });

    /// <summary>
    /// True when this is the only program open on the file. Otherwise it asks the open one to show
    /// its window and returns false.
    /// </summary>
    private bool TakeOver(string file)
    {
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(file.ToLowerInvariant())))[..16];
        _single = new Mutex(true, $"Local\\Accounting-{id}", out var first);
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, $"Local\\Accounting-show-{id}");
        if (!first)
        {
            _showSignal.Set();
            return false;
        }
        var signal = _showSignal;
        new Thread(() =>
        {
            while (true)
            {
                try
                {
                    signal.WaitOne();
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                Dispatcher.BeginInvoke(() => (MainWindow as WebWindow)?.BringToFront());
            }
        }) { IsBackground = true, Name = "Show window" }.Start();
        return true;
    }

    private async Task DisposeServer()
    {
        if (_server is null)
            return;
        try
        {
            await _server.DisposeAsync();
        }
        catch (Exception)
        {
            // Never started; nothing to close.
        }
        _server = null;
    }

    /// <summary>The socket error when the server could not listen on its port (in use, or blocked by Windows).</summary>
    private static SocketException? PortProblem(Exception ex)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            if (e is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse or SocketError.AccessDenied } s)
                return s;
            if (e is AggregateException agg && agg.InnerExceptions.Select(PortProblem).FirstOrDefault(x => x is not null) is { } inner)
                return inner;
        }
        return null;
    }

    /// <summary>
    /// Explains why the port cannot be used and asks what to do. Returns the port to try next,
    /// or null to quit.
    /// </summary>
    private static int? PortProblemChoice(int port, SocketException socket)
    {
        var other = FreePort(port);
        var otherText = other is null ? "" : $"\n\nNo = start on port {other} this time only. The phone app must then use the new address shown in the window title.";
        if (socket.SocketErrorCode == SocketError.AccessDenied)
        {
            // Windows (Hyper-V, WSL, Docker) can reserve a block of ports at start-up that includes ours.
            var answer = MessageBox.Show(
                $"Windows has reserved port {port} for its own use (this happens with Hyper-V, WSL or Docker), " +
                "so Mero Lekhapal cannot start. Your company data is safe.\n\n" +
                "Yes = fix Windows now (asks for administrator permission, then Mero Lekhapal starts normally)." +
                otherText + "\n\nCancel = close.",
                "Mero Lekhapal", other is null ? MessageBoxButton.OKCancel : MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
            if (answer is MessageBoxResult.Yes or MessageBoxResult.OK)
                return FixReservedPorts() ? port : null;
            return answer == MessageBoxResult.No ? other : null;
        }

        if (other is null)
        {
            MessageBox.Show($"Another program is already using port {port}, so Mero Lekhapal cannot start. Your company data is safe.\n\n" +
                            "Close that program and open Mero Lekhapal again.", "Mero Lekhapal", MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
        return MessageBox.Show(
            $"Another program is already using port {port}, so Mero Lekhapal cannot start there. Your company data is safe.\n\n" +
            $"Start on port {other} this time? The phone app must then use the new address shown in the window title.\n\n" +
            "(Or choose No, close the other program and open Mero Lekhapal again.)",
            "Mero Lekhapal", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes ? other : null;
    }

    /// <summary>A port this program can listen on, near the usual one or well away from Windows' reserved blocks.</summary>
    private static int? FreePort(int busy)
    {
        int[] candidates = [.. Enumerable.Range(busy + 1, 6), 8473, 14173, 24173, 34173];
        foreach (var candidate in candidates.Where(c => c is > 0 and < 65536))
        {
            try
            {
                var listener = new TcpListener(System.Net.IPAddress.Any, candidate);
                listener.Start();
                listener.Stop();
                return candidate;
            }
            catch (SocketException)
            {
                // Taken or reserved; try the next one.
            }
        }
        return null;
    }

    /// <summary>
    /// Moves Windows' automatic port range above 49152 (the Windows default) and restarts the NAT service,
    /// which frees the block it had reserved. Runs as administrator; true when it finished.
    /// </summary>
    private static bool FixReservedPorts()
    {
        const string script =
            "netsh int ipv4 set dynamic tcp start=49152 num=16384; " +
            "netsh int ipv6 set dynamic tcp start=49152 num=16384; " +
            "net stop winnat; net start winnat";
        try
        {
            var start = new ProcessStartInfo("powershell.exe", $"-NoProfile -WindowStyle Hidden -Command \"{script}\"")
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var process = Process.Start(start);
            process?.WaitForExit(60_000);
            return process is { HasExited: true };
        }
        catch (System.ComponentModel.Win32Exception)
        {
            MessageBox.Show("Administrator permission was not given, so Windows was not changed.", "Mero Lekhapal",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }
    }

    private void Fail(string message)
    {
        MessageBox.Show(message, "Mero Lekhapal", MessageBoxButton.OK, MessageBoxImage.Error);
        Shutdown(1);
    }

    /// <summary>This computer's address on the local network (Wi-Fi or cable), for the phone app.</summary>
    private static string? LanAddress()
    {
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .Select(n => n.GetIPProperties())
            .Where(ip => ip.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork))
            .SelectMany(ip => ip.UnicastAddresses)
            .Select(a => a.Address)
            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)?.ToString();
    }

    public static void OpenExternal(Uri uri)
    {
        if (uri.Scheme is "http" or "https" or "mailto" or "tel")
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }

    private static string? Arg(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}

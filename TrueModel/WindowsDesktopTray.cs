using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace TrueModel;

internal sealed class WindowsDesktopTray : IDisposable
{
    private const string WindowClassName = "TrueModel.DesktopTray";
    private const uint TrayMessage = 0x8001;
    private const uint CloseTrayMessage = 0x8002;
    private const uint WmClose = 0x0010;
    private const uint WmCommand = 0x0111;
    private const uint WmContextMenu = 0x007b;
    private const uint WmEndSession = 0x0016;
    private const uint WmLeftButtonDoubleClick = 0x0203;
    private const uint WmRightButtonUp = 0x0205;
    private const uint WmTimer = 0x0113;
    private const uint NinKeySelect = 0x0401;
    private const uint NimAdd = 0;
    private const uint NimDelete = 2;
    private const uint NimSetVersion = 4;
    private const uint OpenBrowser = 1;
    private const uint OpenData = 2;
    private const uint Exit = 3;
    private const uint RetryIconTimer = 1;

    private readonly string dataDirectory;
    private readonly Mutex instance;
    private readonly EventWaitHandle activation;
    private Thread? thread;
    private nint window;

    private WindowsDesktopTray(string dataDirectory, Mutex instance, EventWaitHandle activation)
    {
        this.dataDirectory = dataDirectory;
        this.instance = instance;
        this.activation = activation;
    }

    public static bool IsAvailable => OperatingSystem.IsWindows() && Environment.UserInteractive && FindWindow("Shell_TrayWnd", null) != 0;

    public static WindowsDesktopTray? TryAcquire(string dataDirectory)
    {
        // Scope the instance to the same Windows session and data directory.
        var normalizedPath = Path.TrimEndingDirectorySeparator(dataDirectory).ToUpperInvariant();
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalizedPath)));
        var name = $@"Local\TrueModel.Desktop.{key}";
        // Create the signal first so a second launch can request activation during startup.
        var activation = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Activate");
        try
        {
            var instance = new Mutex(false, name, out var created);
            if (created) return new WindowsDesktopTray(dataDirectory, instance, activation);
            using (instance) activation.Set();
        }
        catch
        {
            activation.Dispose();
            throw;
        }
        activation.Dispose();
        return null;
    }

    public void Start(string url, IHostApplicationLifetime lifetime, ILogger logger, bool openBrowser)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        thread = new Thread(() => Run(url, lifetime, logger, openBrowser, started))
        {
            IsBackground = true,
            Name = "TrueModel Windows tray"
        };
        thread.Start();
        started.Task.GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        if (thread is { IsAlive: true })
        {
            var hwnd = Volatile.Read(ref window);
            if (hwnd != 0) PostMessage(hwnd, CloseTrayMessage, 0, 0);
            thread.Join();
        }

        instance.Dispose();
        activation.Dispose();
    }

    public static void AttachParentConsole()
    {
        const int standardInput = -10;
        Span<nint> redirected = stackalloc nint[3];
        for (var i = 0; i < redirected.Length; i++)
        {
            var handle = GetStdHandle(standardInput - i);
            redirected[i] = GetFileType(handle) != 0 && !GetConsoleMode(handle, out _) ? handle : 0;
        }

        if (redirected[0] != 0 && redirected[1] != 0 && redirected[2] != 0) return;
        if (!AttachConsole(uint.MaxValue)) return;

        // Keep any explicitly redirected streams alongside handles from the parent console.
        for (var i = 0; i < redirected.Length; i++)
            if (redirected[i] != 0) SetStdHandle(standardInput - i, redirected[i]);
    }

    public static void ShowStartupError(Exception error) => ShowError(0, "TrueModel 启动失败。", error);

    private void Run(string url, IHostApplicationLifetime lifetime, ILogger logger, bool openBrowser, TaskCompletionSource started)
    {
        nint module = 0;
        nint icon = 0;
        var ownsIcon = false;
        var registeredClass = false;
        var iconData = new NotifyIconData();
        var iconPresent = false;
        var version4 = false;
        var retries = 0;
        uint taskbarCreated = 0;
        RegisteredWaitHandle? activationWait = null;
        WindowProcedure procedure = HandleMessage;
        try
        {
            module = GetModuleHandle(null);
            icon = LoadImage(0, Path.Combine(AppContext.BaseDirectory, "wwwroot", "favicon.ico"), 1, 0, 0, 0x0050);
            ownsIcon = icon != 0;
            if (!ownsIcon) icon = LoadIcon(0, 32512); // IDI_APPLICATION
            iconData = new NotifyIconData
            {
                Size = (uint)Marshal.SizeOf<NotifyIconData>(),
                Id = 1,
                Flags = 0x0087, // NIF_MESSAGE, NIF_ICON, NIF_TIP, NIF_SHOWTIP
                Callback = TrayMessage,
                Icon = icon,
                Tooltip = "TrueModel",
                Info = string.Empty,
                InfoTitle = string.Empty,
                Version = 4
            };

            taskbarCreated = RegisterWindowMessage("TaskbarCreated");
            if (taskbarCreated == 0) throw new Win32Exception();
            var windowClass = new WindowClass { Instance = module, ClassName = WindowClassName, Procedure = procedure };
            if (RegisterClass(ref windowClass) == 0) throw new Win32Exception();
            registeredClass = true;

            var hwnd = CreateWindowEx(0, WindowClassName, WindowClassName, 0, 0, 0, 0, 0, 0, 0, module, 0);
            if (hwnd == 0) throw new Win32Exception();
            Volatile.Write(ref window, hwnd);
            iconData.Window = hwnd;
            if (!AddIcon()) throw new InvalidOperationException("无法添加通知区域图标。");

            var activateOnStart = activation.WaitOne(0);
            activationWait = ThreadPool.RegisterWaitForSingleObject(activation,
                (_, _) => PostMessage(hwnd, WmCommand, OpenBrowser, 0), null, Timeout.Infinite, false);
            if (openBrowser || activateOnStart) PostMessage(hwnd, WmCommand, OpenBrowser, 0);
            started.SetResult();

            int result;
            while ((result = GetMessage(out var message, 0, 0, 0)) > 0)
            {
                TranslateMessage(in message);
                DispatchMessage(in message);
            }
            if (result < 0) throw new Win32Exception();
        }
        catch (Exception error)
        {
            if (!started.TrySetException(error))
            {
                logger.LogError(error, "The TrueModel notification area became unavailable.");
                ShowError(window, "TrueModel 的通知区域图标已停止工作。", error);
                lifetime.StopApplication();
            }
        }
        finally
        {
            activationWait?.Unregister(null);
            if (iconPresent) ShellNotifyIcon(NimDelete, ref iconData);
            var hwnd = Interlocked.Exchange(ref window, 0);
            if (hwnd != 0) DestroyWindow(hwnd);
            if (registeredClass) UnregisterClass(WindowClassName, module);
            if (ownsIcon) DestroyIcon(icon);
            GC.KeepAlive(procedure);
        }

        bool AddIcon()
        {
            iconPresent = ShellNotifyIcon(NimAdd, ref iconData);
            if (iconPresent) version4 = ShellNotifyIcon(NimSetVersion, ref iconData);
            return iconPresent;
        }

        nint HandleMessage(nint hwnd, uint message, nuint wParam, nint lParam)
        {
            if (message == taskbarCreated && iconData.Window != 0)
            {
                KillTimer(hwnd, RetryIconTimer);
                if (iconPresent) ShellNotifyIcon(NimDelete, ref iconData);
                if (!AddIcon())
                {
                    retries = 0;
                    if (SetTimer(hwnd, RetryIconTimer, 500, 0) == 0) StopForMissingIcon(hwnd);
                }
                return 0;
            }

            switch (message)
            {
                case TrayMessage:
                    var mouseEvent = (uint)lParam & 0xffff;
                    if (mouseEvent is WmLeftButtonDoubleClick or NinKeySelect) HandleCommand(hwnd, OpenBrowser);
                    if (mouseEvent == WmContextMenu && version4)
                        HandleCommand(hwnd, ShowMenu(hwnd, (short)wParam, (short)(wParam >> 16)));
                    if (mouseEvent == WmRightButtonUp && !version4 && GetCursorPos(out var cursor))
                        HandleCommand(hwnd, ShowMenu(hwnd, cursor.X, cursor.Y));
                    return 0;
                case WmCommand:
                    HandleCommand(hwnd, (uint)wParam & 0xffff);
                    return 0;
                case WmTimer when wParam == RetryIconTimer:
                    if (AddIcon()) KillTimer(hwnd, RetryIconTimer);
                    else if (++retries == 10) StopForMissingIcon(hwnd);
                    return 0;
                case WmClose:
                case WmEndSession when wParam != 0:
                    RequestStop();
                    return 0;
                case CloseTrayMessage:
                    QuitMessageLoop();
                    return 0;
                default:
                    return DefWindowProc(hwnd, message, wParam, lParam);
            }
        }

        void StopForMissingIcon(nint hwnd)
        {
            KillTimer(hwnd, RetryIconTimer);
            logger.LogError("Could not restore the TrueModel notification area icon after Explorer restarted.");
            MessageBox(hwnd, "无法恢复通知区域图标，TrueModel 将退出。", "TrueModel", 0x00010010);
            RequestStop();
        }

        void HandleCommand(nint hwnd, uint command)
        {
            if (command == Exit)
            {
                RequestStop();
                return;
            }

            var target = command switch { OpenBrowser => url, OpenData => dataDirectory, _ => null };
            if (target is null || lifetime.ApplicationStopping.IsCancellationRequested) return;
            try
            {
                using var process = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            }
            catch (Exception error) when (error is Win32Exception or InvalidOperationException)
            {
                logger.LogWarning(error, "Could not open {Target}.", target);
                ShowError(hwnd, command == OpenBrowser ? $"无法打开浏览器。访问地址为 {url}" : "无法打开数据目录。", error);
            }
        }

        void RequestStop()
        {
            lifetime.StopApplication();
            QuitMessageLoop();
        }
    }

    private static void QuitMessageLoop()
    {
        EndMenu();
        PostQuitMessage(0);
    }

    private static uint ShowMenu(nint window, int x, int y)
    {
        var menu = CreatePopupMenu();
        if (menu == 0) return 0;
        try
        {
            AppendMenu(menu, 0, OpenBrowser, "打开 TrueModel");
            AppendMenu(menu, 0, OpenData, "打开数据目录");
            AppendMenu(menu, 0x0800, 0, null); // MF_SEPARATOR
            AppendMenu(menu, 0, Exit, "退出 TrueModel");
            // A foreground owner and a queued message let Explorer dismiss the menu normally.
            SetForegroundWindow(window);
            var selected = TrackPopupMenu(menu, 0x0182, x, y, 0, window, 0); // TPM_RETURNCMD, TPM_NONOTIFY, TPM_RIGHTBUTTON
            PostMessage(window, 0, 0, 0);
            return selected;
        }
        finally { DestroyMenu(menu); }
    }

    private static void ShowError(nint owner, string message, Exception error) =>
        MessageBox(owner, $"{message}\r\n\r\n{error.Message}", "TrueModel", 0x00010010);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint WindowProcedure(nint window, uint message, nuint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Style;
        public WindowProcedure Procedure;
        public int ClassExtra;
        public int WindowExtra;
        public nint Instance;
        public nint Icon;
        public nint Cursor;
        public nint Background;
        public string? MenuName;
        public string ClassName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public Point Position;
        public uint Private;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint Size;
        public nint Window;
        public uint Id;
        public uint Flags;
        public uint Callback;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tooltip;
        public uint State;
        public uint StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid Guid;
        public nint BalloonIcon;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? moduleName);
    [DllImport("kernel32.dll")] private static extern bool AttachConsole(uint processId);
    [DllImport("kernel32.dll")] private static extern nint GetStdHandle(int handleType);
    [DllImport("kernel32.dll")] private static extern bool SetStdHandle(int handleType, nint handle);
    [DllImport("kernel32.dll")] private static extern uint GetFileType(nint handle);
    [DllImport("kernel32.dll")] private static extern bool GetConsoleMode(nint handle, out uint mode);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindow(string className, string? windowName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClass(ref WindowClass windowClass);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool UnregisterClass(string className, nint instance);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint DefWindowProc(nint window, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool PostMessage(nint window, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int exitCode);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern int GetMessage(out Message message, nint window, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(in Message message);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint DispatchMessage(in Message message);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint LoadImage(nint instance, string path, uint type, int width, int height, uint flags);
    [DllImport("user32.dll", EntryPoint = "LoadIconW")] private static extern nint LoadIcon(nint instance, nint resourceName);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern nint CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(nint menu, uint flags, nuint item, string? text);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern uint TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint owner, nint rect);
    [DllImport("user32.dll")] private static extern bool EndMenu();
    [DllImport("user32.dll")] private static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll")] private static extern nuint SetTimer(nint window, nuint id, uint milliseconds, nint callback);
    [DllImport("user32.dll")] private static extern bool KillTimer(nint window, nuint id);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int MessageBox(nint owner, string text, string title, uint type);
    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW")] private static extern bool ShellNotifyIcon(uint message, ref NotifyIconData data);
}

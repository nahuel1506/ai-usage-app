using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace QuotaLab.Presentation.Shared;

/// <summary>
/// Native Win32 system tray icon and discrete Windows notification host (<c>Shell_NotifyIconW</c>).
/// Requires zero Windows Forms dependencies, adds 0 KB to the portable bundle, and displays
/// themed WPF context menus and live quota tooltips.
/// </summary>
internal sealed class TrayIconService : IDisposable
{
    private const uint WmApp = 0x8000;
    private const uint WmTrayCallback = WmApp + 0x42;
    private const uint WmLButtonDblClk = 0x0203;
    private const uint WmRButtonUp = 0x0205;
    private const uint WmContextMenu = 0x007B;
    private const uint NinBalloonUserClick = 0x0405;

    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;

    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;
    private const uint NifInfo = 0x00000010;

    private const uint NiifInfo = 0x00000001;
    private const uint NiifWarning = 0x00000002;
    private const uint NiifNosound = 0x00000010;

    private const uint TrayIconId = 1;

    private HwndSource? messageWindow;
    private IntPtr iconHandle;
    private bool ownsIcon;
    private bool added;
    private bool disposed;
    private string currentTip = "QuotaLab";

    private Action? onOpen;
    private Action? onToggleRecording;
    private Action? onOpenPreferences;
    private Action? onExit;
    private MenuItem? toggleRecordingItem;
    private ContextMenu? contextMenu;

    internal void Initialize(
        Action openAction,
        Action toggleRecordingAction,
        Action openPreferencesAction,
        Action exitAction)
    {
        if (added || disposed) return;
        onOpen = openAction;
        onToggleRecording = toggleRecordingAction;
        onOpenPreferences = openPreferencesAction;
        onExit = exitAction;

        var parameters = new HwndSourceParameters("QuotaLabTrayHost")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0,
        };
        messageWindow = new HwndSource(parameters);
        messageWindow.AddHook(WndProc);

        iconHandle = LoadAppIcon(out ownsIcon);
        BuildContextMenu();

        var data = CreateData(NifMessage | NifIcon | NifTip);
        data.hIcon = iconHandle;
        data.szTip = Truncate(currentTip, 127);
        added = Shell_NotifyIconW(NimAdd, ref data);
    }

    internal void UpdateTooltip(string tooltip)
    {
        if (!added || disposed || messageWindow is null) return;
        currentTip = Truncate(tooltip, 127);
        var data = CreateData(NifTip);
        data.szTip = currentTip;
        Shell_NotifyIconW(NimModify, ref data);
    }

    internal void SetRecordingState(bool recording)
    {
        if (toggleRecordingItem is not null)
            toggleRecordingItem.Header = recording ? "Pausar monitoreo" : "Reanudar monitoreo";
    }

    internal void ShowNotification(string title, string message, bool warning = false, bool silent = false)
    {
        if (!added || disposed || messageWindow is null) return;
        var data = CreateData(NifInfo);
        data.szInfoTitle = Truncate(title, 63);
        data.szInfo = Truncate(message, 255);
        data.dwInfoFlags = (warning ? NiifWarning : NiifInfo) | (silent ? NiifNosound : 0u);
        Shell_NotifyIconW(NimModify, ref data);
    }

    private void BuildContextMenu()
    {
        var openItem = new MenuItem { Header = "Abrir QuotaLab", FontWeight = FontWeights.SemiBold };
        openItem.Click += (_, _) => onOpen?.Invoke();

        toggleRecordingItem = new MenuItem { Header = "Pausar monitoreo" };
        toggleRecordingItem.Click += (_, _) => onToggleRecording?.Invoke();

        var prefsItem = new MenuItem { Header = "Configuración" };
        prefsItem.Click += (_, _) => onOpenPreferences?.Invoke();

        var exitItem = new MenuItem { Header = "Salir" };
        exitItem.Click += (_, _) => onExit?.Invoke();

        contextMenu = new ContextMenu();
        contextMenu.Items.Add(openItem);
        contextMenu.Items.Add(toggleRecordingItem);
        contextMenu.Items.Add(prefsItem);
        contextMenu.Items.Add(new Separator());
        contextMenu.Items.Add(exitItem);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if ((uint)msg == WmTrayCallback)
        {
            var evt = (uint)(lParam.ToInt64() & 0xFFFF);
            if (evt is WmLButtonDblClk or NinBalloonUserClick)
            {
                onOpen?.Invoke();
                handled = true;
            }
            else if (evt is WmRButtonUp or WmContextMenu)
            {
                ShowMenu();
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    private void ShowMenu()
    {
        if (contextMenu is null || messageWindow is null) return;
        // Foreground the hidden owner so clicking outside dismisses the WPF ContextMenu cleanly.
        SetForegroundWindow(messageWindow.Handle);
        contextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        contextMenu.IsOpen = true;
    }

    private NotifyIconData CreateData(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
        hWnd = messageWindow!.Handle,
        uID = TrayIconId,
        uFlags = flags,
        uCallbackMessage = WmTrayCallback,
        szTip = "",
        szInfo = "",
        szInfoTitle = "",
    };

    private static IntPtr LoadAppIcon(out bool destroyNeeded)
    {
        destroyNeeded = false;
        var exe = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(exe) && File.Exists(exe) &&
            !Path.GetFileName(exe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            var small = new IntPtr[1];
            if (ExtractIconExW(exe, 0, null, small, 1) > 0 && small[0] != IntPtr.Zero)
            {
                destroyNeeded = true;
                return small[0];
            }
        }
        return LoadIconW(IntPtr.Zero, new IntPtr(32512)); // IDI_APPLICATION
    }

    private static string Truncate(string text, int maxLen) =>
        string.IsNullOrEmpty(text) ? "" : text.Length <= maxLen ? text : text[..(maxLen - 1)] + "…";

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (added && messageWindow is not null)
        {
            var data = CreateData(0);
            Shell_NotifyIconW(NimDelete, ref data);
            added = false;
        }
        if (ownsIcon && iconHandle != IntPtr.Zero)
        {
            DestroyIcon(iconHandle);
            iconHandle = IntPtr.Zero;
            ownsIcon = false;
        }
        if (messageWindow is not null)
        {
            messageWindow.RemoveHook(WndProc);
            messageWindow.Dispose();
            messageWindow = null;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NotifyIconData lpData);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconExW(string lpszFile, int nIconIndex, IntPtr[]? phiconLarge, IntPtr[]? phiconSmall, uint nIcons);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}

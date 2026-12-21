using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SynoDownloadStation.Services;

public sealed class TrayIconService : IDisposable
{
    public const int MaxTooltipLength = 127;

    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;

    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;

    private const uint WmNull = 0x0000;
    private const uint WmLButtonUp = 0x0202;
    private const uint WmRButtonUp = 0x0205;
    private const uint WmTrayCallback = 0x8001;
    private const uint TrayIconId = 1;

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
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NotifyIconData lpData);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private readonly ContextMenuStrip _contextMenu;
    private readonly TrayMessageWindow _messageWindow;
    private readonly uint _taskbarCreatedMessage;
    private Icon _currentIcon;
    private bool _ownsCurrentIcon;
    private string _currentTooltip;
    private bool _isAdded;
    private bool _disposed;

    public event EventHandler? OpenRequested;
    public event EventHandler? SettingsRequested;
    public event EventHandler? ExitRequested;

    public TrayIconService(Icon initialIcon, string tooltip, bool takeOwnership = true)
    {
        _currentIcon = initialIcon ?? throw new ArgumentNullException(nameof(initialIcon));
        _ownsCurrentIcon = takeOwnership;
        _currentTooltip = FormatTooltip(tooltip);
        _taskbarCreatedMessage = RegisterWindowMessageW("TaskbarCreated");

        _contextMenu = new ContextMenuStrip();

        var openItem = new ToolStripMenuItem("Otevřít");
        openItem.Font = new Font(openItem.Font, FontStyle.Bold);
        openItem.Click += (_, _) => OpenRequested?.Invoke(this, EventArgs.Empty);

        var settingsItem = new ToolStripMenuItem("Nastavení");
        settingsItem.Click += (_, _) => SettingsRequested?.Invoke(this, EventArgs.Empty);

        var exitItem = new ToolStripMenuItem("Ukončit");
        exitItem.Click += (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty);

        _contextMenu.Items.Add(openItem);
        _contextMenu.Items.Add(settingsItem);
        _contextMenu.Items.Add(new ToolStripSeparator());
        _contextMenu.Items.Add(exitItem);

        _messageWindow = new TrayMessageWindow(this);
        AddIconToTray();
    }

    public static string FormatTooltip(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "Synology Download Station";
        }

        string trimmed = text.Trim();
        if (trimmed.Length <= MaxTooltipLength)
        {
            return trimmed;
        }

        return trimmed[..(MaxTooltipLength - 3)] + "...";
    }

    public void SetTooltip(string text)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        string formatted = FormatTooltip(text);
        if (string.Equals(_currentTooltip, formatted, StringComparison.Ordinal))
        {
            return;
        }

        _currentTooltip = formatted;
        if (_isAdded)
        {
            NotifyIconData data = CreateBaseData(NifTip);
            data.szTip = _currentTooltip;
            Shell_NotifyIconW(NimModify, ref data);
        }
    }

    public void SetIcon(Icon newIcon, bool takeOwnership = true)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(newIcon);

        Icon previous = _currentIcon;
        bool disposePrevious = _ownsCurrentIcon && !ReferenceEquals(previous, newIcon);

        _currentIcon = newIcon;
        _ownsCurrentIcon = takeOwnership;

        if (_isAdded)
        {
            NotifyIconData data = CreateBaseData(NifIcon);
            data.hIcon = _currentIcon.Handle;
            Shell_NotifyIconW(NimModify, ref data);
        }

        if (disposePrevious)
        {
            previous.Dispose();
        }
    }

    private void AddIconToTray()
    {
        NotifyIconData data = CreateBaseData(NifMessage | NifIcon | NifTip);
        data.uCallbackMessage = WmTrayCallback;
        data.hIcon = _currentIcon.Handle;
        data.szTip = _currentTooltip;
        _isAdded = Shell_NotifyIconW(NimAdd, ref data);
    }

    private void RemoveIconFromTray()
    {
        if (!_isAdded)
        {
            return;
        }

        NotifyIconData data = CreateBaseData(0);
        Shell_NotifyIconW(NimDelete, ref data);
        _isAdded = false;
    }

    private NotifyIconData CreateBaseData(uint flags)
    {
        return new NotifyIconData
        {
            cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
            hWnd = _messageWindow.Handle,
            uID = TrayIconId,
            uFlags = flags,
            szTip = string.Empty,
            szInfo = string.Empty,
            szInfoTitle = string.Empty
        };
    }

    private void HandleTrayCallback(uint mouseMessage)
    {
        if (_disposed)
        {
            return;
        }

        if (mouseMessage == WmLButtonUp)
        {
            OpenRequested?.Invoke(this, EventArgs.Empty);
        }
        else if (mouseMessage == WmRButtonUp)
        {
            SetForegroundWindow(_messageWindow.Handle);
            _contextMenu.Show(Control.MousePosition);
            PostMessageW(_messageWindow.Handle, WmNull, IntPtr.Zero, IntPtr.Zero);
        }
    }

    private void HandleTaskbarCreated()
    {
        if (_disposed)
        {
            return;
        }

        _isAdded = false;
        AddIconToTray();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        RemoveIconFromTray();
        _messageWindow.DestroyHandle();
        _contextMenu.Dispose();
        if (_ownsCurrentIcon)
        {
            _currentIcon.Dispose();
        }
    }

    private sealed class TrayMessageWindow : NativeWindow
    {
        private readonly TrayIconService _owner;

        public TrayMessageWindow(TrayIconService owner)
        {
            _owner = owner;
            CreateHandle(new CreateParams
            {
                Caption = "SynoDownloadStationTrayHost"
            });
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WmTrayCallback)
            {
                _owner.HandleTrayCallback((uint)m.LParam.ToInt64());
                return;
            }

            if (_owner._taskbarCreatedMessage != 0 && m.Msg == _owner._taskbarCreatedMessage)
            {
                _owner.HandleTaskbarCreated();
                return;
            }

            base.WndProc(ref m);
        }
    }
}

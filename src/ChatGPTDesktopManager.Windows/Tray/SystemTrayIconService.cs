using System.Runtime.InteropServices;

namespace ChatGPTDesktopManager.Windows.Tray;

public sealed record TrayCommand(string Text, bool Enabled, Action Execute);

public sealed class SystemTrayIconService : IDisposable
{
    private const uint CallbackMessage = 0x8001;
    private const uint TaskbarContextMenu = 0x007B;
    private const uint IconSelected = 0x0400;
    private const uint IconKeyboardSelected = 0x0401;
    private const uint NotificationId = 1;
    private const uint ImageIcon = 1;
    private const uint LoadFromFile = 0x0010;
    private const int SmallIconWidth = 49;
    private const int SmallIconHeight = 50;
    private readonly nint _window;
    private readonly bool _ownsIcon;
    private nint _icon;
    private readonly string _title;
    private readonly Action _open;
    private readonly Func<IReadOnlyList<TrayCommand>> _getCommands;
    private readonly SubclassProcedure _callback;
    private readonly uint _taskbarCreated;
    private bool _attached;
    private bool _visible;

    public bool IsVisible => _visible;

    public SystemTrayIconService(nint window, string iconPath, string title, Action open,
        Func<IReadOnlyList<TrayCommand>> getCommands)
    {
        _window = window;
        _title = title.Length < 128 ? title : title[..127];
        _open = open;
        _getCommands = getCommands;
        _callback = OnWindowMessage;
        _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        _icon = LoadImageW(0, iconPath, ImageIcon, GetSystemMetrics(SmallIconWidth),
            GetSystemMetrics(SmallIconHeight), LoadFromFile);
        _ownsIcon = _icon != 0;
        if (!_ownsIcon)
            _icon = LoadIconW(0, 32512);
    }

    public void Show()
    {
        if (_visible || _icon == 0)
            return;

        if (!_attached)
            _attached = SetWindowSubclass(_window, _callback, NotificationId, 0);
        if (!_attached)
            return;

        var icon = CreateIcon();
        if (!Shell_NotifyIconW(0, ref icon))
            return;

        icon.Version = 4;
        if (!Shell_NotifyIconW(4, ref icon))
        {
            Shell_NotifyIconW(2, ref icon);
            return;
        }
        _visible = true;
    }

    public void Hide()
    {
        if (!_visible)
            return;

        var icon = CreateIcon();
        Shell_NotifyIconW(2, ref icon);
        _visible = false;
    }

    private nint OnWindowMessage(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint reference)
    {
        if (message == _taskbarCreated && _taskbarCreated != 0 && _visible)
        {
            _visible = false;
            Show();
            if (!_visible)
                _open();
        }
        if (message == CallbackMessage && _visible && ((long)lParam >> 16) == NotificationId)
        {
            switch ((uint)lParam & 0xffff)
            {
                case IconSelected or IconKeyboardSelected:
                    _open();
                    return 0;
                case TaskbarContextMenu:
                    ShowMenu(unchecked((short)wParam), unchecked((short)(wParam >> 16)));
                    return 0;
            }
        }

        return DefSubclassProc(window, message, wParam, lParam);
    }

    private void ShowMenu(int x, int y)
    {
        var commands = _getCommands();
        var menu = CreatePopupMenu();
        if (menu == 0)
            return;
        try
        {
            for (var index = 0; index < commands.Count; index++)
            {
                var command = commands[index];
                var label = command.Text.Replace("&", "&&", StringComparison.Ordinal);
                AppendMenuW(menu, command.Enabled ? 0u : 1u, (nuint)(index + 1), label);
            }

            SetForegroundWindow(_window);
            var commandId = TrackPopupMenuEx(menu, 0x0182, x, y, _window, 0);
            PostMessageW(_window, 0, 0, 0);
            if (commandId > 0 && commandId <= commands.Count && commands[(int)commandId - 1].Enabled)
                commands[(int)commandId - 1].Execute();
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    private NotificationIcon CreateIcon() => new()
    {
        Size = (uint)Marshal.SizeOf<NotificationIcon>(),
        Window = _window,
        Id = NotificationId,
        Flags = 0x87,
        CallbackMessage = CallbackMessage,
        Icon = _icon,
        Tip = _title
    };

    public void Dispose()
    {
        Hide();
        if (_attached)
            RemoveWindowSubclass(_window, _callback, NotificationId);
        _attached = false;
        if (_ownsIcon && _icon != 0)
            DestroyIcon(_icon);
        _icon = 0;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotificationIcon
    {
        public uint Size;
        public nint Window;
        public uint Id;
        public uint Flags;
        public uint CallbackMessage;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State;
        public uint StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string? Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string? InfoTitle;
        public uint InfoFlags;
        public Guid Guid;
        public nint BalloonIcon;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint SubclassProcedure(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint reference);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIconW(uint message, ref NotificationIcon icon);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint RegisterWindowMessageW(string message);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint LoadIconW(nint instance, nint name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint LoadImageW(nint instance, string name, uint type, int width, int height, uint flags);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint icon);
    [DllImport("comctl32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint window, SubclassProcedure callback, nuint id, nuint reference);
    [DllImport("comctl32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint window, SubclassProcedure callback, nuint id);
    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern nint DefSubclassProc(nint window, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AppendMenuW(nint menu, uint flags, nuint item, string text);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint window, nint parameters);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint window, uint message, nuint wParam, nint lParam);
}

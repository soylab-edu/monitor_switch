using System;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--read-input")
        {
            try { return MsiMonitor.ReadInput(); }
            catch (InvalidOperationException) { return 1; }
            catch (Win32Exception) { return 1; }
        }

        bool firstInstance;
        using (var instance = new Mutex(true, @"Local\MsiMp165E6InputSwitcher", out firstInstance))
        {
            if (!firstInstance) return 0;
            Application.EnableVisualStyles();
            using (var tray = new SwitcherTray())
                Application.Run(tray);
        }
        return 0;
    }
}

internal sealed class SwitcherTray : ApplicationContext
{
    private const string HotkeyLabel = "Ctrl+Alt+F11";
    private readonly string preferencePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "mac-input.txt");
    private readonly ContextMenuStrip menu = new ContextMenuStrip();
    private readonly NotifyIcon tray = new NotifyIcon();
    private readonly Icon icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
    private readonly ToolStripMenuItem usb15;
    private readonly ToolStripMenuItem usb16;
    private readonly HotkeyWindow hotkey;
    private int macInput = 15;

    internal SwitcherTray()
    {
        if (File.Exists(preferencePath) && File.ReadAllText(preferencePath).Trim() == "16")
            macInput = 16;

        hotkey = new HotkeyWindow(() => SwitchInput(null));
        menu.Items.Add(hotkey.Registered ? "입력 전환 (" + HotkeyLabel + ")" : "입력 전환",
            null, (sender, args) => SwitchInput(null));
        menu.Items.Add("Windows (HDMI)로 전환", null, (sender, args) => SwitchInput(17));
        var macPort = new ToolStripMenuItem("맥미니 USB-C 입력 값");
        usb15 = new ToolStripMenuItem("15", null, (sender, args) => SetMacInput(15));
        usb16 = new ToolStripMenuItem("16", null, (sender, args) => SetMacInput(16));
        macPort.DropDownItems.AddRange(new ToolStripItem[] { usb15, usb16 });
        menu.Items.Add(macPort);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("종료", null, (sender, args) => ExitThread());
        UpdatePortMenu();

        tray.Icon = icon ?? SystemIcons.Application;
        tray.Text = hotkey.Registered ? "MSI 입력 전환 · " + HotkeyLabel : "MSI 입력 전환";
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += (sender, args) => SwitchInput(null);
        tray.Visible = true;
        if (!hotkey.Registered)
            Warn(HotkeyLabel + " 등록에 실패했습니다. 트레이 메뉴에서 입력을 전환할 수 있습니다.");
    }

    private void SetMacInput(int value)
    {
        try
        {
            File.WriteAllText(preferencePath, value.ToString());
            macInput = value;
            UpdatePortMenu();
        }
        catch (IOException error) { Warn(error.Message); }
        catch (UnauthorizedAccessException error) { Warn(error.Message); }
    }

    private void UpdatePortMenu()
    {
        usb15.Checked = macInput == 15;
        usb16.Checked = macInput == 16;
    }

    private void SwitchInput(int? target)
    {
        try { MsiMonitor.SwitchInput(target, macInput); }
        catch (Win32Exception error) { Warn(error.Message); }
        catch (InvalidOperationException error) { Warn(error.Message); }
    }

    private void Warn(string message)
    {
        tray.ShowBalloonTip(5000, "MSI 입력 전환", message, ToolTipIcon.Warning);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            hotkey.Dispose();
            tray.Dispose();
            if (icon != null) icon.Dispose();
            menu.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal sealed class HotkeyWindow : NativeWindow, IDisposable
{
    private const int Id = 1;
    private const int WmHotkey = 0x0312;
    private const uint ControlAltNoRepeat = 0x4003;
    private readonly Action onHotkey;
    internal readonly bool Registered;

    internal HotkeyWindow(Action onHotkey)
    {
        this.onHotkey = onHotkey;
        CreateHandle(new CreateParams { Parent = new IntPtr(-3) });
        Registered = RegisterHotKey(Handle, Id, ControlAltNoRepeat, (uint)Keys.F11);
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == WmHotkey && message.WParam.ToInt32() == Id)
            onHotkey();
        base.WndProc(ref message);
    }

    public void Dispose()
    {
        if (Registered) UnregisterHotKey(Handle, Id);
        DestroyHandle();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr window, int id);
}

internal static class MsiMonitor
{
    private const byte InputSelect = 0x60;
    private const int Hdmi = 17;

    internal static int ReadInput()
    {
        return WithMonitor(handle =>
        {
            int input = ReadCurrentInput(handle);
            if (input < 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            return input;
        });
    }

    internal static void SwitchInput(int? requestedInput, int macInput)
    {
        WithMonitor(handle =>
        {
            int current = ReadCurrentInput(handle);
            int target = requestedInput ?? (current == Hdmi ? macInput : Hdmi);
            if (current != target && !SetVCPFeature(handle, InputSelect, (uint)target))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "모니터가 입력 전환 명령을 받지 못했습니다. 모니터 메뉴에서 HDMI로 복귀할 수 있습니다.");
            return target;
        });
    }

    private static int ReadCurrentInput(IntPtr handle)
    {
        uint current, maximum;
        return GetVCPFeatureAndVCPFeatureReply(handle, InputSelect, IntPtr.Zero, out current, out maximum)
            ? (int)(current & 0xFF)
            : -1;
    }

    private static int WithMonitor(Func<IntPtr, int> action)
    {
        IntPtr logical = FindMsiMonitor();
        if (logical == IntPtr.Zero)
            throw new InvalidOperationException("Windows에서 MSI 모니터를 찾을 수 없습니다. 모니터 메뉴에서 HDMI로 복귀할 수 있습니다.");

        uint count;
        if (!GetNumberOfPhysicalMonitorsFromHMONITOR(logical, out count))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        if (count != 1)
            throw new InvalidOperationException("MSI 물리 모니터를 한 대로 식별할 수 없습니다.");

        var monitors = new PhysicalMonitor[count];
        if (!GetPhysicalMonitorsFromHMONITOR(logical, count, monitors))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        try { return action(monitors[0].Handle); }
        finally { DestroyPhysicalMonitors(count, monitors); }
    }

    private static IntPtr FindMsiMonitor()
    {
        IntPtr found = IntPtr.Zero;
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (logical, dc, rect, data) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            if (!GetMonitorInfo(logical, ref info)) return true;

            for (uint index = 0; ; index++)
            {
                var device = new DisplayDevice { Size = Marshal.SizeOf(typeof(DisplayDevice)) };
                if (!EnumDisplayDevices(info.DeviceName, index, ref device, 0)) return true;
                if (device.Id == null || !device.Id.StartsWith(@"MONITOR\MSI30E5\", StringComparison.OrdinalIgnoreCase))
                    continue;

                found = logical;
                return false;
            }
        }, IntPtr.Zero);
        return found;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Bounds, WorkArea;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PhysicalMonitor
    {
        public IntPtr Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
    }

    private delegate bool MonitorCallback(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data);
    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr rect, MonitorCallback callback, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string device, uint index, ref DisplayDevice info, uint flags);
    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr monitor, out uint count);
    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr monitor, uint count, [Out] PhysicalMonitor[] results);
    [DllImport("dxva2.dll")]
    private static extern bool DestroyPhysicalMonitors(uint count, [In] PhysicalMonitor[] monitors);
    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr monitor, byte code, IntPtr type, out uint current, out uint maximum);
    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool SetVCPFeature(IntPtr monitor, byte code, uint value);
}
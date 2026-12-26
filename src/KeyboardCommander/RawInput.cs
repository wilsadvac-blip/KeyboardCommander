using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Interop;
using Microsoft.Win32.SafeHandles;

namespace KeyboardCommander;

public static class KeyboardCatalog
{
    [StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] private struct DeviceList { public nint Handle; public uint Type; }
    [DllImport("user32.dll", SetLastError = true)] private static extern uint GetRawInputDeviceList([Out] DeviceList[]? list, ref uint count, uint size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern uint GetRawInputDeviceInfoW(nint device, uint command, StringBuilder? data, ref uint size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint creation, uint flags, nint template);
    [DllImport("hid.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool HidD_GetProductString(SafeFileHandle handle, StringBuilder buffer, int length);
    [DllImport("hid.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool HidD_GetManufacturerString(SafeFileHandle handle, StringBuilder buffer, int length);
    public static string DevicePath(nint handle)
    {
        uint length = 0;
        if (GetRawInputDeviceInfoW(handle, 0x20000007, null, ref length) == uint.MaxValue || length is 0 or > 8192) return "";
        var text = new StringBuilder((int)length + 1);
        return GetRawInputDeviceInfoW(handle, 0x20000007, text, ref length) == uint.MaxValue ? "" : text.ToString();
    }
    public static List<KeyboardDevice> Enumerate()
    {
        uint count = 0; var size = (uint)Marshal.SizeOf<DeviceList>();
        if (GetRawInputDeviceList(null, ref count, size) == uint.MaxValue || count > 1024) throw new InvalidOperationException("Windows не предоставила список устройств ввода.");
        var devices = new DeviceList[count];
        var read = GetRawInputDeviceList(devices, ref count, size);
        if (read == uint.MaxValue) throw new InvalidOperationException("Состав устройств изменился. Обновите список клавиатур.");
        var result = new List<KeyboardDevice>();
        foreach (var entry in devices.Take((int)read).Where(d => d.Type == 1))
        {
            var path = DevicePath(entry.Handle); if (path == "") continue;
            var name = "Клавиатура Windows"; var manufacturer = "Не сообщается устройством";
            // Zero-access HID handle: read descriptive strings only, never change feature reports.
            using (var handle = CreateFileW(path, 0, 3, 0, 3, 0, 0))
            {
                if (!handle.IsInvalid)
                {
                    var text = new StringBuilder(256);
                    if (HidD_GetProductString(handle, text, 512) && text.Length > 0) name = text.ToString();
                    text.Clear(); if (HidD_GetManufacturerString(handle, text, 512) && text.Length > 0) manufacturer = text.ToString();
                }
            }
            var vid = Regex.Match(path, @"VID_([0-9A-F]{4}).*?PID_([0-9A-F]{4})", RegexOptions.IgnoreCase);
            var transport = path.Contains("BTH", StringComparison.OrdinalIgnoreCase) ? "Bluetooth (по идентификатору Windows)" :
                path.Contains("RDP", StringComparison.OrdinalIgnoreCase) ? "Удалённый / виртуальный источник" : "HID; USB / радиоканал достоверно не различаются";
            result.Add(new() { Handle = entry.Handle, Path = path, Name = name, Manufacturer = manufacturer,
                VidPid = vid.Success ? "VID " + vid.Groups[1].Value.ToUpperInvariant() + " / PID " + vid.Groups[2].Value.ToUpperInvariant() : "Не сообщается", Connection = transport });
        }
        foreach (var group in result.GroupBy(d => d.Path, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)) foreach (var d in group) d.Ambiguous = true;
        return result;
    }
}
public sealed class RawInputService : IDisposable
{
    public const uint SyntheticMarker = 0x4B434D44;
    [StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] private struct Registration { public ushort UsagePage, Usage; public uint Flags; public nint Target; }
    [StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] private struct Header { public uint Type, Size; public nint Device, WParam; }
    [StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] private struct NativeKey { public ushort Scan, Flags, Reserved, VirtualKey; public uint Message, Extra; }
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool RegisterRawInputDevices(Registration[] devices, uint count, uint size);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint GetRawInputData(nint raw, uint command, nint data, ref uint size, uint headerSize);
    private readonly HwndSource _source;
    private readonly Dictionary<nint, string> _paths = [];
    private nint _buffer;
    private int _capacity;
    private bool _disposed;
    public event Action<RawKey>? KeyReceived;
    public event Action<string?>? DevicesChanged;
    public RawInputService(HwndSource source)
    {
        _source = source;
        // INPUTSINK | DEVNOTIFY. NOLEGACY and low-level hooks are deliberately not used.
        if (!RegisterRawInputDevices([new() { UsagePage = 1, Usage = 6, Flags = 0x100 | 0x2000, Target = source.Handle }], 1, (uint)Marshal.SizeOf<Registration>()))
            throw new InvalidOperationException("Не удалось включить Raw Input. Обычная работа клавиатур не изменена.");
        source.AddHook(Hook);
    }
    private nint Hook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (_disposed) return 0;
        if (message == 0xFE)
        {
            _paths.TryGetValue(lParam, out var removed); _paths.Remove(lParam);
            DevicesChanged?.Invoke(wParam == 2 ? removed : null);
        }
        if (message != 0xFF) return 0;
        uint bytes = 0; var headerSize = (uint)Marshal.SizeOf<Header>();
        if (GetRawInputData(lParam, 0x10000003, 0, ref bytes, headerSize) == uint.MaxValue || bytes < headerSize + Marshal.SizeOf<NativeKey>() || bytes > 65536) return 0;
        if (bytes > _capacity) { if (_buffer != 0) Marshal.FreeHGlobal(_buffer); _buffer = Marshal.AllocHGlobal((int)bytes); _capacity = (int)bytes; }
        if (GetRawInputData(lParam, 0x10000003, _buffer, ref bytes, headerSize) == uint.MaxValue) return 0;
        var header = Marshal.PtrToStructure<Header>(_buffer);
        if (header.Type != 1 || header.Device == 0) return 0;
        var key = Marshal.PtrToStructure<NativeKey>(_buffer + (int)headerSize);
        if (key.Scan == 0xFF || key.VirtualKey is 0 or 0xFF or 0xE7 || key.Extra == SyntheticMarker) return 0;
        if (!_paths.TryGetValue(header.Device, out var path)) { path = KeyboardCatalog.DevicePath(header.Device); _paths[header.Device] = path; }
        if (path != "") KeyReceived?.Invoke(new(header.Device, path, key.Scan, key.Flags, key.VirtualKey, key.Extra));
        // Leave handled=false so Windows performs normal WM_INPUT cleanup and normal keyboard dispatch.
        return 0;
    }
    public void Dispose()
    {
        if (_disposed) return; _disposed = true;
        if (!_source.IsDisposed) _source.RemoveHook(Hook);
        RegisterRawInputDevices([new() { UsagePage = 1, Usage = 6, Flags = 1, Target = 0 }], 1, (uint)Marshal.SizeOf<Registration>());
        if (_buffer != 0) Marshal.FreeHGlobal(_buffer); _buffer = 0; _paths.Clear(); KeyReceived = null; DevicesChanged = null;
    }
}

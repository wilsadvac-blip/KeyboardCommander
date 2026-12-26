using System.Diagnostics;

namespace KeyboardCommander;

public sealed record RoutedKey(RawKey Key, Modifiers Modifiers, bool Repeat);
public sealed class InputRouter
{
    private sealed class Held(ushort vk) { public ushort VirtualKey = vk; public Guid? Fired; public long LastRepeat; }
    private readonly Dictionary<string, Dictionary<string, Held>> _held = new(StringComparer.OrdinalIgnoreCase);
    private Configuration _config = Configuration.Empty();
    private HashSet<string> _available = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, Assignment> _lookup = new(StringComparer.OrdinalIgnoreCase);
    public bool Paused { get; set; }
    public event Action<RoutedKey>? DiagnosticKey;
    public event Action<Assignment>? Triggered;
    public bool DiagnosticsEnabled { get; set; }
    private static string Lookup(string path, Guid profile, string key, Modifiers mods) => path + "|" + profile + "|" + key + "|" + (int)mods;
    public void Rebuild(Configuration config, IEnumerable<KeyboardDevice> devices)
    {
        _config = config;
        _available = devices.Where(d => d.Connected).GroupBy(d => d.Path, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() == 1 && !g.First().Ambiguous).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _lookup = config.Assignments.Where(a => a.Enabled && !a.GlobalHotkey)
            .GroupBy(a => Lookup(a.DevicePath, a.ProfileId, a.KeyToken, a.Modifiers), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single(), StringComparer.OrdinalIgnoreCase);
        foreach (var path in _held.Keys.Where(p => !_available.Contains(p)).ToArray()) _held.Remove(path);
    }
    public void RemoveDevice(string path) => _held.Remove(path);
    public void Clear() => _held.Clear();
    public void Process(RawKey key)
    {
        if (key.Device == 0 || key.Extra == RawInputService.SyntheticMarker || key.VirtualKey is 0 or 0xFF or 0xE7 || key.Scan == 0xFF || !_available.Contains(key.DevicePath)) return;
        var device = _config.Devices.FirstOrDefault(d => d.DevicePath.Equals(key.DevicePath, StringComparison.OrdinalIgnoreCase));
        if (!DiagnosticsEnabled && (device is null || device.Primary || !device.Controller)) return;
        if (!_held.TryGetValue(key.DevicePath, out var keys)) _held[key.DevicePath] = keys = [];
        if (key.IsUp) { keys.Remove(key.Token); return; }
        var repeated = keys.TryGetValue(key.Token, out var held);
        if (!repeated) keys[key.Token] = held = new(key.VirtualKey);
        var mods = keys.Where(k => k.Key != key.Token).Aggregate(Modifiers.None, (current, p) => current | Gesture.ModifierFor(p.Value.VirtualKey));
        if (DiagnosticsEnabled) DiagnosticKey?.Invoke(new(key, mods, repeated));
        if (Paused || DiagnosticsEnabled) return; // Learning/testing never fires real actions.
        if (device is null || device.Primary || !device.Controller) return;
        if (!_lookup.TryGetValue(Lookup(key.DevicePath, device.ProfileId, key.Token, mods), out var assignment)) return;
        if (repeated)
        {
            if (held!.Fired != assignment.Id || !assignment.Repeat || assignment.Steps.Count != 1 || !Gesture.IsVolume(assignment.Steps[0].Kind)) return;
            if (Stopwatch.GetElapsedTime(held.LastRepeat).TotalMilliseconds < 120) return;
        }
        held!.Fired = assignment.Id; held.LastRepeat = Stopwatch.GetTimestamp(); Triggered?.Invoke(assignment);
    }
}
public interface IHotkeyNative
{
    bool Register(nint window, int id, uint modifiers, uint key);
    void Unregister(nint window, int id);
}
public sealed class HotkeyService : IDisposable
{
    private sealed class WindowsNative : IHotkeyNative
    {
        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)] [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)] private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
        [System.Runtime.InteropServices.DllImport("user32.dll")] [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)] private static extern bool UnregisterHotKey(nint window, int id);
        public bool Register(nint window, int id, uint modifiers, uint key) => RegisterHotKey(window, id, modifiers, key);
        public void Unregister(nint window, int id) => UnregisterHotKey(window, id);
    }
    private readonly nint _window;
    private readonly IHotkeyNative _native;
    private readonly Dictionary<int, Assignment> _registered = [];
    private readonly Dictionary<int, long> _lastRepeat = [];
    private int _nextId = 100;
    public HotkeyService(nint window, IHotkeyNative? native = null) { _window = window; _native = native ?? new WindowsNative(); }
    public Dictionary<Guid, string> Apply(IEnumerable<Assignment> assignments)
    {
        UnregisterAll(); var status = new Dictionary<Guid, string>(); var used = new HashSet<(int, Modifiers)>();
        foreach (var a in assignments.Where(a => a.GlobalHotkey && a.Enabled))
        {
            if (!Gesture.AllowedGlobal(a.VirtualKey, a.Modifiers)) { status[a.Id] = "Защищённое или недопустимое сочетание"; continue; }
            if (!used.Add((a.VirtualKey, a.Modifiers))) { status[a.Id] = "Повтор сочетания внутри профиля"; continue; }
            var id = _nextId++; if (_nextId >= 0xBFFF) _nextId = 100;
            var repeat = a.Repeat && a.Steps.Count == 1 && Gesture.IsVolume(a.Steps[0].Kind);
            if (_native.Register(_window, id, (uint)a.Modifiers | (repeat ? 0u : 0x4000u), (uint)a.VirtualKey)) { _registered[id] = a; status[a.Id] = "Зарегистрировано"; }
            else status[a.Id] = "Недоступно: сочетание занято или отклонено Windows";
        }
        return status;
    }
    public Assignment? Find(int id)
    {
        if (!_registered.TryGetValue(id, out var a)) return null;
        if (a.Repeat)
        { if (_lastRepeat.TryGetValue(id, out var tick) && Stopwatch.GetElapsedTime(tick).TotalMilliseconds < 120) return null; _lastRepeat[id] = Stopwatch.GetTimestamp(); }
        return a;
    }
    public void UnregisterAll() { foreach (var id in _registered.Keys) _native.Unregister(_window, id); _registered.Clear(); _lastRepeat.Clear(); }
    public void Dispose() => UnregisterAll();
}

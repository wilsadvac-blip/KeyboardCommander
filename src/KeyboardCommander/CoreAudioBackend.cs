using System.Diagnostics;
using System.Runtime.InteropServices;
using KeyboardCommander.AudioNative;

namespace KeyboardCommander;

public interface IAudioNative : IDisposable
{
    List<AudioDevice> GetDevices(bool watch = false);
    List<AudioSession> GetSessions(bool watch = false);
    string DefaultId(AudioFlow flow, int role);
    void SetDefault(string id, int role);
    void Volume(string id, int value, bool relative);
    void Mute(string id, bool? value);
    void Session(string application, int? volume, bool relative, bool toggleMute);
}
internal sealed class CoreAudioBackend : IAudioNative
{
    private readonly IDeviceEnumerator _enumerator = (IDeviceEnumerator)new DeviceEnumeratorObject();
    private readonly Notifications _notifications;
    private readonly List<IEndpointVolume> _volumes = [];
    private readonly List<ISessionManager> _managers = [];
    private static readonly Guid Context = new("E2D2EC89-D275-4CAB-92E6-16CF3CD85E53");
    public event Action? Changed;
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropertyValue value);
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class Notifications(Action signal) : IDeviceNotification, IVolumeNotification, ISessionNotification
    {
        private int Signal() { try { signal(); } catch { } return 0; }
        public int OnDeviceStateChanged(string id, uint state) => Signal();
        public int OnDeviceAdded(string id) => Signal();
        public int OnDeviceRemoved(string id) => Signal();
        public int OnDefaultDeviceChanged(int flow, int role, string? id) => Signal();
        public int OnPropertyValueChanged(string id, PropertyKey key) => Signal();
        public int OnNotify(nint data) => Signal();
        public int OnSessionCreated(ISessionControl session) => Signal();
    }
    public CoreAudioBackend()
    {
        _notifications = new(() => Changed?.Invoke());
        Check(_enumerator.RegisterEndpointNotificationCallback(_notifications));
    }
    private static void Check(int code) { if (code < 0) throw new InvalidOperationException($"Звуковое устройство недоступно или Windows отклонила операцию (0x{code:X8})."); }
    private static void Release(object? value) { if (value is not null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value); }
    private IDevice Device(string id) { Check(_enumerator.GetDevice(id, out var device)); return device; }
    private static T Activate<T>(IDevice device) where T : class
    { var iid = typeof(T).GUID; Check(device.Activate(ref iid, 23, 0, out var value)); return (T)value; }
    private static string FriendlyName(IDevice device)
    {
        Check(device.OpenPropertyStore(0, out var store));
        try
        {
            var key = new PropertyKey(new("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);
            Check(store.GetValue(ref key, out var value));
            try { return value.Type == 31 ? Marshal.PtrToStringUni(value.Pointer) ?? "Звуковое устройство" : "Звуковое устройство"; }
            finally { PropVariantClear(ref value); }
        }
        finally { Release(store); }
    }
    public string DefaultId(AudioFlow flow, int role)
    {
        if (_enumerator.GetDefaultAudioEndpoint((int)flow, role, out var device) < 0 || device is null) return "";
        try { Check(device.GetId(out var id)); return id; } finally { Release(device); }
    }
    public List<AudioDevice> GetDevices(bool watch = false)
    {
        if (watch) { foreach (var v in _volumes) { v.UnregisterControlChangeNotify(_notifications); Release(v); } _volumes.Clear(); }
        var result = new List<AudioDevice>();
        foreach (var flow in new[] { AudioFlow.Playback, AudioFlow.Recording })
        {
            var primary = DefaultId(flow, 0); var communications = DefaultId(flow, 2);
            Check(_enumerator.EnumAudioEndpoints((int)flow, 15, out var collection));
            try
            {
                Check(collection.GetCount(out var count));
                for (uint i = 0; i < Math.Min(count, 512); i++)
                {
                    if (collection.Item(i, out var device) < 0 || device is null) continue;
                    try
                    {
                        if (device.GetId(out var id) < 0 || string.IsNullOrEmpty(id)) continue;
                        if (device.GetState(out var state) < 0) state = 4;
                        var name = "Звуковое устройство (сведения недоступны)";
                        try { name = FriendlyName(device); } catch { }
                        var volume = -1; var muted = false;
                        if (state == 1)
                        {
                            IEndpointVolume? endpoint = null;
                            try
                            {
                                endpoint = Activate<IEndpointVolume>(device);
                                Check(endpoint.GetMasterVolumeLevelScalar(out var scalar)); volume = (int)Math.Round(scalar * 100);
                                Check(endpoint.GetMute(out muted));
                                if (watch && endpoint.RegisterControlChangeNotify(_notifications) >= 0) { _volumes.Add(endpoint); endpoint = null; }
                            }
                            catch { }
                            finally { Release(endpoint); }
                        }
                        result.Add(new(id, name, flow, state, id == primary, id == communications, volume, muted));
                    }
                    finally { Release(device); }
                }
            }
            finally { Release(collection); }
        }
        return result;
    }
    private void VisitSessions(Action<string, ISessionControl, ISessionControl2, ISimpleVolume> visit, bool watch)
    {
        if (watch) { foreach (var m in _managers) { m.UnregisterSessionNotification(_notifications); Release(m); } _managers.Clear(); }
        Check(_enumerator.EnumAudioEndpoints(0, 1, out var devices));
        try
        {
            Check(devices.GetCount(out var count));
            for (uint i = 0; i < Math.Min(count, 128); i++)
            {
                Check(devices.Item(i, out var device)); ISessionManager? manager = null; ISessionEnumerator? sessions = null;
                try
                {
                    Check(device.GetId(out var deviceId)); manager = Activate<ISessionManager>(device);
                    Check(manager.GetSessionEnumerator(out sessions)); Check(sessions.GetCount(out var total));
                    for (var n = 0; n < Math.Min(total, 1024); n++)
                    {
                        if (sessions.GetSession(n, out var control) < 0) continue;
                        try { if (control is ISessionControl2 extended && control is ISimpleVolume volume) visit(deviceId, control, extended, volume); }
                        finally { Release(control); }
                    }
                    if (watch && manager.RegisterSessionNotification(_notifications) >= 0) { _managers.Add(manager); manager = null; }
                }
                catch { }
                finally { Release(sessions); Release(manager); Release(device); }
            }
        }
        finally { Release(devices); }
    }
    private static string ProcessName(ISessionControl2 control, out int pid)
    {
        Check(control.GetProcessId(out var raw)); pid = (int)raw;
        if (control.IsSystemSoundsSession() == 0) return "Системные звуки";
        try { using var process = Process.GetProcessById(pid); return process.ProcessName; }
        catch { return "Процесс " + pid; }
    }
    public List<AudioSession> GetSessions(bool watch = false)
    {
        var result = new List<AudioSession>();
        VisitSessions((device, _, control, volume) =>
        {
            var name = ProcessName(control, out var pid); Check(control.GetSessionInstanceIdentifier(out var instance));
            Check(volume.GetMasterVolume(out var scalar)); Check(volume.GetMute(out var muted));
            result.Add(new(device, instance, name, pid, (int)Math.Round(scalar * 100), muted));
        }, watch);
        return result;
    }
    public void SetDefault(string id, int role) => PolicyConfigAdapter.Set(id, role);
    public void Volume(string id, int value, bool relative)
    {
        var device = Device(id); IEndpointVolume? volume = null;
        try
        {
            volume = Activate<IEndpointVolume>(device); Check(volume.GetMasterVolumeLevelScalar(out var current)); var context = Context;
            var level = Math.Clamp((relative ? current : 0) + value / 100f, 0, 1); Check(volume.SetMasterVolumeLevelScalar(level, ref context));
        }
        finally { Release(volume); Release(device); }
    }
    public void Mute(string id, bool? value)
    {
        var device = Device(id); IEndpointVolume? volume = null;
        try { volume = Activate<IEndpointVolume>(device); Check(volume.GetMute(out var muted)); var context = Context; Check(volume.SetMute(value ?? !muted, ref context)); }
        finally { Release(volume); Release(device); }
    }
    public void Session(string application, int? level, bool relative, bool toggleMute)
    {
        var changed = 0; var failed = 0;
        VisitSessions((_, _, control, volume) =>
        {
            if (!ProcessName(control, out _).Equals(application, StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                var context = Context;
                if (level is int requested)
                { Check(volume.GetMasterVolume(out var current)); Check(volume.SetMasterVolume(Math.Clamp((relative ? current : 0) + requested / 100f, 0, 1), ref context)); }
                if (toggleMute) { Check(volume.GetMute(out var muted)); Check(volume.SetMute(!muted, ref context)); }
                changed++;
            }
            catch { failed++; }
        }, false);
        if (failed > 0) throw new InvalidOperationException(changed > 0 ? "Громкость приложения изменена частично: Windows отклонила изменение одного из сеансов." : "Windows не разрешила изменение аудиосеанса приложения.");
        if (changed == 0) throw new InvalidOperationException("Аудиосеанс приложения не найден. Запустите воспроизведение в нужном приложении.");
    }
    public void Dispose()
    {
        _enumerator.UnregisterEndpointNotificationCallback(_notifications);
        foreach (var v in _volumes) { v.UnregisterControlChangeNotify(_notifications); Release(v); }
        foreach (var m in _managers) { m.UnregisterSessionNotification(_notifications); Release(m); }
        _volumes.Clear(); _managers.Clear(); Release(_enumerator);
    }
}

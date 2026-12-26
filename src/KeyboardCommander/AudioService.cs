using System.Collections.Concurrent;

namespace KeyboardCommander;

public static class AudioSelection
{
    public static string Next(IReadOnlyList<string> ordered, string current, IEnumerable<AudioDevice> devices, AudioFlow flow)
    {
        if (ordered.Count == 0) throw new InvalidOperationException("Не выбраны звуковые устройства.");
        var currentIndex = -1;
        for (var i = 0; i < ordered.Count; i++) if (ordered[i] == current) { currentIndex = i; break; }
        var next = ordered[(currentIndex + 1) % ordered.Count];
        if (!devices.Any(d => d.Id == next && d.Flow == flow && d.Available)) throw new InvalidOperationException("Целевое устройство недоступно. Текущее устройство сохранено.");
        return next;
    }
}
public sealed class AudioController(IAudioNative native)
{
    public List<AudioDevice> Devices(bool watch = false) => native.GetDevices(watch);
    public List<AudioSession> Sessions(bool watch = false) => native.GetSessions(watch);
    public string Default(AudioFlow flow, AudioRole role) => native.DefaultId(flow, role == AudioRole.Communications ? 2 : 0);
    private AudioDevice Available(string id, AudioFlow flow) => native.GetDevices().FirstOrDefault(d => d.Id == id && d.Flow == flow && d.Available)
        ?? throw new InvalidOperationException("Целевое устройство недоступно. Случайная замена не выполнялась.");
    public string Change(string id, AudioFlow flow, AudioRole role)
    {
        var target = Available(id, flow); var changed = 0;
        foreach (var r in role == AudioRole.Both ? new[] { 0, 1, 2 } : role == AudioRole.General ? new[] { 0, 1 } : [2])
        {
            try { native.SetDefault(id, r); changed++; }
            catch { throw new InvalidOperationException(changed == 0 ? "Windows не разрешила смену устройства. Проверьте совместимость адаптера PolicyConfig." : "Изменение применено частично: не все роли устройства удалось изменить. Проверьте обычное устройство и устройство связи в Windows."); }
        }
        return Names.Flow(flow) + ": " + target.Name;
    }
    public string Cycle(IReadOnlyList<string> ids, AudioFlow flow, AudioRole role) => Change(AudioSelection.Next(ids, Default(flow, role), native.GetDevices(), flow), flow, role);
    private string Resolve(string target, AudioFlow flow) => target == "" ? Default(flow, AudioRole.General) : target;
    public string SetVolume(string target, AudioFlow flow, int value, bool relative)
    {
        var id = Resolve(target, flow); var device = Available(id, flow); native.Volume(id, value, relative); return "Громкость: " + device.Name;
    }
    public string SetMute(string target, AudioFlow flow, bool? value)
    {
        var id = Resolve(target, flow); var device = Available(id, flow); native.Mute(id, value);
        return value == true ? Names.Flow(flow) + " отключён: " + device.Name : value == false ? Names.Flow(flow) + " включён: " + device.Name : "Состояние звука изменено: " + device.Name;
    }
    public string Session(string application, int? value, bool relative, bool toggleMute)
    { native.Session(application, value, relative, toggleMute); return "Звук приложения: " + application; }
    public bool Matches(AudioScene scene)
    {
        var devices = native.GetDevices();
        bool VolumeMatches(string id, int value) => devices.Any(d => d.Id == id && d.Available && Math.Abs(d.Volume - value) <= 1);
        var capture = scene.CaptureId == "" || Default(AudioFlow.Recording, AudioRole.General) == scene.CaptureId && (!scene.BothRoles || Default(AudioFlow.Recording, AudioRole.Communications) == scene.CaptureId) && VolumeMatches(scene.CaptureId, scene.CaptureVolume);
        var playback = scene.PlaybackId == "" || Default(AudioFlow.Playback, AudioRole.General) == scene.PlaybackId && (!scene.BothRoles || Default(AudioFlow.Playback, AudioRole.Communications) == scene.PlaybackId) && VolumeMatches(scene.PlaybackId, scene.PlaybackVolume);
        return capture && playback;
    }
    public string ApplyScene(AudioScene scene)
    {
        var failures = new List<string>(); var success = 0;
        foreach (var (id, flow, volume) in new[] { (scene.CaptureId, AudioFlow.Recording, scene.CaptureVolume), (scene.PlaybackId, AudioFlow.Playback, scene.PlaybackVolume) })
        {
            if (id == "") continue;
            try { Change(id, flow, scene.BothRoles ? AudioRole.Both : AudioRole.General); native.Volume(id, volume, false); success++; }
            catch (InvalidOperationException e) { failures.Add(Names.Flow(flow) + ": " + e.Message); }
        }
        if (failures.Count > 0) throw new InvalidOperationException((success > 0 ? "Профиль применён частично. " : "Профиль не применён полностью. ") + string.Join(" ", failures));
        if (success == 0) throw new InvalidOperationException("В звуковом профиле не выбраны устройства.");
        return "Звуковой профиль: " + scene.Name;
    }
    public string ToggleScenes(AudioScene first, AudioScene second)
    {
        if (Matches(first)) return ApplyScene(second);
        if (Matches(second)) return ApplyScene(first);
        throw new InvalidOperationException("Текущие устройства Windows не совпадают ни с одним из двух профилей. Примените нужный профиль вручную.");
    }
}
public sealed class AudioService : IDisposable
{
    private sealed record Job(Func<AudioController, object?> Action, TaskCompletionSource<object?> Completion, CancellationToken Token);
    private readonly BlockingCollection<Job> _queue = new(32);
    private readonly Thread _thread;
    private bool _disposed;
    public event Action? Changed;
    public AudioService()
    {
        _thread = new(Run) { IsBackground = true, Name = "Звуковые устройства" }; _thread.SetApartmentState(ApartmentState.MTA); _thread.Start();
    }
    private void Run()
    {
        CoreAudioBackend? backend = null;
        try
        {
            backend = new(); backend.Changed += Signal;
            var controller = new AudioController(backend);
            foreach (var job in _queue.GetConsumingEnumerable())
            {
                if (job.Token.IsCancellationRequested || _disposed) { job.Completion.TrySetCanceled(); continue; }
                try { job.Completion.TrySetResult(job.Action(controller)); }
                catch (Exception e) { job.Completion.TrySetException(e is InvalidOperationException ? e : new InvalidOperationException("Не удалось выполнить операцию Core Audio. Проверьте доступность устройства.", e)); }
            }
        }
        catch (Exception initializationError)
        {
            foreach (var job in _queue.GetConsumingEnumerable()) job.Completion.TrySetException(new InvalidOperationException("Windows Audio недоступен в текущем сеансе.", initializationError));
        }
        finally { if (backend is not null) { backend.Changed -= Signal; backend.Dispose(); } }
    }
    private void Signal() { try { Changed?.Invoke(); } catch { } }
    public async Task<T> Invoke<T>(Func<AudioController, T> action, CancellationToken token = default)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(AudioService));
        var completion = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token); linked.CancelAfter(TimeSpan.FromSeconds(8));
        if (!_queue.TryAdd(new(c => action(c), completion, linked.Token))) throw new InvalidOperationException("Очередь звуковых операций занята. Повторите позже.");
        try { return (T)(await completion.Task.WaitAsync(linked.Token).ConfigureAwait(false))!; }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new InvalidOperationException("Истекло время ожидания звукового устройства. Драйвер может завершить уже начатую операцию позже."); }
    }
    public void Dispose()
    {
        if (_disposed) return; _disposed = true; _queue.CompleteAdding();
        while (_queue.TryTake(out var job)) job.Completion.TrySetCanceled();
    }
}

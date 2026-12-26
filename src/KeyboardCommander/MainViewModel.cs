using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Data;
using System.Windows.Threading;

namespace KeyboardCommander;

public sealed record AssignmentRow(Assignment Source, string Profile, string Device, string Registration)
{
    public string Name => Source.Name;
    public string Trigger => Source.TriggerText;
    public string Action => Source.ActionText;
    public string State => Source.StateText;
}
public sealed class MainViewModel : Observable, IDisposable
{
    public ConfigurationStore Store { get; }
    public Configuration Config { get; private set; }
    public bool Demo { get; }
    public AudioService? Audio { get; }
    public SoundpadService Soundpad { get; } = new();
    public ActionEngine? Engine { get; }
    public InputRouter Router { get; } = new();
    public ActionRunner? Runner { get; }
    private AppSettings _settings;
    public AppSettings Settings => _settings;
    public ObservableCollection<KeyboardDevice> Keyboards { get; } = [];
    public ObservableCollection<AssignmentRow> Assignments { get; } = [];
    public ObservableCollection<AssignmentRow> Hotkeys { get; } = [];
    public ObservableCollection<KeyboardProfile> Profiles { get; } = [];
    public ObservableCollection<AudioScene> Scenes { get; } = [];
    public ObservableCollection<AudioDevice> AudioDevices { get; } = [];
    public ObservableCollection<AudioSession> Sessions { get; } = [];
    public ObservableCollection<SoundEntry> Sounds { get; } = [];
    public ICollectionView AssignmentView { get; }
    private readonly Dictionary<Guid, string> _hotkeyStatus = [];
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _audioTimer, _keyboardTimer;
    private bool _refreshingAudio, _refreshingKeyboards, _disposed;
    private KeyboardDevice? _keyboard;
    private string _status = "Готово", _search = "", _soundpadStatus = "Не проверено", _learnText = "Режим назначения выключен";
    public string Status { get => _status; set => Set(ref _status, value); }
    public string Search { get => _search; set { if (Set(ref _search, value)) AssignmentView.Refresh(); } }
    public string SoundpadStatus { get => _soundpadStatus; set => Set(ref _soundpadStatus, value); }
    public string LearnText { get => _learnText; set => Set(ref _learnText, value); }
    public bool Learning { get; private set; }
    private int _learningGeneration;
    public bool Paused => Config.Settings.Paused || !Store.Writable || Demo;
    public string PauseText => Paused ? "Назначения на паузе" : "Назначения включены";
    public string Statistics => $"Клавиатур: {Keyboards.Count(k => k.Connected)}   •   Назначений: {Config.Assignments.Count}   •   Профилей: {Config.Profiles.Count}";
    public string ContextLabel => Demo ? "ДАННЫЕ ПРИМЕРА · ввод, Soundpad и изменения звука отключены" : "Raw Input · совместный режим · обычный ввод не блокируется";
    public KeyboardDevice? SelectedKeyboard { get => _keyboard; set { if (Set(ref _keyboard, value)) { Changed(nameof(DeviceProfileName)); VisualChanged?.Invoke(); } } }
    public string DeviceProfileName => SelectedKeyboard is null ? "Выберите клавиатуру" : Config.Profiles.FirstOrDefault(p => p.Id == DeviceProfile(SelectedKeyboard.Path))?.Name ?? "Профиль не назначен";
    public Guid DeviceProfile(string path) => Config.Devices.FirstOrDefault(d => d.DevicePath.Equals(path, StringComparison.OrdinalIgnoreCase))?.ProfileId ?? Config.ActiveProfileId;
    public event Action? RegistrationChanged;
    public event Action? VisualChanged;
    public event Action<RoutedKey>? LearningKey;
    public Action<string>? Notify { get; set; }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool MessageBeep(uint type);
    public MainViewModel(ConfigurationStore store, Configuration config, bool demo = false)
    {
        Store = store; Config = config; Demo = demo; _settings = config.Settings.Copy(); _dispatcher = Dispatcher.CurrentDispatcher;
        AssignmentView = CollectionViewSource.GetDefaultView(Assignments);
        AssignmentView.Filter = item => item is AssignmentRow row && (Search == "" || (row.Name + " " + row.Trigger + " " + row.Action + " " + row.Profile + " " + row.Device).Contains(Search, StringComparison.CurrentCultureIgnoreCase));
        AssignmentView.SortDescriptions.Add(new(nameof(AssignmentRow.Name), ListSortDirection.Ascending));
        _audioTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _audioTimer.Tick += async (_, _) => { _audioTimer.Stop(); await RefreshAudio(); };
        _keyboardTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _keyboardTimer.Tick += async (_, _) => { _keyboardTimer.Stop(); await RefreshKeyboards(); };
        if (!demo)
        {
            Audio = new(); Audio.Changed += AudioChanged;
            Runner = new(Audio, Soundpad)
            {
                Snapshot = () => _dispatcher.Invoke(() => ConfigurationStore.Clone(Config)),
                SwitchProfile = (id, path) => _dispatcher.InvokeAsync(() => SwitchProfile(id, path)).Task,
                PauseAll = () => _dispatcher.InvokeAsync(() => Pause(true)).Task
            };
            Engine = new(Runner); Engine.Completed += Completed;
            Router.Triggered += a => { _ = Engine.Submit(a); };
        }
        Router.DiagnosticKey += key =>
        {
            if (key.Repeat) return;
            var generation = _learningGeneration;
            _dispatcher.BeginInvoke(() => { if (!_disposed && Learning && generation == _learningGeneration) LearningKey?.Invoke(key); });
        };
        if (demo) PopulateDemo();
        Rebuild();
    }
    public async Task Initialize()
    {
        if (Demo) return;
        await Task.WhenAll(RefreshKeyboards(), RefreshAudio(), DetectSoundpad());
    }
    private void AudioChanged() => _dispatcher.BeginInvoke(() => { if (_disposed) return; _audioTimer.Stop(); _audioTimer.Start(); });
    public void KeyboardChanged(string? removed)
    {
        if (removed is not null) { Router.RemoveDevice(removed); Engine?.CancelDevice(removed); }
        _keyboardTimer.Stop(); _keyboardTimer.Start();
    }
    public async Task RefreshKeyboards()
    {
        if (Demo || _refreshingKeyboards || _disposed) return; _refreshingKeyboards = true;
        try
        {
            var list = await Task.Run(KeyboardCatalog.Enumerate);
            foreach (var old in Keyboards.Where(d => d.Connected && !list.Any(next => next.Path.Equals(d.Path, StringComparison.OrdinalIgnoreCase))).ToArray()) Engine?.CancelDevice(old.Path);
            var selected = SelectedKeyboard?.Path;
            foreach (var saved in Config.Devices)
                if (!list.Any(d => d.Path.Equals(saved.DevicePath, StringComparison.OrdinalIgnoreCase))) list.Add(new() { Path = saved.DevicePath, Name = saved.Name == "" ? "Сохранённая клавиатура" : saved.Name, Connected = false });
            Keyboards.Clear(); foreach (var d in list) Keyboards.Add(d);
            SelectedKeyboard = Keyboards.FirstOrDefault(k => k.Path == selected) ?? Keyboards.FirstOrDefault(k => Config.Devices.Any(d => d.Controller && d.DevicePath == k.Path)) ?? Keyboards.FirstOrDefault();
            Rebuild();
        }
        catch { Status = "Не удалось прочитать клавиатуры Windows. Обновите список вручную."; }
        finally { _refreshingKeyboards = false; }
    }
    public async Task RefreshAudio()
    {
        if (Demo || Audio is null || _refreshingAudio || _disposed) return; _refreshingAudio = true;
        try
        {
            var snapshot = await Audio.Invoke(c => (Devices: c.Devices(true), Sessions: c.Sessions(true)));
            AudioDevices.Clear(); foreach (var d in snapshot.Devices) AudioDevices.Add(d);
            Sessions.Clear(); foreach (var s in snapshot.Sessions) Sessions.Add(s);
        }
        catch (InvalidOperationException e) { Status = e.Message; }
        catch { Status = "Не удалось обновить сведения о звуке Windows."; }
        finally { _refreshingAudio = false; }
    }
    public async Task DetectSoundpad()
    {
        if (Demo) return;
        var path = await Task.Run(() => SoundpadService.Detect(Config.Settings.SoundpadPath));
        Settings.SoundpadPath = path;
        SoundpadStatus = path == "" ? "Soundpad не найден. Остальные функции доступны." : SoundpadService.IsRunning ? "Soundpad установлен и запущен; интерфейс ещё не проверен." : "Soundpad установлен, но не запущен.";
    }
    public async Task RefreshSounds()
    {
        if (Demo) return;
        var sounds = await Soundpad.Sounds(); Sounds.Clear(); foreach (var s in sounds) Sounds.Add(s);
        SoundpadStatus = $"Официальный интерфейс доступен. Звуков в списке: {sounds.Count}.";
    }
    public void Commit(Action<Configuration> change)
    {
        if (Demo) throw new InvalidOperationException("В демонстрационном режиме изменения не сохраняются.");
        var next = ConfigurationStore.Clone(Config); change(next); Rules.Validate(next); Store.Save(next);
        Config = next; _settings = next.Settings.Copy(); Changed(nameof(Settings)); Rebuild();
    }
    public void Rebuild()
    {
        var selectedProfileId = Config.ActiveProfileId;
        Profiles.Clear(); foreach (var p in Config.Profiles) Profiles.Add(p);
        Scenes.Clear(); foreach (var s in Config.AudioScenes) Scenes.Add(s);
        foreach (var keyboard in Keyboards)
        {
            var binding = Config.Devices.FirstOrDefault(d => d.DevicePath.Equals(keyboard.Path, StringComparison.OrdinalIgnoreCase));
            keyboard.ProfileName = Config.Profiles.FirstOrDefault(p => p.Id == binding?.ProfileId)?.Name ?? "Не назначен";
            keyboard.RoleText = binding?.Primary == true ? "Основная клавиатура" : binding?.Controller == true ? "Пульт · совместный режим" : "Без назначений";
            keyboard.Changed(nameof(KeyboardDevice.ProfileName)); keyboard.Changed(nameof(KeyboardDevice.RoleText));
        }
        Router.Rebuild(Config, Keyboards); Router.Paused = Paused || Demo; Router.DiagnosticsEnabled = Learning;
        Engine?.Pause(Paused || Learning);
        RebuildRows(); Changed(nameof(Paused)); Changed(nameof(PauseText)); Changed(nameof(Statistics)); Changed(nameof(DeviceProfileName));
        RegistrationChanged?.Invoke(); VisualChanged?.Invoke();
    }
    private void RebuildRows()
    {
        Assignments.Clear(); Hotkeys.Clear();
        foreach (var assignment in Config.Assignments)
        {
            var profile = Config.Profiles.FirstOrDefault(p => p.Id == assignment.ProfileId)?.Name ?? "Не найден";
            var device = assignment.GlobalHotkey ? "Все источники Windows" : Keyboards.FirstOrDefault(d => d.Path == assignment.DevicePath)?.Name ?? "Сохранённое устройство";
            var registration = !assignment.Enabled ? "Выключено" : assignment.ProfileId != Config.ActiveProfileId ? "Другой профиль" : _hotkeyStatus.GetValueOrDefault(assignment.Id, "Не зарегистрировано");
            var row = new AssignmentRow(assignment, profile, device, registration);
            Assignments.Add(row); if (assignment.GlobalHotkey) Hotkeys.Add(row);
        }
    }
    public void SetHotkeyStatus(Dictionary<Guid, string> statuses)
    { _hotkeyStatus.Clear(); foreach (var pair in statuses) _hotkeyStatus[pair.Key] = pair.Value; RebuildRows(); }
    public void Learn(bool enabled, string message = "")
    {
        _learningGeneration++;
        Learning = enabled; LearnText = enabled ? message : "Режим назначения выключен";
        if (!enabled) foreach (var keyboard in Keyboards) keyboard.LastKey = "Режим проверки выключен";
        Router.DiagnosticsEnabled = enabled; Engine?.Pause(Paused || enabled); RegistrationChanged?.Invoke();
    }
    public void Pause(bool paused)
    {
        if (!paused && !Store.Writable) throw new InvalidOperationException("Сначала восстановите конфигурацию. Назначения остаются отключены.");
        Config.Settings.Paused = paused; _settings.Paused = paused; Rebuild();
        Status = paused ? "Все назначения отключены. Обычный ввод клавиатур не блокируется." : "Назначения включены.";
        if (!Demo && Store.Writable) try { Store.Save(Config); } catch { Status += " Сохранить состояние на диск не удалось."; }
    }
    public void SwitchProfile(Guid id, string device = "")
    {
        if (!Config.Profiles.Any(p => p.Id == id)) throw new InvalidOperationException("Профиль не найден.");
        Commit(c =>
        {
            if (device == "") c.ActiveProfileId = id;
            else { var binding = c.Devices.FirstOrDefault(d => d.DevicePath == device) ?? throw new InvalidOperationException("Привязка клавиатуры не найдена."); binding.ProfileId = id; }
        });
        ActionMessage("Профиль: " + Config.Profiles.First(p => p.Id == id).Name);
    }
    private void Completed(ExecutionResult result) => _dispatcher.BeginInvoke(() => { if (!_disposed) ActionMessage(result.Message); });
    public void ActionMessage(string message)
    {
        Status = message;
        if (Config.Settings.Notifications) Notify?.Invoke(message);
        if (!Demo && Config.Settings.ConfirmationSound && (message.StartsWith("Микрофон:", StringComparison.Ordinal) || message.StartsWith("Звуковой профиль:", StringComparison.Ordinal))) MessageBeep(0xFFFFFFFF);
    }
    public async Task TestAssignment(Assignment assignment)
    {
        if (Demo || Engine is null) throw new InvalidOperationException("В тестовом представлении реальные действия отключены.");
        if (Paused || Learning) throw new InvalidOperationException("Сначала завершите режим назначения и снимите паузу.");
        var result = await Engine.Submit(assignment); Status = result.Message;
    }
    public void SaveSettings()
    {
        if (Demo) return;
        if (!Store.Writable) throw new InvalidOperationException("Сначала восстановите настройки.");
        var desired = Settings.Copy(); desired.Paused = Config.Settings.Paused; var prior = Config.Settings.Copy();
        StartupRegistration.Apply(desired.StartWithWindows);
        try { Commit(c => c.Settings = desired); }
        catch { StartupRegistration.Apply(prior.StartWithWindows); throw; }
    }
    private void PopulateDemo()
    {
        var profile = Config.Profiles[0]; profile.Name = "Управление звуком";
        Config.Profiles.Add(new() { Name = "Работа" }); Config.Profiles.Add(new() { Name = "Игры" });
        var main = new KeyboardDevice { Path = "ПРИМЕР:основная", Name = "Основная клавиатура", Manufacturer = "Данные примера", VidPid = "VID 0000 / PID 0001" };
        var deck = new KeyboardDevice { Path = "ПРИМЕР:пульт", Name = "Дополнительная клавиатура", Manufacturer = "Данные примера", VidPid = "VID 0000 / PID 0002", Connection = "Демонстрационный источник" };
        Keyboards.Add(main); Keyboards.Add(deck);
        Config.Devices.Add(new() { DevicePath = main.Path, Name = main.Name, Primary = true, ProfileId = profile.Id });
        Config.Devices.Add(new() { DevicePath = deck.Path, Name = deck.Name, Controller = true, ProfileId = profile.Id, Layout = LayoutKind.Tkl });
        foreach (var (scan, vk, name, kind, color) in new[] { (0x3B,0x70,"Приветствие",ActionKind.SoundPlay,"#266ED4"), (0x3C,0x71,"Сменить микрофон",ActionKind.AudioCycle,"#16868D"), (0x3D,0x72,"Микрофон: звук",ActionKind.AudioToggleMute,"#9B6740"), (0x3E,0x73,"Остановить звук",ActionKind.SoundStop,"#7155B8") })
            Config.Assignments.Add(new() { Name = name, DevicePath = deck.Path, KeyToken = $"SC:{scan:X4}", VirtualKey = vk, ProfileId = profile.Id, Color = color, Steps = [new() { Kind = kind, Value = kind == ActionKind.SoundPlay ? 1 : 50, DeviceIds = kind == ActionKind.AudioCycle ? ["микрофон1", "микрофон2"] : [] }] });
        Config.Assignments.Add(new() { Name = "Основной / беспроводной микрофон", GlobalHotkey = true, VirtualKey = 0x4D, Modifiers = Modifiers.Control | Modifiers.Alt, ProfileId = profile.Id, Steps = [new() { Kind = ActionKind.AudioCycle, DeviceIds = ["микрофон1", "микрофон2"] }] });
        AudioDevices.Add(new("микрофон1", "Основной микрофон", AudioFlow.Recording, 1, true, true, 82, false));
        AudioDevices.Add(new("микрофон2", "Микрофон беспроводных наушников", AudioFlow.Recording, 1, false, false, 90, false));
        AudioDevices.Add(new("вывод1", "Основные наушники", AudioFlow.Playback, 1, true, true, 46, false));
        AudioDevices.Add(new("вывод2", "Беспроводные наушники", AudioFlow.Playback, 1, false, false, 55, false));
        Config.AudioScenes.Add(new() { Name = "За компьютером", CaptureId = "микрофон1", PlaybackId = "вывод1" });
        Config.AudioScenes.Add(new() { Name = "Отошёл от компьютера", CaptureId = "микрофон2", PlaybackId = "вывод2" });
        Sounds.Add(new(1, "Приветствие · пример")); Sounds.Add(new(2, "Короткий сигнал · пример")); Sounds.Add(new(3, "Аплодисменты · пример"));
        SoundpadStatus = "Данные примера. Связь с Soundpad не выполнялась."; SelectedKeyboard = deck;
        Status = "Демонстрационные данные. Физический ввод и изменения аудио отключены.";
    }
    public void Dispose()
    {
        if (_disposed) return; _disposed = true; _audioTimer.Stop(); _keyboardTimer.Stop();
        if (Engine is not null) { Engine.Completed -= Completed; Engine.Dispose(); }
        if (Audio is not null) { Audio.Changed -= AudioChanged; Audio.Dispose(); }
        Soundpad.Dispose(); Router.Clear(); Notify = null;
    }
}

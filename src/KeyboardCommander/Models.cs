using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace KeyboardCommander;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    { if (EqualityComparer<T>.Default.Equals(field, value)) return false; field = value; Changed(name); return true; }
    public void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}
[Flags] public enum Modifiers { None = 0, Alt = 1, Control = 2, Shift = 4, Windows = 8 }
public enum LayoutKind { Full, Tkl, Compact, NumberPad }
public enum ActionKind
{
    SoundPlay, SoundStop, SoundPause, SoundReplay, SoundVolume,
    AudioDefault, AudioCycle, AudioMute, AudioUnmute, AudioToggleMute, AudioVolume, AudioVolumeStep,
    SessionVolume, SessionVolumeStep, SessionToggleMute, ApplyAudioScene, ToggleAudioScenes,
    Launch, OpenFile, OpenFolder, OpenWebsite, MediaPause, MediaNext, MediaPrevious, MediaStop,
    SendKeys, InsertText, SwitchProfile, Notify, PauseAssignments
}
public enum AudioFlow { Playback = 0, Recording = 1 }
public enum AudioRole { General = 0, Communications = 2, Both = 3 }
public static class Names
{
    public static string Action(ActionKind kind) => kind switch
    {
        ActionKind.SoundPlay => "Soundpad: воспроизвести звук", ActionKind.SoundStop => "Soundpad: остановить",
        ActionKind.SoundPause => "Soundpad: пауза / продолжить", ActionKind.SoundReplay => "Soundpad: повторить звук", ActionKind.SoundVolume => "Soundpad: громкость динамиков",
        ActionKind.AudioDefault => "Назначить звуковое устройство", ActionKind.AudioCycle => "Переключить звуковые устройства",
        ActionKind.AudioMute => "Отключить звук устройства", ActionKind.AudioUnmute => "Включить звук устройства", ActionKind.AudioToggleMute => "Переключить отключение звука",
        ActionKind.AudioVolume => "Установить громкость устройства", ActionKind.AudioVolumeStep => "Изменить громкость устройства",
        ActionKind.SessionVolume => "Громкость приложения", ActionKind.SessionVolumeStep => "Изменить громкость приложения", ActionKind.SessionToggleMute => "Звук приложения: включить / выключить",
        ActionKind.ApplyAudioScene => "Применить звуковой профиль", ActionKind.ToggleAudioScenes => "Переключить звуковые профили",
        ActionKind.Launch => "Запустить программу", ActionKind.OpenFile => "Открыть файл", ActionKind.OpenFolder => "Открыть папку", ActionKind.OpenWebsite => "Открыть сайт",
        ActionKind.MediaPause => "Мультимедиа: воспроизведение / пауза", ActionKind.MediaNext => "Мультимедиа: следующая композиция", ActionKind.MediaPrevious => "Мультимедиа: предыдущая композиция", ActionKind.MediaStop => "Мультимедиа: остановить",
        ActionKind.SendKeys => "Отправить сочетание клавиш", ActionKind.InsertText => "Вставить заданный текст", ActionKind.SwitchProfile => "Переключить профиль назначений",
        ActionKind.PauseAssignments => "Аварийно отключить назначения", _ => "Показать уведомление"
    };
    public static string Icon(ActionKind kind) => kind.ToString().StartsWith("Sound", StringComparison.Ordinal) ? "♫" :
        kind.ToString().StartsWith("Audio", StringComparison.Ordinal) || kind.ToString().StartsWith("Session", StringComparison.Ordinal) ? "◉" : kind == ActionKind.Launch ? "↗" : "⌘";
    public static string Layout(LayoutKind kind) => kind switch { LayoutKind.Full => "Полноразмерная", LayoutKind.Tkl => "Без цифрового блока", LayoutKind.Compact => "Компактная", _ => "Цифровой блок" };
    public static string Role(AudioRole role) => role switch { AudioRole.General => "Обычное устройство", AudioRole.Communications => "Устройство связи", _ => "Обычное и для связи" };
    public static string Flow(AudioFlow flow) => flow == AudioFlow.Recording ? "Микрофон" : "Воспроизведение";
}
public sealed class AppSettings
{
    public bool StartWithWindows { get; set; }
    public bool StartMinimized { get; set; }
    public bool CloseToTray { get; set; }
    public bool Notifications { get; set; } = true;
    public bool ConfirmationSound { get; set; }
    public bool Paused { get; set; }
    public string SoundpadPath { get; set; } = "";
    public List<string> QuickMicrophones { get; set; } = [];
    public AppSettings Copy() => new() { StartWithWindows = StartWithWindows, StartMinimized = StartMinimized, CloseToTray = CloseToTray,
        Notifications = Notifications, ConfirmationSound = ConfirmationSound, Paused = Paused, SoundpadPath = SoundpadPath, QuickMicrophones = [.. QuickMicrophones] };
}
public sealed class KeyboardProfile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Новый профиль";
    public override string ToString() => Name;
}
public sealed class DeviceBinding
{
    public string DevicePath { get; set; } = "";
    public string Name { get; set; } = "";
    public Guid ProfileId { get; set; }
    public bool Primary { get; set; }
    public bool Controller { get; set; }
    public LayoutKind Layout { get; set; } = LayoutKind.Full;
}
public sealed class ActionStep
{
    public ActionKind Kind { get; set; } = ActionKind.Notify;
    public string Target { get; set; } = "";
    public string Arguments { get; set; } = "";
    public List<string> DeviceIds { get; set; } = [];
    public AudioFlow Flow { get; set; } = AudioFlow.Recording;
    public AudioRole Role { get; set; } = AudioRole.Both;
    public int Value { get; set; } = 50;
    public int DelayMilliseconds { get; set; }
    public bool Speakers { get; set; } = true;
    public bool Microphone { get; set; }
    public int VirtualKey { get; set; } = 0x4D;
    public Modifiers Modifiers { get; set; } = Modifiers.Control | Modifiers.Alt;
    [JsonIgnore] public string Summary => Names.Icon(Kind) + "  " + Names.Action(Kind);
}
public sealed class Assignment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProfileId { get; set; }
    public string Name { get; set; } = "Новое назначение";
    public string DevicePath { get; set; } = "";
    public bool GlobalHotkey { get; set; }
    public string KeyToken { get; set; } = "";
    public int VirtualKey { get; set; } = 0x4D;
    public Modifiers Modifiers { get; set; }
    public bool Enabled { get; set; } = true;
    public bool Repeat { get; set; }
    public string Color { get; set; } = "#286ED3";
    public List<ActionStep> Steps { get; set; } = [new()];
    [JsonIgnore] public string TriggerText => Gesture.Format(VirtualKey, Modifiers) + (GlobalHotkey ? " · глобально" : " · " + KeyToken);
    [JsonIgnore] public string ActionText => Steps.Count == 1 ? Names.Action(Steps[0].Kind) : $"Последовательность: {Steps.Count} действий";
    [JsonIgnore] public string StateText => Enabled ? "Включено" : "Выключено";
    public Assignment Copy(bool newIdentity = false)
    { var copy = JsonSerializer.Deserialize<Assignment>(JsonSerializer.Serialize(this))!; if (newIdentity) copy.Id = Guid.NewGuid(); return copy; }
}
public sealed class AudioScene
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Звуковой профиль";
    public string CaptureId { get; set; } = "";
    public string PlaybackId { get; set; } = "";
    public int CaptureVolume { get; set; } = 80;
    public int PlaybackVolume { get; set; } = 50;
    public bool BothRoles { get; set; } = true;
    public override string ToString() => Name;
}
public sealed class Configuration
{
    public int SchemaVersion { get; set; } = 1;
    public AppSettings Settings { get; set; } = new();
    public Guid ActiveProfileId { get; set; }
    public List<KeyboardProfile> Profiles { get; set; } = [];
    public List<DeviceBinding> Devices { get; set; } = [];
    public List<Assignment> Assignments { get; set; } = [];
    public List<AudioScene> AudioScenes { get; set; } = [];
    public static Configuration Empty()
    { var profile = new KeyboardProfile { Name = "Основной профиль" }; return new() { Profiles = [profile], ActiveProfileId = profile.Id }; }
}
public sealed class KeyboardDevice : Observable
{
    public nint Handle { get; init; }
    public string Path { get; init; } = "";
    public string Name { get; init; } = "Клавиатура Windows";
    public string Manufacturer { get; init; } = "Не указан";
    public string VidPid { get; init; } = "Не сообщается";
    public string Connection { get; init; } = "HID; тип подключения неизвестен";
    public bool Connected { get; set; } = true;
    public bool Ambiguous { get; set; }
    public string ProfileName { get; set; } = "Не назначен";
    public string RoleText { get; set; } = "Наблюдение без назначений";
    private string _lastKey = "Режим проверки выключен";
    public string LastKey { get => _lastKey; set => Set(ref _lastKey, value); }
    public string StateText => Ambiguous ? "Неоднозначный источник" : Connected ? "Подключена" : "Отключена";
    public override string ToString() => Name;
}
public sealed record AudioDevice(string Id, string Name, AudioFlow Flow, uint State, bool Default, bool Communications, int Volume, bool Muted)
{
    public bool Available => State == 1;
    public string KindText => Names.Flow(Flow);
    public string StateText => State switch { 1 => "Подключено", 2 => "Отключено в Windows", 4 => "Не обнаружено", 8 => "Не подключено", _ => "Неизвестно" };
    public string DefaultText => Default && Communications ? "Обычное и связь" : Default ? "Обычное" : Communications ? "Связь" : "Нет";
    public string MuteText => !Available || Volume < 0 ? "Нет данных" : Muted ? "Отключён" : "Включён";
    public string VolumeText => Volume < 0 ? "Нет данных" : Volume + "%";
    public override string ToString() => Name + (Available ? "" : " — недоступно");
}
public sealed record AudioSession(string DeviceId, string InstanceId, string Application, int ProcessId, int Volume, bool Muted)
{ public string MuteText => Muted ? "Отключён" : "Включён"; public override string ToString() => Application; }
public sealed record SoundEntry(int Index, string Title) { public override string ToString() => $"{Index}. {Title}"; }
public sealed record RawKey(nint Device, string DevicePath, ushort Scan, ushort Flags, ushort VirtualKey, uint Extra)
{
    public bool IsUp => (Flags & 1) != 0;
    public string Token => Scan == 0 ? $"VK:{VirtualKey:X2}" : $"SC:{((Flags & 4) != 0 ? "E1:" : (Flags & 2) != 0 ? "E0:" : "")}{Scan:X4}";
}
public static class Gesture
{
    public static string KeyName(int vk) => vk is >= 0x70 and <= 0x87 ? "F" + (vk - 0x6F) : vk is >= 0x41 and <= 0x5A || vk is >= 0x30 and <= 0x39 ? ((char)vk).ToString() : vk switch
    { 0x1B => "Esc", 0x20 => "Пробел", 0x0D => "Enter", 0x09 => "Tab", 0x08 => "Backspace", 0x13 => "Pause", 0x2E => "Delete", 0x2D => "Insert", 0x25 => "←", 0x26 => "↑", 0x27 => "→", 0x28 => "↓", _ => $"Клавиша {vk:X2}" };
    public static string Format(int vk, Modifiers mods) => string.Join(" + ", new[] { mods.HasFlag(Modifiers.Control) ? "Ctrl" : "", mods.HasFlag(Modifiers.Alt) ? "Alt" : "", mods.HasFlag(Modifiers.Shift) ? "Shift" : "", mods.HasFlag(Modifiers.Windows) ? "Win" : "", KeyName(vk) }.Where(s => s != ""));
    public static Modifiers ModifierFor(int vk) => vk switch { 0x10 or 0xA0 or 0xA1 => Modifiers.Shift, 0x11 or 0xA2 or 0xA3 => Modifiers.Control, 0x12 or 0xA4 or 0xA5 => Modifiers.Alt, 0x5B or 0x5C => Modifiers.Windows, _ => Modifiers.None };
    public static bool IsVolume(ActionKind kind) => kind is ActionKind.AudioVolumeStep or ActionKind.SessionVolumeStep;
    public static bool AllowedGlobal(int vk, Modifiers mods) => vk is > 0 and < 255 && vk != 0x7B && ModifierFor(vk) == 0 && mods != 0 && !mods.HasFlag(Modifiers.Windows) &&
        !(mods.HasFlag(Modifiers.Alt) && (vk == 0x09 || vk == 0x1B || vk == 0x73)) && !(mods.HasFlag(Modifiers.Control) && (vk == 0x1B || vk == 0x2E && mods.HasFlag(Modifiers.Alt)));
}

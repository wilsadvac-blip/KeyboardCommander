using System.IO;
using System.Text.Json;

namespace KeyboardCommander;

public static class Rules
{
    public static string Assignment(Assignment a)
    {
        if (a.Id == Guid.Empty || a.ProfileId == Guid.Empty || string.IsNullOrWhiteSpace(a.Name) || a.Name.Length > 100) return "Укажите название и профиль назначения.";
        if (a.GlobalHotkey ? !Gesture.AllowedGlobal(a.VirtualKey, a.Modifiers) : string.IsNullOrWhiteSpace(a.DevicePath) || !ValidToken(a.KeyToken)) return "Укажите допустимую клавишу. Защищённые системные сочетания и F12 глобально не назначаются.";
        if (((int)a.Modifiers & ~15) != 0) return "Недопустимые модификаторы клавиши.";
        if (a.Steps is null || a.Steps.Count is < 1 or > 8 || a.Steps.Sum(s => s.DelayMilliseconds) > 10000) return "Допустимо от 1 до 8 действий с общей задержкой до 10 секунд.";
        if (a.Repeat && (a.Steps.Count != 1 || !Gesture.IsVolume(a.Steps[0].Kind))) return "Повтор допускается только для одного действия изменения громкости.";
        if (a.Color.Length != 7 || a.Color[0] != '#' || !a.Color[1..].All(Uri.IsHexDigit)) return "Укажите цвет в формате #286ED3.";
        foreach (var step in a.Steps)
        {
            if (!Enum.IsDefined(step.Kind) || step.DelayMilliseconds is < 0 or > 3000 || step.Target.Length > 4000 || step.Arguments.Length > 4096 || step.DeviceIds.Count > 32) return "Некорректные параметры действия.";
            if (step.Kind == ActionKind.SoundPlay && step.Value is < 1 or > 100000) return "Номер звука должен быть от 1 до 100000.";
            if (step.Kind == ActionKind.SoundPlay && !step.Speakers && !step.Microphone) return "Выберите хотя бы одну линию воспроизведения Soundpad.";
            if (step.Kind is ActionKind.AudioVolume or ActionKind.SessionVolume or ActionKind.SoundVolume && step.Value is < 0 or > 100) return "Громкость должна быть от 0 до 100%.";
            if (Gesture.IsVolume(step.Kind) && (step.Value == 0 || step.Value is < -25 or > 25)) return "Шаг громкости: от −25 до 25, кроме нуля.";
            if (step.Kind == ActionKind.OpenWebsite && (!Uri.TryCreate(step.Target, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))) return "Адрес сайта должен начинаться с http:// или https://.";
            if (step.Kind is ActionKind.AudioDefault or ActionKind.AudioCycle && step.DeviceIds.Count == 0) return "Выберите целевые устройства.";
            if (step.Kind is ActionKind.AudioDefault or ActionKind.AudioCycle && (step.DeviceIds.Any(string.IsNullOrWhiteSpace) || step.DeviceIds.Distinct().Count() != step.DeviceIds.Count)) return "Список устройств содержит пустые или повторяющиеся элементы.";
            if (step.Kind is ActionKind.Launch or ActionKind.OpenFile or ActionKind.OpenFolder or ActionKind.InsertText or ActionKind.SessionVolume or ActionKind.SessionVolumeStep or ActionKind.SessionToggleMute && string.IsNullOrWhiteSpace(step.Target)) return "Укажите цель или текст действия.";
            if (step.Kind is ActionKind.ApplyAudioScene or ActionKind.ToggleAudioScenes or ActionKind.SwitchProfile && !Guid.TryParse(step.Target, out _)) return "Выберите профиль для действия.";
            if (step.Kind == ActionKind.ToggleAudioScenes && (!Guid.TryParse(step.Arguments, out _) || step.Target == step.Arguments)) return "Выберите два разных звуковых профиля.";
            if (step.Kind == ActionKind.SendKeys && !Gesture.AllowedGlobal(step.VirtualKey, step.Modifiers)) return "Недопустимое или защищённое сочетание для отправки.";
        }
        return "";
    }
    public static bool ValidToken(string token) => System.Text.RegularExpressions.Regex.IsMatch(token ?? "", @"^(SC:(E0:|E1:)?[0-9A-F]{4}|VK:[0-9A-F]{2})$");
    public static void Validate(Configuration config)
    {
        if (config.SchemaVersion != 1 || config.Profiles.Count is < 1 or > 100 || config.Assignments.Count > 2000 || config.Devices.Count > 100 || config.AudioScenes.Count > 100) throw new InvalidDataException("Неподдерживаемый или слишком большой комплект настроек.");
        if (config.Profiles.Any(p => p.Id == Guid.Empty || string.IsNullOrWhiteSpace(p.Name) || p.Name.Length > 100) || config.Profiles.Select(p => p.Id).Distinct().Count() != config.Profiles.Count || !config.Profiles.Any(p => p.Id == config.ActiveProfileId)) throw new InvalidDataException("Профили повреждены.");
        if (config.Devices.Select(d => d.DevicePath.ToUpperInvariant()).Distinct().Count() != config.Devices.Count || config.Devices.Count(d => d.Primary) > 1 || config.Devices.Any(d => d.Primary && d.Controller || string.IsNullOrWhiteSpace(d.DevicePath) || !config.Profiles.Any(p => p.Id == d.ProfileId))) throw new InvalidDataException("Привязки устройств повреждены.");
        if (config.Assignments.Select(a => a.Id).Distinct().Count() != config.Assignments.Count || config.Assignments.Any(a => Assignment(a) != "" || !config.Profiles.Any(p => p.Id == a.ProfileId))) throw new InvalidDataException("Назначения повреждены.");
        if (config.AudioScenes.Select(s => s.Id).Distinct().Count() != config.AudioScenes.Count || config.AudioScenes.Any(s => s.Id == Guid.Empty || string.IsNullOrWhiteSpace(s.Name) || s.CaptureVolume is < 0 or > 100 || s.PlaybackVolume is < 0 or > 100)) throw new InvalidDataException("Звуковые профили повреждены.");
    }
}
public sealed class ConfigurationStore(string directory)
{
    public string DirectoryPath { get; } = Path.GetFullPath(directory);
    public string FilePath => Path.Combine(DirectoryPath, "settings.json");
    public bool Writable { get; private set; } = true;
    public string Warning { get; private set; } = "";
    public static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    public static Configuration Clone(Configuration c) => JsonSerializer.Deserialize<Configuration>(JsonSerializer.Serialize(c))!;
    public Configuration Load()
    {
        if (!File.Exists(FilePath)) return Configuration.Empty();
        try { return Read(FilePath); }
        catch
        {
            Writable = false; Warning = "Настройки повреждены или недоступны. Назначения отключены; исходный файл не изменён.";
            try { var backup = Read(FilePath + ".bak"); Warning += " Найдена резервная копия."; return backup; }
            catch { return Configuration.Empty(); }
        }
    }
    public static Configuration Read(string file)
    {
        if (new FileInfo(file).Length > 8 * 1024 * 1024) throw new InvalidDataException();
        var config = JsonSerializer.Deserialize<Configuration>(File.ReadAllText(file), JsonOptions) ?? throw new InvalidDataException(); Rules.Validate(config); return config;
    }
    public void Save(Configuration config)
    {
        if (!Writable) throw new InvalidOperationException("Подтвердите восстановление конфигурации перед сохранением.");
        Rules.Validate(config); Directory.CreateDirectory(DirectoryPath);
        var temp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            { JsonSerializer.Serialize(stream, config, JsonOptions); stream.Flush(true); }
            if (File.Exists(FilePath)) File.Replace(temp, FilePath, FilePath + ".bak", true); else File.Move(temp, FilePath);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    public void Recover(Configuration config)
    {
        Directory.CreateDirectory(DirectoryPath);
        if (File.Exists(FilePath)) File.Copy(FilePath, FilePath + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff"));
        Writable = true;
        try { Save(config); Warning = ""; } catch { Writable = false; throw; }
    }
    public static Configuration ForImport(Configuration config)
    {
        var safe = Clone(config); safe.Settings = new() { Paused = true };
        foreach (var d in safe.Devices) { d.Controller = false; d.Primary = false; }
        foreach (var a in safe.Assignments) a.Enabled = false;
        return safe;
    }
}

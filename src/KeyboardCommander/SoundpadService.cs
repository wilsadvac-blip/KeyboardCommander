using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;

namespace KeyboardCommander;

public sealed class SoundpadService : IDisposable
{
    private readonly SemaphoreSlim _serial = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly string _pipeName;
    public SoundpadService(string pipeName = "sp_remote_control") => _pipeName = pipeName;
    public static bool IsRunning
    {
        get { var processes = Process.GetProcessesByName("Soundpad"); var found = processes.Length > 0; foreach (var p in processes) p.Dispose(); return found; }
    }
    public static string Detect(string configured = "")
    {
        if (ValidExecutable(configured)) return Path.GetFullPath(configured);
        foreach (var process in Process.GetProcessesByName("Soundpad"))
        {
            try { var file = process.MainModule?.FileName ?? ""; if (ValidExecutable(file)) return file; }
            catch { }
            finally { process.Dispose(); }
        }
        var libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var steam = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
        { if (steam?.GetValue("SteamPath") is string steamPath) libraries.Add(steamPath); }
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        libraries.Add(Path.Combine(programFiles, "Steam"));
        foreach (var root in libraries.ToArray())
        {
            var file = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            try
            {
                if (File.Exists(file) && new FileInfo(file).Length < 1024 * 1024)
                    foreach (Match m in Regex.Matches(File.ReadAllText(file), "\"path\"\\s*\"([^\"]+)\"")) libraries.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
            }
            catch { }
        }
        foreach (var library in libraries)
        { var candidate = Path.Combine(library, "steamapps", "common", "Soundpad", "Soundpad.exe"); if (ValidExecutable(candidate)) return candidate; }
        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), programFiles })
        { var candidate = Path.Combine(root, "Soundpad", "Soundpad.exe"); if (ValidExecutable(candidate)) return candidate; }
        return "";
    }
    public static bool ValidExecutable(string path) => path != "" && Path.GetFileName(path).Equals("Soundpad.exe", StringComparison.OrdinalIgnoreCase) && File.Exists(path);
    public static void Launch(string path)
    {
        if (!ValidExecutable(path)) throw new InvalidOperationException("Soundpad не найден. Укажите путь к установленному Soundpad.exe.");
        if (IsRunning) throw new InvalidOperationException("Soundpad уже запущен. Второй запуск не требуется.");
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = false });
    }
    public async Task<string> Request(string command, CancellationToken token = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token, _stop.Token); timeout.CancelAfter(TimeSpan.FromSeconds(3));
        await _serial.WaitAsync(timeout.Token).ConfigureAwait(false);
        try
        {
            await Task.Delay(2, timeout.Token).ConfigureAwait(false);
            using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
            // A newly connected client can report its initial byte read mode even for a message pipe.
            try { pipe.ReadMode = PipeTransmissionMode.Message; }
            catch (IOException) { throw new InvalidOperationException("Эта версия канала Soundpad несовместима. Команда не отправлена. Используйте совместимую версию Soundpad."); }
            var data = Encoding.UTF8.GetBytes(command);
            await pipe.WriteAsync(data, timeout.Token).ConfigureAwait(false); await pipe.FlushAsync(timeout.Token).ConfigureAwait(false);
            using var result = new MemoryStream(); var buffer = new byte[8192];
            do
            {
                var read = await pipe.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
                if (read == 0) throw new InvalidOperationException("Soundpad закрыл канал без подтверждения.");
                result.Write(buffer, 0, read); if (result.Length > 8 * 1024 * 1024) throw new InvalidOperationException("Список Soundpad слишком большой для безопасного чтения.");
            } while (!pipe.IsMessageComplete);
            return Encoding.UTF8.GetString(result.ToArray()).TrimEnd('\0', '\r', '\n');
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && !_stop.IsCancellationRequested) { throw new InvalidOperationException("Soundpad не ответил за отведённое время. Проверьте, что он запущен в том же пользовательском сеансе."); }
        catch (IOException) { throw new InvalidOperationException("Не удалось связаться с Soundpad. Запустите его и проверьте одинаковый уровень прав приложений."); }
        catch (UnauthorizedAccessException) { throw new InvalidOperationException("Windows запретила доступ к каналу Soundpad. Используйте одинаковый обычный пользовательский контекст приложений."); }
        finally { _serial.Release(); }
    }
    public static string Command(ActionStep step) => step.Kind switch
    {
        ActionKind.SoundPlay when step.Value is >= 1 and <= 100000 => $"DoPlaySound({step.Value},{step.Speakers.ToString().ToLowerInvariant()},{step.Microphone.ToString().ToLowerInvariant()})",
        ActionKind.SoundStop => "DoStopSound()", ActionKind.SoundPause => "DoTogglePause()", ActionKind.SoundReplay => "DoPlayCurrentSoundAgain()",
        ActionKind.SoundVolume when step.Value is >= 0 and <= 100 => $"SetVolume({step.Value})",
        _ => throw new InvalidOperationException("Недопустимая команда Soundpad.")
    };
    public async Task<string> Execute(ActionStep step, CancellationToken token)
    {
        var reply = await Request(Command(step), token).ConfigureAwait(false);
        if (!reply.StartsWith("R-200", StringComparison.Ordinal)) throw new InvalidOperationException(reply.StartsWith("R-404", StringComparison.Ordinal) ? "Команда не поддерживается этой версией Soundpad." : "Soundpad отклонил действие. Проверьте индекс звука и доступность проигрывателя.");
        return "Команда подтверждена Soundpad.";
    }
    public async Task<List<SoundEntry>> Sounds(CancellationToken token = default) => ParseSounds(await Request("GetSoundlist()", token).ConfigureAwait(false));
    public static List<SoundEntry> ParseSounds(string xml)
    {
        xml = xml.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        if (xml.Length > 8 * 1024 * 1024 || !xml.TrimStart().StartsWith('<')) throw new InvalidOperationException("Soundpad не предоставил XML-список. Можно назначить звук вручную по номеру.");
        using var reader = XmlReader.Create(new StringReader(xml), new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 8 * 1024 * 1024 });
        var doc = XDocument.Load(reader); var sounds = new List<SoundEntry>();
        foreach (var element in doc.Descendants().Where(e => e.Name.LocalName.Equals("sound", StringComparison.OrdinalIgnoreCase)))
        {
            string Read(string name) => element.Attributes().FirstOrDefault(a => a.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value ?? element.Elements().FirstOrDefault(e => e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value ?? "";
            if (!int.TryParse(Read("index"), out var index) || index is < 1 or > 100000) continue;
            var title = Read("title"); if (title == "") title = Read("name");
            if (title == "" && Read("url") != "") title = Path.GetFileNameWithoutExtension(Read("url"));
            if (title == "") title = "Звук " + index;
            sounds.Add(new(index, title));
            if (sounds.Count >= 10000) break;
        }
        return sounds.GroupBy(s => s.Index).Select(g => g.First()).OrderBy(s => s.Index).ToList();
    }
    public void Dispose() => _stop.Cancel();
}

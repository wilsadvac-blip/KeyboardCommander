using System.Diagnostics;
using System.IO;

namespace KeyboardCommander;

public sealed class ActionRunner(AudioService audio, SoundpadService soundpad) : IActionRunner
{
    public Func<Configuration> Snapshot { get; set; } = Configuration.Empty;
    public Func<Guid, string, Task> SwitchProfile { get; set; } = (_, _) => Task.CompletedTask;
    public Func<Task> PauseAll { get; set; } = () => Task.CompletedTask;
    public Func<Func<CancellationToken, Task>, CancellationToken, Task> Inject { get; set; } = (_, _) => throw new InvalidOperationException("Безопасная отправка ввода ещё не инициализирована.");
    public async Task<string> Run(ActionStep step, string originDevice, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        switch (step.Kind)
        {
            case ActionKind.SoundPlay: case ActionKind.SoundStop: case ActionKind.SoundPause: case ActionKind.SoundReplay: case ActionKind.SoundVolume:
                return await soundpad.Execute(step, token).ConfigureAwait(false);
            case ActionKind.AudioDefault: return await audio.Invoke(c => c.Change(step.DeviceIds[0], step.Flow, step.Role), token).ConfigureAwait(false);
            case ActionKind.AudioCycle: return await audio.Invoke(c => c.Cycle(step.DeviceIds, step.Flow, step.Role), token).ConfigureAwait(false);
            case ActionKind.AudioVolume: case ActionKind.AudioVolumeStep: return await audio.Invoke(c => c.SetVolume(step.Target, step.Flow, step.Value, step.Kind == ActionKind.AudioVolumeStep), token).ConfigureAwait(false);
            case ActionKind.AudioMute: case ActionKind.AudioUnmute: case ActionKind.AudioToggleMute:
                return await audio.Invoke(c => c.SetMute(step.Target, step.Flow, step.Kind == ActionKind.AudioMute ? true : step.Kind == ActionKind.AudioUnmute ? false : null), token).ConfigureAwait(false);
            case ActionKind.SessionVolume: case ActionKind.SessionVolumeStep: case ActionKind.SessionToggleMute:
                return await audio.Invoke(c => c.Session(step.Target, step.Kind == ActionKind.SessionToggleMute ? null : step.Value, step.Kind == ActionKind.SessionVolumeStep, step.Kind == ActionKind.SessionToggleMute), token).ConfigureAwait(false);
            case ActionKind.ApplyAudioScene: case ActionKind.ToggleAudioScenes:
            {
                var config = Snapshot();
                var first = config.AudioScenes.FirstOrDefault(s => s.Id.ToString() == step.Target) ?? throw new InvalidOperationException("Звуковой профиль не найден.");
                if (step.Kind == ActionKind.ApplyAudioScene) return await audio.Invoke(c => c.ApplyScene(first), token).ConfigureAwait(false);
                var second = config.AudioScenes.FirstOrDefault(s => s.Id.ToString() == step.Arguments) ?? throw new InvalidOperationException("Второй звуковой профиль не найден.");
                return await audio.Invoke(c => c.ToggleScenes(first, second), token).ConfigureAwait(false);
            }
            case ActionKind.Launch:
                if (!File.Exists(step.Target) || !step.Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Выберите существующий исполняемый файл .exe.");
                Process.Start(new ProcessStartInfo(Path.GetFullPath(step.Target), step.Arguments) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(step.Target))! });
                return "Программа запущена: " + Path.GetFileName(step.Target);
            case ActionKind.OpenFile: case ActionKind.OpenFolder:
                if (step.Kind == ActionKind.OpenFile ? !File.Exists(step.Target) : !Directory.Exists(step.Target)) throw new InvalidOperationException("Файл или папка не найдены.");
                Process.Start(new ProcessStartInfo(Path.GetFullPath(step.Target)) { UseShellExecute = true }); return "Выбранный объект открыт.";
            case ActionKind.OpenWebsite:
                if (!Uri.TryCreate(step.Target, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) throw new InvalidOperationException("Недопустимый адрес сайта.");
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); return "Сайт открыт в браузере.";
            case ActionKind.SendKeys:
                await Inject(t => KeyboardSender.Combination(step.VirtualKey, step.Modifiers, t), token).ConfigureAwait(false); return "Сочетание отправлено активному приложению.";
            case ActionKind.InsertText:
                await Inject(t => KeyboardSender.Text(step.Target, t), token).ConfigureAwait(false); return "Заданный текст отправлен активному приложению.";
            case ActionKind.MediaPause: case ActionKind.MediaNext: case ActionKind.MediaPrevious: case ActionKind.MediaStop:
                var vk = step.Kind switch { ActionKind.MediaPause => 0xB3, ActionKind.MediaNext => 0xB0, ActionKind.MediaPrevious => 0xB1, _ => 0xB2 };
                await Inject(_ => { KeyboardSender.Media(vk); return Task.CompletedTask; }, token).ConfigureAwait(false); return "Команда мультимедиа отправлена.";
            case ActionKind.SwitchProfile:
                if (!Guid.TryParse(step.Target, out var id)) throw new InvalidOperationException("Не выбран профиль назначений.");
                await SwitchProfile(id, originDevice).ConfigureAwait(false); return "Профиль назначений переключён.";
            case ActionKind.PauseAssignments: await PauseAll().ConfigureAwait(false); return "Все назначения отключены.";
            case ActionKind.Notify: return step.Target == "" ? "Действие выполнено." : step.Target;
            default: throw new InvalidOperationException("Неизвестный тип действия.");
        }
    }
}

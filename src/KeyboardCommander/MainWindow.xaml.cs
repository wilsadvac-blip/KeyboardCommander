using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace KeyboardCommander;

public partial class MainWindow : Window
{
    public MainViewModel Model { get; }
    private readonly bool _capture;
    private RawInputService? _raw;
    private HotkeyService? _hotkeys;
    private HwndSource? _source;
    private Forms.NotifyIcon? _tray;
    private bool _closing, _quit, _drawing, _injection;
    private bool _released;
    private string _learningMode = "";
    private readonly Dictionary<string, Button> _caps = [];
    private readonly SemaphoreSlim _manual = new(1, 1);
    private long _lastToast;
    public MainWindow(MainViewModel model, bool capture = false)
    {
        InitializeComponent(); Model = model; _capture = capture; DataContext = model;
        Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/Assets/app.ico"));
        LayoutSelector.ItemsSource = Enum.GetValues<LayoutKind>().Select(k => new LayoutOption(k)).ToArray();
        AudioRoleSelector.ItemsSource = Enum.GetValues<AudioRole>().Select(r => new RoleOption(r)).ToArray(); AudioRoleSelector.SelectedIndex = 2;
        model.RegistrationChanged += RegisterHotkeys; model.VisualChanged += DrawKeyboard; model.LearningKey += LearningKey;
        model.Notify = Toast;
        if (model.Runner is not null) model.Runner.Inject = Inject;
        SourceInitialized += (_, _) => EnsureInputs();
        Loaded += async (_, _) =>
        {
            if (_capture) return;
            CreateTray();
            if (!model.Store.Writable && Ui.Confirm(this, model.Store.Warning + "\n\nВосстановить резервную копию или создать новые настройки? Повреждённый файл будет сохранён отдельно.", "Восстановление настроек"))
                await Safe(() => { model.Store.Recover(model.Config); EnsureInputs(); return Task.CompletedTask; });
            await model.Initialize(); DrawKeyboard(); RegisterHotkeys();
        };
        Closing += ClosingWindow;
        Closed += (_, _) => ReleaseResources();
        StateChanged += (_, _) => { if (!_capture && WindowState == WindowState.Minimized && Model.Config.Settings.CloseToTray) Hide(); };
        DrawKeyboard();
    }
    private async Task Safe(Func<Task> action)
    {
        try { await action(); }
        catch (OperationCanceledException) { Model.Status = "Действие отменено."; }
        catch (InvalidOperationException e) { Ui.Info(this, e.Message.Any(c => c is >= 'А' and <= 'я') ? e.Message : "Операция сейчас недоступна. Проверьте выбранные параметры."); }
        catch { Ui.Info(this, "Не удалось выполнить действие. Проверьте параметры, права доступа и доступность файла или устройства."); }
    }
    private bool? ShowSafe(Window window)
    {
        _learningMode = "";
        window.Owner = this; var ownPause = !Model.Learning;
        if (ownPause && !Model.Demo) Model.Learn(true, "Открыто окно настройки. Реальные назначения приостановлены.");
        try { return window.ShowDialog(); }
        finally { if (ownPause && !Model.Demo) Model.Learn(false); }
    }
    private string? AskName(string title, string initial)
    {
        _learningMode = "";
        var learning = Model.Learning;
        if (!learning && !Model.Demo) Model.Learn(true, "Изменение профиля: назначения приостановлены.");
        try { return Ui.Name(this, title, initial); }
        finally { if (!learning && !Model.Demo) Model.Learn(false); }
    }
    private void EnsureInputs()
    {
        if (_capture || Model.Demo || !Model.Store.Writable) return;
        _source ??= HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        if (_source is null) return;
        if (_hotkeys is null) { _hotkeys = new(_source.Handle); _source.AddHook(WindowHook); }
        if (_raw is null)
        {
            try { _raw = new(_source); _raw.KeyReceived += Model.Router.Process; _raw.DevicesChanged += Model.KeyboardChanged; }
            catch (InvalidOperationException e) { Model.Status = e.Message; }
        }
        RegisterHotkeys();
    }
    private nint WindowHook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x312 && !_injection && !Model.Paused && !Model.Learning && _hotkeys?.Find((int)wParam) is { } assignment)
        { handled = true; if (Model.Engine is not null) _ = Model.Engine.Submit(assignment); }
        return 0;
    }
    private void RegisterHotkeys()
    {
        if (_hotkeys is null || _capture) return;
        if (Model.Paused || Model.Learning || _injection || _closing)
        {
            _hotkeys.UnregisterAll();
            Model.SetHotkeyStatus(Model.Config.Assignments.Where(a => a.GlobalHotkey).ToDictionary(a => a.Id, _ => Model.Learning ? "Режим назначения" : "На паузе"));
        }
        else Model.SetHotkeyStatus(_hotkeys.Apply(Model.Config.Assignments.Where(a => a.ProfileId == Model.Config.ActiveProfileId)));
    }
    private async Task Inject(Func<CancellationToken, Task> action, CancellationToken token)
    {
        await Dispatcher.InvokeAsync(() => { _injection = true; _hotkeys?.UnregisterAll(); });
        try { await action(token).ConfigureAwait(false); }
        finally
        {
            if (!_closing) await Dispatcher.InvokeAsync(() => { _injection = false; RegisterHotkeys(); }, DispatcherPriority.ApplicationIdle);
        }
    }
    private void PauseClick(object sender, RoutedEventArgs e) => _ = Safe(() => { Model.Pause(!Model.Paused); return Task.CompletedTask; });
    private void EmergencyClick(object sender, RoutedEventArgs e) { Model.Pause(true); _hotkeys?.UnregisterAll(); }
    private void IdentifyClick(object sender, RoutedEventArgs e)
    { _learningMode = "identify"; Model.Learn(true, "Нажмите любую клавишу на устройстве, которое хотите использовать."); KeyboardFocusSink.Focus(); }
    private void PreviewClick(object sender, RoutedEventArgs e)
    {
        if (Model.Learning) { Model.Learn(false); _learningMode = ""; return; }
        _learningMode = "preview"; Model.Learn(true, "Проверка включена: видна только текущая клавиша, история не сохраняется. Нажмите кнопку повторно для выхода."); KeyboardFocusSink.Focus();
    }
    private async void RecordClick(object sender, RoutedEventArgs e) => await Safe(async () =>
    {
        if (Model.SelectedKeyboard is not { } device) throw new InvalidOperationException("Сначала выберите клавиатуру.");
        await EditAssignment(new() { ProfileId = Model.DeviceProfile(device.Path), DevicePath = device.Path, VirtualKey = 0x70 });
    });
    private void LearningKey(RoutedKey key)
    {
        if (!Model.Learning || key.Repeat) return;
        var device = Model.Keyboards.FirstOrDefault(d => d.Path.Equals(key.Key.DevicePath, StringComparison.OrdinalIgnoreCase));
        if (device is null) return;
        if (_learningMode == "identify")
        {
            Model.SelectedKeyboard = device; Model.Learn(false); _learningMode = ""; Model.Status = "Определён источник: " + device.Name; Sections.SelectedIndex = 1; return;
        }
        device.LastKey = Gesture.Format(key.Key.VirtualKey, key.Modifiers) + " · " + key.Key.Token;
        if (Model.SelectedKeyboard?.Path != device.Path || !_caps.TryGetValue(key.Key.Token, out var button)) return;
        button.BorderBrush = Brushes.LightSkyBlue; button.BorderThickness = new(3);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        timer.Tick += (_, _) => { timer.Stop(); button.BorderThickness = new(1); button.BorderBrush = new SolidColorBrush(Color.FromRgb(61, 80, 107)); }; timer.Start();
    }
    private void DrawKeyboard()
    {
        if (_drawing) return; _drawing = true;
        try
        {
            GlobalProfile.SelectedValue = Model.Config.ActiveProfileId;
            var device = Model.SelectedKeyboard;
            var binding = Model.Config.Devices.FirstOrDefault(d => d.DevicePath == device?.Path);
            var layout = binding?.Layout ?? LayoutKind.Full; LayoutSelector.SelectedItem = LayoutSelector.Items.Cast<LayoutOption>().First(o => o.Kind == layout);
            KeyboardSurface.Children.Clear(); _caps.Clear();
            foreach (var row in KeyboardLayouts.Rows(layout))
            {
                var line = new StackPanel { Orientation = Orientation.Horizontal };
                foreach (var cap in row)
                {
                    if (cap.Token == "") { line.Children.Add(new Border { Width = cap.Units * 58 }); continue; }
                    var assignments = Model.Config.Assignments.Where(a => !a.GlobalHotkey && a.DevicePath == device?.Path && a.ProfileId == Model.DeviceProfile(device?.Path ?? "") && a.KeyToken == cap.Token).OrderByDescending(a => a.Enabled).ThenBy(a => a.Modifiers).ToList();
                    var assigned = assignments.FirstOrDefault();
                    var text = new StackPanel(); text.Children.Add(new TextBlock { Text = cap.Label, FontSize = 12, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
                    if (assigned is not null) text.Children.Add(new TextBlock { Text = Names.Icon(assigned.Steps[0].Kind) + " " + assigned.Name, FontSize = 8.5, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = Math.Max(42, cap.Units * 58 - 12), Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center });
                    var button = new Button { Content = text, Width = cap.Units * 58 - 4, Height = 51, Margin = new(0, 0, 4, 5), Padding = new(3), BorderBrush = new SolidColorBrush(Color.FromRgb(61, 80, 107)),
                        Background = assigned is null || !assigned.Enabled ? new SolidColorBrush(Color.FromRgb(35, 47, 65)) : (Brush)new BrushConverter().ConvertFromString(assigned.Color)!, ToolTip = assigned is null ? "Назначить действие: " + cap.Label : assigned.Name + " · " + assigned.ActionText + " · " + assigned.StateText + (assignments.Count > 1 ? $" · вариантов: {assignments.Count}" : "") };
                    button.Click += async (_, _) => await Safe(async () =>
                    {
                        if (device is null) throw new InvalidOperationException("Выберите клавиатуру.");
                        if (Model.Config.Devices.Any(d => d.DevicePath == device.Path && d.Primary)) throw new InvalidOperationException("Для основной клавиатуры доступны только явно настроенные глобальные сочетания. Выберите дополнительную клавиатуру.");
                        await EditAssignment(assigned?.Copy() ?? new() { Name = "Действие " + cap.Label, DevicePath = device.Path, ProfileId = Model.DeviceProfile(device.Path), KeyToken = cap.Token, VirtualKey = cap.VirtualKey });
                    });
                    line.Children.Add(button); _caps[cap.Token] = button;
                }
                KeyboardSurface.Children.Add(line);
            }
        }
        finally { _drawing = false; }
    }
    private void GlobalProfileChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_drawing || GlobalProfile.SelectedValue is not Guid id || id == Model.Config.ActiveProfileId) return;
        _ = Safe(() => { Model.SwitchProfile(id); return Task.CompletedTask; });
    }
    private void LayoutChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_drawing || LayoutSelector.SelectedItem is not LayoutOption option || Model.SelectedKeyboard is not { } selected || Model.Demo) return;
        _ = Safe(() =>
        {
            Model.Commit(c =>
            {
                var binding = c.Devices.FirstOrDefault(d => d.DevicePath == selected.Path);
                if (binding is null) c.Devices.Add(new() { DevicePath = selected.Path, Name = selected.Name, ProfileId = c.ActiveProfileId, Layout = option.Kind });
                else binding.Layout = option.Kind;
            }); return Task.CompletedTask;
        });
    }
    private async void KeyboardsRefreshClick(object sender, RoutedEventArgs e) => await Model.RefreshKeyboards();
    private void DeviceSetupClick(object sender, RoutedEventArgs e) => _ = Safe(() =>
    {
        if (Model.SelectedKeyboard is not { } device) throw new InvalidOperationException("Выберите устройство в разделе «Клавиатуры».");
        var dialog = new DeviceSetupWindow(Model, device);
        if (ShowSafe(dialog) == true && dialog.Result is { } result)
            Model.Commit(c => { if (result.Primary) foreach (var d in c.Devices) d.Primary = false; c.Devices.RemoveAll(d => d.DevicePath == result.DevicePath); c.Devices.Add(result); });
        return Task.CompletedTask;
    });
    private void RebindClick(object sender, RoutedEventArgs e) => _ = Safe(() =>
    {
        if (Model.SelectedKeyboard is not { Connected: true, Ambiguous: false } target) throw new InvalidOperationException("Сначала определите и выберите новое подключённое устройство.");
        var offline = Model.Config.Devices.Where(d => !Model.Keyboards.Any(k => k.Connected && k.Path == d.DevicePath)).ToList();
        if (offline.Count == 0) throw new InvalidOperationException("Сохранённых отключённых привязок нет.");
        var dialog = new Window(); Ui.Setup(dialog, "Восстановление привязки", 620, 350);
        var panel = new StackPanel { Margin = new(25) }; var choices = new ComboBox { ItemsSource = offline, DisplayMemberPath = nameof(DeviceBinding.Name) }; Ui.Field(panel, "Какую старую привязку перенести на выбранную клавиатуру?", choices);
        panel.Children.Add(Ui.Text("Не выбирайте устройство только по совпадению VID/PID. Убедитесь, что новая клавиатура определена физическим нажатием.", true));
        panel.Children.Add(Ui.Button("Выбрать", (_, _) => { if (choices.SelectedItem is not null) dialog.DialogResult = true; })); dialog.Content = panel;
        if (ShowSafe(dialog) != true || choices.SelectedItem is not DeviceBinding source) return Task.CompletedTask;
        if (!Ui.Confirm(this, "Перенести привязку и все её физические назначения на «" + target.Name + "»? Существующая роль нового устройства будет заменена.")) return Task.CompletedTask;
        Model.Commit(c =>
        {
            var previous = c.Devices.First(d => d.DevicePath == source.DevicePath); c.Devices.RemoveAll(d => d.DevicePath == target.Path);
            foreach (var a in c.Assignments.Where(a => !a.GlobalHotkey && a.DevicePath == previous.DevicePath)) a.DevicePath = target.Path;
            previous.DevicePath = target.Path; previous.Name = target.Name;
        }); return Task.CompletedTask;
    });
    private AssignmentRow? SelectedAssignment(bool hotkey = false) => (hotkey ? HotkeysGrid.SelectedItem : AssignmentsGrid.SelectedItem) as AssignmentRow;
    private async Task EditAssignment(Assignment assignment)
    {
        _learningMode = "";
        var dialog = new AssignmentWindow(Model, assignment) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Result is not { } result) return;
        var conflicts = Model.Config.Assignments.Where(a => a.Id != result.Id && a.Enabled && result.Enabled && a.ProfileId == result.ProfileId && a.GlobalHotkey == result.GlobalHotkey && a.Modifiers == result.Modifiers &&
            (result.GlobalHotkey ? a.VirtualKey == result.VirtualKey : a.DevicePath == result.DevicePath && a.KeyToken == result.KeyToken)).ToList();
        if (conflicts.Count > 0 && !Ui.Confirm(this, "Это сочетание уже назначено в том же профиле и источнике. Заменить существующее назначение?")) return;
        Model.Commit(c => { c.Assignments.RemoveAll(a => a.Id == result.Id || conflicts.Any(old => old.Id == a.Id)); c.Assignments.Add(result); });
        Model.Status = "Назначение сохранено. Физические действия выполняются только у клавиатур с ролью пульта.";
        await Task.CompletedTask;
    }
    private async void AssignmentAddClick(object sender, RoutedEventArgs e) => await Safe(() => EditAssignment(new() { ProfileId = Model.Config.ActiveProfileId, DevicePath = Model.SelectedKeyboard?.Path ?? "", VirtualKey = 0x70 }));
    private async void AssignmentEditClick(object sender, RoutedEventArgs e) => await Safe(async () => { if (SelectedAssignment() is { } row) await EditAssignment(row.Source); });
    private async void AssignmentDuplicateClick(object sender, RoutedEventArgs e) => await Safe(async () =>
    { if (SelectedAssignment() is { } row) { var copy = row.Source.Copy(true); copy.Enabled = false; copy.Name = copy.Name[..Math.Min(90, copy.Name.Length)] + " — копия"; await EditAssignment(copy); } });
    private void ToggleAssignment(bool hotkey)
    {
        if (SelectedAssignment(hotkey) is not { } row) return;
        var copy = row.Source.Copy(); copy.Enabled = !copy.Enabled;
        if (copy.Enabled && Model.Config.Assignments.Any(a => a.Id != copy.Id && a.Enabled && a.ProfileId == copy.ProfileId && a.GlobalHotkey == copy.GlobalHotkey && a.Modifiers == copy.Modifiers && (copy.GlobalHotkey ? a.VirtualKey == copy.VirtualKey : a.DevicePath == copy.DevicePath && a.KeyToken == copy.KeyToken))) throw new InvalidOperationException("В этом профиле уже активно такое назначение. Измените клавишу или отключите другое назначение.");
        Model.Commit(c => { var index = c.Assignments.FindIndex(a => a.Id == copy.Id); c.Assignments[index] = copy; });
    }
    private void DeleteAssignment(bool hotkey)
    { if (SelectedAssignment(hotkey) is { } row && Ui.Confirm(this, "Удалить назначение «" + row.Name + "»?")) Model.Commit(c => c.Assignments.RemoveAll(a => a.Id == row.Source.Id)); }
    private void AssignmentToggleClick(object sender, RoutedEventArgs e) => _ = Safe(() => { ToggleAssignment(false); return Task.CompletedTask; });
    private void AssignmentDeleteClick(object sender, RoutedEventArgs e) => _ = Safe(() => { DeleteAssignment(false); return Task.CompletedTask; });
    private async void AssignmentTestClick(object sender, RoutedEventArgs e) => await Safe(async () =>
    {
        if (SelectedAssignment() is { } row && Ui.Confirm(this, "Выполнить назначение «" + row.Name + "»? Это реальная операция: возможно изменение звука, запуск программы или ввод в активное приложение.")) await Model.TestAssignment(row.Source);
    });
    private async void HotkeyAddClick(object sender, RoutedEventArgs e) => await Safe(() => EditAssignment(new() { ProfileId = Model.Config.ActiveProfileId, GlobalHotkey = true, VirtualKey = 0x4D, Modifiers = Modifiers.Control | Modifiers.Alt }));
    private async void HotkeyEditClick(object sender, RoutedEventArgs e) => await Safe(async () => { if (SelectedAssignment(true) is { } row) await EditAssignment(row.Source); });
    private void HotkeyToggleClick(object sender, RoutedEventArgs e) => _ = Safe(() => { ToggleAssignment(true); return Task.CompletedTask; });
    private void HotkeyDeleteClick(object sender, RoutedEventArgs e) => _ = Safe(() => { DeleteAssignment(true); return Task.CompletedTask; });
    private async Task ManualStep(ActionStep step)
    {
        if (Model.Demo || Model.Runner is null) throw new InvalidOperationException("В демонстрационном режиме реальные действия отключены.");
        if (!await _manual.WaitAsync(0)) throw new InvalidOperationException("Предыдущее ручное действие ещё выполняется.");
        try { using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12)); Model.ActionMessage(await Model.Runner.Run(step, "", timeout.Token)); }
        finally { _manual.Release(); }
    }
    private async void SoundpadDetectClick(object sender, RoutedEventArgs e) => await Safe(Model.DetectSoundpad);
    private void SoundpadLaunchClick(object sender, RoutedEventArgs e) => _ = Safe(() => { if (Model.Demo) return Task.CompletedTask; SoundpadService.Launch(SoundpadService.Detect(Model.Settings.SoundpadPath)); Model.SoundpadStatus = "Запуск запрошен. После запуска загрузите список звуков."; return Task.CompletedTask; });
    private async void SoundpadListClick(object sender, RoutedEventArgs e) => await Safe(Model.RefreshSounds);
    private async void SoundpadAssignClick(object sender, RoutedEventArgs e) => await Safe(async () =>
    { if (SoundsGrid.SelectedItem is SoundEntry sound) await EditAssignment(new() { Name = sound.Title[..Math.Min(100, sound.Title.Length)], ProfileId = Model.Config.ActiveProfileId, DevicePath = Model.SelectedKeyboard?.Path ?? "", Steps = [new() { Kind = ActionKind.SoundPlay, Value = sound.Index }] }); });
    private async void SoundpadPlayClick(object sender, RoutedEventArgs e) => await Safe(async () => { if (SoundsGrid.SelectedItem is SoundEntry sound) await ManualStep(new() { Kind = ActionKind.SoundPlay, Value = sound.Index, Speakers = true, Microphone = false }); });
    private async void SoundpadStopClick(object sender, RoutedEventArgs e) => await Safe(() => ManualStep(new() { Kind = ActionKind.SoundStop }));
    private async void SoundpadPauseClick(object sender, RoutedEventArgs e) => await Safe(() => ManualStep(new() { Kind = ActionKind.SoundPause }));
    private async void SoundpadReplayClick(object sender, RoutedEventArgs e) => await Safe(() => ManualStep(new() { Kind = ActionKind.SoundReplay }));
    private async void AudioRefreshClick(object sender, RoutedEventArgs e) => await Model.RefreshAudio();
    private AudioDevice AudioSelected() => AudioGrid.SelectedItem as AudioDevice ?? throw new InvalidOperationException("Выберите звуковое устройство.");
    private async void AudioDefaultClick(object sender, RoutedEventArgs e) => await Safe(async () =>
    { var d = AudioSelected(); var role = (AudioRoleSelector.SelectedItem as RoleOption)?.Role ?? AudioRole.Both; if (Ui.Confirm(this, "Назначить «" + d.Name + "» для роли «" + Names.Role(role) + "»?")) await ManualStep(new() { Kind = ActionKind.AudioDefault, DeviceIds = [d.Id], Flow = d.Flow, Role = role }); });
    private async Task EndpointStep(ActionKind kind, int value = 50) { var d = AudioSelected(); await ManualStep(new() { Kind = kind, Target = d.Id, Flow = d.Flow, Value = value }); }
    private async void AudioMuteClick(object sender, RoutedEventArgs e) => await Safe(() => EndpointStep(ActionKind.AudioToggleMute));
    private async void AudioDownClick(object sender, RoutedEventArgs e) => await Safe(() => EndpointStep(ActionKind.AudioVolumeStep, -5));
    private async void AudioUpClick(object sender, RoutedEventArgs e) => await Safe(() => EndpointStep(ActionKind.AudioVolumeStep, 5));
    private int Level() => int.TryParse(AudioLevel.Text, out var v) && v is >= 0 and <= 100 ? v : throw new InvalidOperationException("Укажите громкость от 0 до 100%.");
    private async void AudioLevelClick(object sender, RoutedEventArgs e) => await Safe(() => EndpointStep(ActionKind.AudioVolume, Level()));
    private async void SessionVolumeClick(object sender, RoutedEventArgs e) => await Safe(async () => { if (SessionsGrid.SelectedItem is AudioSession session) await ManualStep(new() { Kind = ActionKind.SessionVolume, Target = session.Application, Value = Level() }); });
    private async void SessionMuteClick(object sender, RoutedEventArgs e) => await Safe(async () => { if (SessionsGrid.SelectedItem is AudioSession session) await ManualStep(new() { Kind = ActionKind.SessionToggleMute, Target = session.Application }); });
    private void SceneAddClick(object sender, RoutedEventArgs e) => _ = Safe(() => { EditScene(new()); return Task.CompletedTask; });
    private void SceneEditClick(object sender, RoutedEventArgs e) => _ = Safe(() => { if (SceneChoice.SelectedItem is AudioScene scene) EditScene(scene); return Task.CompletedTask; });
    private void EditScene(AudioScene scene)
    { var dialog = new SceneWindow(Model, scene); if (ShowSafe(dialog) == true && dialog.Result is { } result) Model.Commit(c => { c.AudioScenes.RemoveAll(s => s.Id == result.Id); c.AudioScenes.Add(result); }); }
    private async void SceneApplyClick(object sender, RoutedEventArgs e) => await Safe(async () => { if (SceneChoice.SelectedItem is AudioScene scene && Ui.Confirm(this, "Применить звуковой профиль «" + scene.Name + "»? Это изменит выбранные устройства и громкость Windows.")) await ManualStep(new() { Kind = ActionKind.ApplyAudioScene, Target = scene.Id.ToString() }); });
    private void SceneDeleteClick(object sender, RoutedEventArgs e) => _ = Safe(() =>
    {
        if (SceneChoice.SelectedItem is AudioScene scene && Ui.Confirm(this, "Удалить звуковой профиль? Связанные назначения будут отключены.")) Model.Commit(c =>
        { c.AudioScenes.RemoveAll(s => s.Id == scene.Id); foreach (var a in c.Assignments.Where(a => a.Steps.Any(s => s.Target == scene.Id.ToString() || s.Arguments == scene.Id.ToString()))) a.Enabled = false; });
        return Task.CompletedTask;
    });
    private void ProfileAddClick(object sender, RoutedEventArgs e) => _ = Safe(() => { var name = AskName("Создание профиля", "Новый профиль"); if (name is not null) Model.Commit(c => c.Profiles.Add(new() { Name = name })); return Task.CompletedTask; });
    private void ProfileRenameClick(object sender, RoutedEventArgs e) => _ = Safe(() => { if (ProfilesGrid.SelectedItem is KeyboardProfile profile && AskName("Переименование профиля", profile.Name) is { } name) Model.Commit(c => c.Profiles.First(p => p.Id == profile.Id).Name = name); return Task.CompletedTask; });
    private void ProfileDuplicateClick(object sender, RoutedEventArgs e) => _ = Safe(() =>
    {
        if (ProfilesGrid.SelectedItem is KeyboardProfile profile && AskName("Копия профиля", profile.Name[..Math.Min(90, profile.Name.Length)] + " — копия") is { } name) Model.Commit(c =>
        { var copy = new KeyboardProfile { Name = name }; c.Profiles.Add(copy); foreach (var a in c.Assignments.Where(a => a.ProfileId == profile.Id).ToArray()) { var cloned = a.Copy(true); cloned.ProfileId = copy.Id; c.Assignments.Add(cloned); } });
        return Task.CompletedTask;
    });
    private void ProfileActivateClick(object sender, RoutedEventArgs e) => _ = Safe(() => { if (ProfilesGrid.SelectedItem is KeyboardProfile profile) Model.SwitchProfile(profile.Id); return Task.CompletedTask; });
    private void ProfileDeleteClick(object sender, RoutedEventArgs e) => _ = Safe(() =>
    {
        if (ProfilesGrid.SelectedItem is not KeyboardProfile profile) return Task.CompletedTask;
        if (Model.Config.Profiles.Count <= 1) throw new InvalidOperationException("Нельзя удалить последний профиль.");
        if (Ui.Confirm(this, "Удалить профиль со всеми его назначениями? Связанные клавиатуры перестанут быть пультами, а выполнение всех назначений будет поставлено на паузу.")) Model.Commit(c =>
        { c.Profiles.RemoveAll(p => p.Id == profile.Id); c.Assignments.RemoveAll(a => a.ProfileId == profile.Id); if (c.ActiveProfileId == profile.Id) c.ActiveProfileId = c.Profiles[0].Id; foreach (var d in c.Devices.Where(d => d.ProfileId == profile.Id)) { d.Controller = false; d.ProfileId = c.Profiles[0].Id; } c.Settings.Paused = true; });
        return Task.CompletedTask;
    });
    private void SoundpadBrowseClick(object sender, RoutedEventArgs e)
    { var dialog = new OpenFileDialog { Title = "Установленный Soundpad.exe", Filter = "Soundpad (Soundpad.exe)|Soundpad.exe" }; if (dialog.ShowDialog(this) == true) { Model.Settings.SoundpadPath = dialog.FileName; Model.Changed(nameof(Model.Settings)); } }
    private void QuickMicsClick(object sender, RoutedEventArgs e) => _ = Safe(() =>
    { var dialog = new MicrophonePairWindow(Model); if (ShowSafe(dialog) == true && dialog.Result is { } pair) Model.Commit(c => c.Settings.QuickMicrophones = pair); return Task.CompletedTask; });
    private void SettingsSaveClick(object sender, RoutedEventArgs e) => _ = Safe(() =>
    { if (Model.Settings.StartWithWindows && !Ui.Confirm(this, "Разрешить запуск Keyboard Commander при входе текущего пользователя Windows?")) return Task.CompletedTask; Model.SaveSettings(); Model.Status = "Настройки сохранены."; return Task.CompletedTask; });
    private void ExportClick(object sender, RoutedEventArgs e) => _ = Safe(() =>
    {
        if (Model.Demo) return Task.CompletedTask;
        if (!Ui.Confirm(this, "Экспорт содержит ваши заранее заданные тексты, пути и идентификаторы устройств. Убедитесь, что в назначениях нет паролей или других секретов. Продолжить?")) return Task.CompletedTask;
        var dialog = new SaveFileDialog { Title = "Экспорт конфигурации", Filter = "Конфигурация (*.json)|*.json", FileName = "KeyboardCommander-профили.json" };
        if (dialog.ShowDialog(this) == true) File.WriteAllText(dialog.FileName, System.Text.Json.JsonSerializer.Serialize(Model.Config, ConfigurationStore.JsonOptions)); return Task.CompletedTask;
    });
    private void ImportClick(object sender, RoutedEventArgs e) => _ = Safe(() =>
    {
        if (Model.Demo) return Task.CompletedTask;
        var dialog = new OpenFileDialog { Title = "Импорт конфигурации", Filter = "Конфигурация (*.json)|*.json" }; if (dialog.ShowDialog(this) != true) return Task.CompletedTask;
        var imported = ConfigurationStore.ForImport(ConfigurationStore.Read(dialog.FileName));
        if (!Ui.Confirm(this, "Заменить текущую конфигурацию импортируемой? Предыдущая останется в резервной копии. Назначения и роли пультов будут отключены до вашего ручного разрешения; автозапуск не импортируется.")) return Task.CompletedTask;
        Model.Pause(true);
        Model.Commit(c => { c.Profiles = imported.Profiles; c.Assignments = imported.Assignments; c.Devices = imported.Devices; c.AudioScenes = imported.AudioScenes; c.ActiveProfileId = imported.ActiveProfileId; c.Settings.Paused = true; });
        return Task.CompletedTask;
    });
    private void CreateTray()
    {
        if (_tray is not null || _capture) return;
        using var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico")).Stream;
        using var icon = new System.Drawing.Icon(stream); var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Открыть программу", null, (_, _) => Dispatcher.Invoke(RestoreWindow));
        menu.Items.Add("Переключить микрофон", null, (_, _) => Dispatcher.Invoke(async () => await Safe(() => ManualStep(new() { Kind = ActionKind.AudioCycle, DeviceIds = Model.Config.Settings.QuickMicrophones.ToList(), Flow = AudioFlow.Recording, Role = AudioRole.Both }))));
        var profiles = new Forms.ToolStripMenuItem("Переключить глобальный профиль");
        profiles.DropDownOpening += (_, _) => { profiles.DropDownItems.Clear(); foreach (var p in Model.Config.Profiles) profiles.DropDownItems.Add(p.Name, null, (_, _) => Dispatcher.Invoke(async () => await Safe(() => { Model.SwitchProfile(p.Id); return Task.CompletedTask; }))); }; menu.Items.Add(profiles);
        menu.Items.Add("Пауза / продолжить", null, (_, _) => Dispatcher.Invoke(async () => await Safe(() => { Model.Pause(!Model.Paused); return Task.CompletedTask; })));
        menu.Items.Add("Аварийно отключить назначения", null, (_, _) => Dispatcher.Invoke(() => Model.Pause(true)));
        menu.Items.Add("Свернуть в трей", null, (_, _) => Dispatcher.Invoke(Hide));
        menu.Items.Add(new Forms.ToolStripSeparator()); menu.Items.Add("Завершить", null, (_, _) => Dispatcher.Invoke(() => { _quit = true; Close(); }));
        _tray = new Forms.NotifyIcon { Text = "Keyboard Commander", Icon = (System.Drawing.Icon)icon.Clone(), Visible = true, ContextMenuStrip = menu };
        _tray.DoubleClick += (_, _) => Dispatcher.Invoke(RestoreWindow);
    }
    private void Toast(string text)
    {
        if (_capture || _tray is null || Stopwatch.GetElapsedTime(_lastToast).TotalMilliseconds < 700) return;
        _lastToast = Stopwatch.GetTimestamp(); _tray.BalloonTipTitle = "Keyboard Commander"; _tray.BalloonTipText = text; _tray.ShowBalloonTip(4000);
    }
    public void RestoreWindow() { Show(); WindowState = WindowState.Normal; Activate(); }
    private void ClosingWindow(object? sender, CancelEventArgs e)
    {
        if (!_capture && !_quit && Model.Config.Settings.CloseToTray) { e.Cancel = true; Hide(); Toast("Программа работает в трее. Для выхода выберите «Завершить»."); return; }
        ReleaseResources();
    }
    private void ReleaseResources()
    {
        if (_released) return; _released = true; _closing = true;
        _raw?.Dispose(); _hotkeys?.Dispose();
        if (_source is { IsDisposed: false }) _source.RemoveHook(WindowHook);
        _tray?.Dispose(); Model.RegistrationChanged -= RegisterHotkeys; Model.VisualChanged -= DrawKeyboard; Model.LearningKey -= LearningKey; Model.Dispose();
    }
}

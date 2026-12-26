using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace KeyboardCommander;

public static class Ui
{
    public static TextBlock Text(string value, bool muted = false) => new() { Text = value, TextWrapping = TextWrapping.Wrap, Margin = new(0, 5, 0, 7), Foreground = new SolidColorBrush(muted ? Color.FromRgb(158, 176, 202) : Color.FromRgb(237, 242, 252)) };
    public static Button Button(string caption, RoutedEventHandler action) { var b = new Button { Content = caption }; b.Click += action; return b; }
    public static void Field(Panel root, string caption, UIElement control) { root.Children.Add(Text(caption)); root.Children.Add(control); }
    public static void Info(Window owner, string text) => MessageBox.Show(owner, text, "Keyboard Commander", MessageBoxButton.OK, MessageBoxImage.Information);
    public static bool Confirm(Window owner, string text, string title = "Подтверждение") => MessageBox.Show(owner, text, title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    public static void Setup(Window window, string title, double width, double height)
    { window.SetResourceReference(Window.StyleProperty, typeof(Window)); window.Title = title; window.Width = width; window.Height = height; window.MinWidth = Math.Min(width, 540); window.MinHeight = Math.Min(height, 400); window.WindowStartupLocation = WindowStartupLocation.CenterOwner; }
    public static string? Name(Window owner, string title, string initial)
    {
        var window = new Window { Owner = owner, ResizeMode = ResizeMode.NoResize }; Setup(window, title, 470, 220);
        var root = new StackPanel { Margin = new(24) }; var input = new TextBox { Text = initial, MaxLength = 100 };
        Field(root, "Название", input); root.Children.Add(Button("Сохранить", (_, _) => { if (!string.IsNullOrWhiteSpace(input.Text)) window.DialogResult = true; })); window.Content = root;
        return window.ShowDialog() == true ? input.Text.Trim() : null;
    }
    public static T Clone<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;
}
public sealed class StepEditorWindow : Window
{
    private readonly MainViewModel _model;
    private readonly ComboBox _kind = new(), _flow = new(), _role = new(), _endpoint = new(), _application = new(), _profile = new(), _scene1 = new(), _scene2 = new();
    private readonly TextBox _target = new(), _arguments = new(), _value = new(), _delay = new(), _sessionName = new(), _chord = new() { IsReadOnly = true };
    private readonly CheckBox _speakers = new() { Content = "Динамики" }, _microphone = new() { Content = "Микрофон Soundpad" };
    private readonly WrapPanel _lines = new();
    private readonly StackPanel _parameters = new();
    private readonly ObservableCollection<AudioDevice> _cycle = [];
    private readonly ListBox _cycleList = new() { Height = 120, Background = new SolidColorBrush(Color.FromRgb(20, 30, 44)), Foreground = Brushes.White };
    private int _vk; private Modifiers _mods;
    private readonly ActionStep _original;
    public ActionStep? Result { get; private set; }
    private sealed record KindOption(ActionKind Kind, string Label) { public override string ToString() => Label; }
    private sealed record RoleOption(AudioRole Role) { public override string ToString() => Names.Role(Role); }
    private sealed record FlowOption(AudioFlow Flow) { public override string ToString() => Names.Flow(Flow); }
    public StepEditorWindow(MainViewModel model, ActionStep step)
    {
        _model = model; _original = Ui.Clone(step); Ui.Setup(this, "Параметры действия", 650, 760);
        var root = new DockPanel { Margin = new(25) }; var footer = new WrapPanel { Margin = new(0, 14, 0, 0) };
        footer.Children.Add(Ui.Button("Сохранить действие", Save)); var cancel = Ui.Button("Отмена", (_, _) => Close()); cancel.IsCancel = true; footer.Children.Add(cancel);
        DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        var fields = new StackPanel(); fields.Children.Add(new TextBlock { Text = "Действие", FontSize = 24, FontWeight = FontWeights.SemiBold, Margin = new(0, 0, 0, 16) });
        foreach (var kind in Enum.GetValues<ActionKind>()) _kind.Items.Add(new KindOption(kind, Names.Action(kind)));
        _kind.SelectedItem = _kind.Items.Cast<KindOption>().First(k => k.Kind == step.Kind);
        Ui.Field(fields, "Тип действия", _kind); fields.Children.Add(_parameters);
        _target.Text = step.Target; _arguments.Text = step.Arguments; _value.Text = step.Value.ToString(); _delay.Text = step.DelayMilliseconds.ToString();
        _target.AcceptsReturn = step.Kind == ActionKind.InsertText; _target.MaxLength = 4000; _arguments.MaxLength = 4096;
        _vk = step.VirtualKey; _mods = step.Modifiers; _chord.Text = Gesture.Format(_vk, _mods);
        _flow.ItemsSource = Enum.GetValues<AudioFlow>().Select(f => new FlowOption(f)); _flow.SelectedIndex = (int)step.Flow;
        _role.ItemsSource = Enum.GetValues<AudioRole>().Select(r => new RoleOption(r)); _role.SelectedItem = _role.Items.Cast<RoleOption>().First(r => r.Role == step.Role);
        _profile.ItemsSource = model.Profiles; _profile.SelectedItem = model.Profiles.FirstOrDefault(p => p.Id.ToString() == step.Target);
        _scene1.ItemsSource = model.Scenes; _scene2.ItemsSource = model.Scenes;
        _scene1.SelectedItem = model.Scenes.FirstOrDefault(s => s.Id.ToString() == step.Target); _scene2.SelectedItem = model.Scenes.FirstOrDefault(s => s.Id.ToString() == step.Arguments);
        _application.ItemsSource = model.Sessions.Select(s => s.Application).Distinct().OrderBy(s => s).ToArray(); _sessionName.Text = step.Target;
        _application.SelectionChanged += (_, _) => { if (_application.SelectedItem is string name) _sessionName.Text = name; };
        _speakers.IsChecked = step.Speakers; _microphone.IsChecked = step.Microphone; _lines.Children.Add(_speakers); _lines.Children.Add(_microphone);
        _cycleList.ItemsSource = _cycle;
        foreach (var id in step.DeviceIds) _cycle.Add(model.AudioDevices.FirstOrDefault(d => d.Id == id) ?? new(id, "Сохранённое устройство (недоступно)", step.Flow, 4, false, false, -1, false));
        _chord.PreviewKeyDown += (_, e) => { var key = e.Key == Key.System ? e.SystemKey : e.Key; var vk = KeyInterop.VirtualKeyFromKey(key); if (Gesture.ModifierFor(vk) == 0) { _vk = vk; _mods = (Modifiers)(int)Keyboard.Modifiers; _chord.Text = Gesture.Format(_vk, _mods); } e.Handled = true; };
        _kind.SelectionChanged += (_, _) => RenderFields(); _flow.SelectionChanged += (_, _) => RefreshEndpoints();
        RefreshEndpoints(); RenderFields(); root.Children.Add(new ScrollViewer { Content = fields }); Content = root;
    }
    private ActionKind Kind => (_kind.SelectedItem as KindOption)?.Kind ?? ActionKind.Notify;
    private AudioFlow Flow => (_flow.SelectedItem as FlowOption)?.Flow ?? AudioFlow.Recording;
    private void RefreshEndpoints()
    {
        var selectedId = (_endpoint.SelectedItem as AudioDevice)?.Id ?? _original.Target;
        var available = _model.AudioDevices.Where(d => d.Flow == Flow).ToList();
        available.Insert(0, new("", "Текущее устройство по умолчанию", Flow, 1, true, false, -1, false));
        if (selectedId != "" && !available.Any(d => d.Id == selectedId)) available.Add(new(selectedId, "Сохранённое устройство (недоступно)", Flow, 4, false, false, -1, false));
        _endpoint.ItemsSource = available; _endpoint.SelectedItem = available.FirstOrDefault(d => d.Id == selectedId) ?? available.First();
    }
    private void RenderFields()
    {
        _parameters.Children.Clear(); var kind = Kind;
        if (kind.ToString().StartsWith("Sound", StringComparison.Ordinal))
        {
            _parameters.Children.Add(Ui.Text("Только официальный интерфейс уже установленного Soundpad. Смена его настроек не выполняется.", true));
            if (kind == ActionKind.SoundPlay)
            {
                Ui.Field(_parameters, "Номер звука в категории всех звуков (начиная с 1)", _value);
                var sounds = new ComboBox { ItemsSource = _model.Sounds };
                sounds.SelectionChanged += (_, _) => { if (sounds.SelectedItem is SoundEntry sound) _value.Text = sound.Index.ToString(); };
                Ui.Field(_parameters, "Или выберите из ранее загруженного списка", sounds);
                _parameters.Children.Add(_lines);
            }
            if (kind == ActionKind.SoundVolume) Ui.Field(_parameters, "Громкость динамиков Soundpad, %", _value);
        }
        else if (kind is ActionKind.AudioDefault or ActionKind.AudioCycle or ActionKind.AudioMute or ActionKind.AudioUnmute or ActionKind.AudioToggleMute or ActionKind.AudioVolume or ActionKind.AudioVolumeStep)
        {
            Ui.Field(_parameters, "Тип устройства", _flow); Ui.Field(_parameters, "Устройство", _endpoint);
            if (kind is ActionKind.AudioDefault or ActionKind.AudioCycle) Ui.Field(_parameters, "Изменять роли", _role);
            if (kind == ActionKind.AudioCycle)
            {
                _parameters.Children.Add(Ui.Text("Порядок переключения (можно указать два или несколько устройств)")); _parameters.Children.Add(_cycleList);
                var buttons = new WrapPanel();
                buttons.Children.Add(Ui.Button("Добавить устройство", (_, _) => { if (_endpoint.SelectedItem is AudioDevice { Id: not "" } device && !_cycle.Any(d => d.Id == device.Id)) _cycle.Add(device); }));
                buttons.Children.Add(Ui.Button("Убрать", (_, _) => { if (_cycleList.SelectedItem is AudioDevice device) _cycle.Remove(device); }));
                buttons.Children.Add(Ui.Button("Выше", (_, _) => MoveCycle(-1))); buttons.Children.Add(Ui.Button("Ниже", (_, _) => MoveCycle(1))); _parameters.Children.Add(buttons);
                _parameters.Children.Add(Ui.Text("Текущий выбор читается из Windows. Если следующая цель недоступна, переключение отменяется.", true));
            }
            if (kind is ActionKind.AudioVolume or ActionKind.AudioVolumeStep) Ui.Field(_parameters, kind == ActionKind.AudioVolume ? "Уровень, % (0–100)" : "Шаг, % (−25…25, кроме 0)", _value);
        }
        else if (kind is ActionKind.SessionVolume or ActionKind.SessionVolumeStep or ActionKind.SessionToggleMute)
        { Ui.Field(_parameters, "Запущенное приложение", _application); Ui.Field(_parameters, "Имя процесса (без .exe)", _sessionName); if (kind != ActionKind.SessionToggleMute) Ui.Field(_parameters, "Уровень или шаг, %", _value); }
        else if (kind is ActionKind.ApplyAudioScene or ActionKind.ToggleAudioScenes)
        { Ui.Field(_parameters, "Звуковой профиль", _scene1); if (kind == ActionKind.ToggleAudioScenes) Ui.Field(_parameters, "Второй профиль", _scene2); _parameters.Children.Add(Ui.Text("Звуковые профили создаются в разделе «Звуковые устройства».", true)); }
        else if (kind == ActionKind.SwitchProfile) Ui.Field(_parameters, "Профиль назначений", _profile);
        else if (kind == ActionKind.SendKeys) { Ui.Field(_parameters, "Нажмите сочетание в этом поле", _chord); _parameters.Children.Add(Ui.Text("Отправка выполняется в активное приложение без перевода фокуса. Защищённые комбинации не поддерживаются.", true)); }
        else if (kind is ActionKind.Launch or ActionKind.OpenFile or ActionKind.OpenFolder or ActionKind.OpenWebsite or ActionKind.InsertText or ActionKind.Notify)
        {
            _target.AcceptsReturn = kind == ActionKind.InsertText; _target.Height = kind == ActionKind.InsertText ? 130 : double.NaN; _target.TextWrapping = TextWrapping.Wrap;
            Ui.Field(_parameters, kind switch { ActionKind.Launch => "Исполняемый файл .exe", ActionKind.OpenFile => "Файл", ActionKind.OpenFolder => "Папка", ActionKind.OpenWebsite => "Адрес сайта http:// или https://", ActionKind.InsertText => "Заранее заданный текст (не храните здесь пароли)", _ => "Текст уведомления" }, _target);
            if (kind is ActionKind.Launch or ActionKind.OpenFile or ActionKind.OpenFolder) _parameters.Children.Add(Ui.Button("Выбрать…", Browse));
            if (kind == ActionKind.Launch) Ui.Field(_parameters, "Аргументы запуска (не через командную оболочку)", _arguments);
        }
        Ui.Field(_parameters, "Задержка перед действием, мс (0–3000)", _delay);
    }
    private void MoveCycle(int delta) { var index = _cycleList.SelectedIndex; if (index >= 0 && index + delta >= 0 && index + delta < _cycle.Count) { _cycle.Move(index, index + delta); _cycleList.SelectedIndex = index + delta; } }
    private void Browse(object sender, RoutedEventArgs e)
    {
        if (Kind == ActionKind.OpenFolder) { var dialog = new OpenFolderDialog { Title = "Выбор папки" }; if (dialog.ShowDialog(this) == true) _target.Text = dialog.FolderName; }
        else { var dialog = new OpenFileDialog { Title = "Выбор файла", Filter = Kind == ActionKind.Launch ? "Программы (*.exe)|*.exe" : "Все файлы (*.*)|*.*" }; if (dialog.ShowDialog(this) == true) _target.Text = dialog.FileName; }
    }
    private void Save(object sender, RoutedEventArgs e)
    {
        var step = Ui.Clone(_original); step.Kind = Kind; step.Target = _target.Text; step.Arguments = _arguments.Text;
        if (!int.TryParse(_delay.Text, out var delay) || delay is < 0 or > 3000) { Ui.Info(this, "Задержка должна быть от 0 до 3000 мс."); return; } step.DelayMilliseconds = delay;
        if (Kind is ActionKind.SoundPlay or ActionKind.SoundVolume or ActionKind.AudioVolume or ActionKind.AudioVolumeStep or ActionKind.SessionVolume or ActionKind.SessionVolumeStep)
        { if (!int.TryParse(_value.Text, out var value)) { Ui.Info(this, "Укажите целое числовое значение."); return; } step.Value = value; }
        step.Flow = Flow; step.Role = (_role.SelectedItem as RoleOption)?.Role ?? AudioRole.Both;
        step.Speakers = _speakers.IsChecked == true; step.Microphone = _microphone.IsChecked == true;
        if (Kind == ActionKind.SoundPlay && !step.Speakers && !step.Microphone) { Ui.Info(this, "Выберите хотя бы одну линию воспроизведения."); return; }
        if (Kind == ActionKind.AudioCycle) step.DeviceIds = _cycle.Select(d => d.Id).ToList();
        else if (Kind == ActionKind.AudioDefault) step.DeviceIds = _endpoint.SelectedItem is AudioDevice { Id: not "" } endpoint ? [endpoint.Id] : [];
        if (Kind is ActionKind.AudioMute or ActionKind.AudioUnmute or ActionKind.AudioToggleMute or ActionKind.AudioVolume or ActionKind.AudioVolumeStep) step.Target = (_endpoint.SelectedItem as AudioDevice)?.Id ?? "";
        if (Kind is ActionKind.SessionVolume or ActionKind.SessionVolumeStep or ActionKind.SessionToggleMute) step.Target = _sessionName.Text.Trim();
        if (Kind == ActionKind.SwitchProfile) step.Target = (_profile.SelectedItem as KeyboardProfile)?.Id.ToString() ?? "";
        if (Kind is ActionKind.ApplyAudioScene or ActionKind.ToggleAudioScenes) { step.Target = (_scene1.SelectedItem as AudioScene)?.Id.ToString() ?? ""; step.Arguments = (_scene2.SelectedItem as AudioScene)?.Id.ToString() ?? ""; }
        if (Kind == ActionKind.SendKeys) { step.VirtualKey = _vk; step.Modifiers = _mods; }
        var probe = new Assignment { ProfileId = Guid.NewGuid(), GlobalHotkey = true, VirtualKey = 0x4D, Modifiers = Modifiers.Control | Modifiers.Alt, Steps = [step] };
        var error = Rules.Assignment(probe); if (error != "") { Ui.Info(this, error); return; }
        Result = step; DialogResult = true;
    }
}

public sealed class AssignmentWindow : Window
{
    private readonly MainViewModel _model;
    private readonly Assignment _original;
    private readonly TextBox _name = new(), _trigger = new() { IsReadOnly = true }, _color = new();
    private readonly ComboBox _profile = new(), _device = new();
    private readonly CheckBox _global = new() { Content = "Глобальное сочетание Windows (срабатывает с любой клавиатуры)" }, _enabled = new() { Content = "Назначение активно" }, _repeat = new() { Content = "Повтор при удержании (только одно действие изменения громкости)" };
    private readonly ObservableCollection<ActionStep> _steps = [];
    private readonly ListBox _list = new() { Height = 155, Background = new SolidColorBrush(Color.FromRgb(20, 30, 44)), Foreground = Brushes.White, DisplayMemberPath = nameof(ActionStep.Summary) };
    private readonly TextBlock _message = Ui.Text("Выберите клавишу через поле сочетания или режим физического назначения.", true);
    private string _token;
    private int _vk;
    private Modifiers _mods;
    private bool _recording;
    public Assignment? Result { get; private set; }
    public AssignmentWindow(MainViewModel model, Assignment assignment)
    {
        _model = model; _original = assignment.Copy(); _token = assignment.KeyToken; _vk = assignment.VirtualKey; _mods = assignment.Modifiers;
        Ui.Setup(this, "Редактор назначения", 760, 860);
        var root = new DockPanel { Margin = new(26) }; var buttons = new WrapPanel { Margin = new(0, 14, 0, 0) };
        buttons.Children.Add(Ui.Button("Сохранить назначение", Save)); var cancel = Ui.Button("Отмена", (_, _) => Close()); cancel.IsCancel = true; buttons.Children.Add(cancel);
        DockPanel.SetDock(buttons, Dock.Bottom); root.Children.Add(buttons);
        var fields = new StackPanel(); fields.Children.Add(new TextBlock { Text = "Редактор назначения", FontSize = 25, FontWeight = FontWeights.SemiBold, Margin = new(0, 0, 0, 12) });
        _name.Text = assignment.Name; _name.MaxLength = 100; Ui.Field(fields, "Название", _name);
        _profile.ItemsSource = model.Profiles; _profile.SelectedItem = model.Profiles.FirstOrDefault(p => p.Id == assignment.ProfileId) ?? model.Profiles.First(); Ui.Field(fields, "Профиль", _profile);
        _global.IsChecked = assignment.GlobalHotkey; fields.Children.Add(_global);
        _device.ItemsSource = model.Keyboards; _device.SelectedItem = model.Keyboards.FirstOrDefault(d => d.Path == assignment.DevicePath) ?? model.SelectedKeyboard; Ui.Field(fields, "Физическая клавиатура", _device);
        _trigger.Text = TriggerText(); Ui.Field(fields, "Клавиша или сочетание", _trigger);
        var record = Ui.Button("Назначить физическим нажатием", (_, _) =>
        {
            if (_global.IsChecked == true) { _trigger.Focus(); _message.Text = "Нажмите глобальное сочетание в поле выше."; return; }
            if (_device.SelectedItem is not KeyboardDevice { Connected: true, Ambiguous: false }) { Ui.Info(this, "Выберите подключённый и однозначный источник ввода."); return; }
            _recording = true; _message.Text = "Нажмите клавишу на выбранной клавиатуре. Назначения приостановлены до закрытия редактора.";
        }); fields.Children.Add(record);
        _trigger.PreviewKeyDown += (_, e) =>
        {
            e.Handled = true; if (_global.IsChecked != true) return;
            var vk = KeyInterop.VirtualKeyFromKey(e.Key == Key.System ? e.SystemKey : e.Key);
            if (Gesture.ModifierFor(vk) == 0) { _vk = vk; _mods = (Modifiers)(int)Keyboard.Modifiers; _trigger.Text = TriggerText(); }
        };
        _global.Checked += (_, _) => { _device.IsEnabled = false; _trigger.Text = TriggerText(); };
        _global.Unchecked += (_, _) => { _device.IsEnabled = true; _trigger.Text = TriggerText(); };
        _device.IsEnabled = !assignment.GlobalHotkey;
        foreach (var step in assignment.Steps) _steps.Add(Ui.Clone(step)); _list.ItemsSource = _steps;
        Ui.Field(fields, "Последовательность действий (до 8)", _list);
        var actions = new WrapPanel(); actions.Children.Add(Ui.Button("Добавить действие", (_, _) => EditStep(null))); actions.Children.Add(Ui.Button("Изменить", (_, _) => { if (_list.SelectedItem is ActionStep step) EditStep(step); }));
        actions.Children.Add(Ui.Button("Удалить", (_, _) => { if (_list.SelectedItem is ActionStep step) _steps.Remove(step); }));
        actions.Children.Add(Ui.Button("Выше", (_, _) => Move(-1))); actions.Children.Add(Ui.Button("Ниже", (_, _) => Move(1))); fields.Children.Add(actions);
        _color.Text = assignment.Color; Ui.Field(fields, "Цвет клавиши, например #286ED3", _color);
        _enabled.IsChecked = assignment.Enabled; _repeat.IsChecked = assignment.Repeat; fields.Children.Add(_enabled); fields.Children.Add(_repeat); fields.Children.Add(_message);
        fields.Children.Add(Ui.Text("Совместный режим не подавляет обычный ввод. Пароли и историю нажатий программа не сохраняет.", true));
        root.Children.Add(new ScrollViewer { Content = fields }); Content = root;
        model.LearningKey += Captured;
        if (!model.Demo) model.Learn(true, "Редактор назначения открыт: реальные действия приостановлены.");
        Closed += (_, _) => { model.LearningKey -= Captured; _recording = false; if (!model.Demo) model.Learn(false); };
    }
    private string TriggerText() => Gesture.Format(_vk, _mods) + (_global.IsChecked == true ? "" : "   " + _token);
    private void Captured(RoutedKey key)
    {
        if (!_recording || key.Repeat || Gesture.ModifierFor(key.Key.VirtualKey) != 0 || _device.SelectedItem is not KeyboardDevice device || !device.Path.Equals(key.Key.DevicePath, StringComparison.OrdinalIgnoreCase)) return;
        _token = key.Key.Token; _vk = key.Key.VirtualKey; _mods = key.Modifiers; _trigger.Text = TriggerText(); _recording = false;
        _message.Text = "Клавиша выбрана. Действия останутся приостановленными до закрытия редактора.";
    }
    private void EditStep(ActionStep? original)
    {
        if (original is null && _steps.Count >= 8) { Ui.Info(this, "Максимум 8 последовательных действий."); return; }
        var dialog = new StepEditorWindow(_model, original ?? new()) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.Result is { } result) { if (original is null) _steps.Add(result); else _steps[_steps.IndexOf(original)] = result; }
    }
    private void Move(int delta) { var index = _list.SelectedIndex; if (index >= 0 && index + delta >= 0 && index + delta < _steps.Count) { _steps.Move(index, index + delta); _list.SelectedIndex = index + delta; } }
    private void Save(object sender, RoutedEventArgs e)
    {
        var result = _original.Copy(); result.Name = _name.Text.Trim(); result.ProfileId = (_profile.SelectedItem as KeyboardProfile)?.Id ?? Guid.Empty;
        result.GlobalHotkey = _global.IsChecked == true; result.DevicePath = result.GlobalHotkey ? "" : (_device.SelectedItem as KeyboardDevice)?.Path ?? "";
        result.KeyToken = _token; result.VirtualKey = _vk; result.Modifiers = _mods; result.Color = _color.Text.Trim(); result.Enabled = _enabled.IsChecked == true; result.Repeat = _repeat.IsChecked == true; result.Steps = _steps.Select(Ui.Clone).ToList();
        if (!result.GlobalHotkey && _model.Config.Devices.Any(d => d.Primary && d.DevicePath == result.DevicePath)) { Ui.Info(this, "Основная клавиатура не используется как пульт. Выберите дополнительную или глобальное сочетание."); return; }
        var error = Rules.Assignment(result); if (error != "") { Ui.Info(this, error); return; }
        Result = result; DialogResult = true;
    }
}

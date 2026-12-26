using System.Windows;
using System.Windows.Controls;

namespace KeyboardCommander;

public sealed class DeviceSetupWindow : Window
{
    public DeviceBinding? Result { get; private set; }
    public DeviceSetupWindow(MainViewModel model, KeyboardDevice device)
    {
        Ui.Setup(this, "Роль клавиатуры", 620, 530);
        var panel = new StackPanel { Margin = new(25) };
        panel.Children.Add(new TextBlock { Text = device.Name, FontSize = 23, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        var existing = model.Config.Devices.FirstOrDefault(d => d.DevicePath == device.Path);
        var role = new ComboBox { ItemsSource = new[] { "Не использовать как пульт", "Основная клавиатура", "Дополнительная — совместный режим" }, SelectedIndex = existing?.Primary == true ? 1 : existing?.Controller == true ? 2 : 0 };
        Ui.Field(panel, "Роль", role);
        var profiles = new ComboBox { ItemsSource = model.Profiles, SelectedItem = model.Profiles.FirstOrDefault(p => p.Id == existing?.ProfileId) ?? model.Profiles.First() }; Ui.Field(panel, "Профиль назначений", profiles);
        var layouts = new ComboBox { ItemsSource = Enum.GetValues<LayoutKind>().Select(k => new LayoutOption(k)), SelectedIndex = (int)(existing?.Layout ?? LayoutKind.Full) }; Ui.Field(panel, "Визуальная раскладка", layouts);
        panel.Children.Add(Ui.Text("Основная клавиатура никогда не выполняет физические назначения. Дополнительная работает совместно с обычным вводом. Глобальные сочетания Windows по вашей настройке могут действовать с любой клавиатуры.", true));
        panel.Children.Add(Ui.Text("Привязка сохраняется только по точному идентификатору. При смене идентификатора её потребуется восстановить вручную.", true));
        panel.Children.Add(Ui.Button("Сохранить роль и профиль", (_, _) =>
        {
            if (role.SelectedIndex == 2 && (!device.Connected || device.Ambiguous)) { Ui.Info(this, "Для роли пульта требуется подключённый и однозначный источник."); return; }
            Result = new() { DevicePath = device.Path, Name = device.Name, Primary = role.SelectedIndex == 1, Controller = role.SelectedIndex == 2,
                ProfileId = ((KeyboardProfile)profiles.SelectedItem).Id, Layout = ((LayoutOption)layouts.SelectedItem).Kind }; DialogResult = true;
        })); Content = panel;
    }
}
public sealed record LayoutOption(LayoutKind Kind) { public override string ToString() => Names.Layout(Kind); }
public sealed record RoleOption(AudioRole Role) { public override string ToString() => Names.Role(Role); }
public sealed class SceneWindow : Window
{
    public AudioScene? Result { get; private set; }
    public SceneWindow(MainViewModel model, AudioScene scene)
    {
        Ui.Setup(this, "Звуковой профиль", 620, 650);
        var root = new StackPanel { Margin = new(25) }; var name = new TextBox { Text = scene.Name, MaxLength = 100 };
        Ui.Field(root, "Название", name);
        AudioDevice[] Options(AudioFlow flow, string current)
        {
            var list = model.AudioDevices.Where(d => d.Flow == flow).ToList(); list.Insert(0, new("", "Не изменять это устройство", flow, 1, false, false, -1, false));
            if (current != "" && !list.Any(d => d.Id == current)) list.Add(new(current, "Сохранённое устройство (недоступно)", flow, 4, false, false, -1, false)); return list.ToArray();
        }
        var captureItems = Options(AudioFlow.Recording, scene.CaptureId); var playbackItems = Options(AudioFlow.Playback, scene.PlaybackId);
        var capture = new ComboBox { ItemsSource = captureItems, SelectedItem = captureItems.First(d => d.Id == scene.CaptureId) };
        var playback = new ComboBox { ItemsSource = playbackItems, SelectedItem = playbackItems.First(d => d.Id == scene.PlaybackId) };
        var captureLevel = new TextBox { Text = scene.CaptureVolume.ToString() }; var playbackLevel = new TextBox { Text = scene.PlaybackVolume.ToString() };
        Ui.Field(root, "Микрофон", capture); Ui.Field(root, "Громкость микрофона, %", captureLevel);
        Ui.Field(root, "Устройство воспроизведения", playback); Ui.Field(root, "Громкость воспроизведения, %", playbackLevel);
        var both = new CheckBox { Content = "Одновременно обычное устройство и устройство связи", IsChecked = scene.BothRoles }; root.Children.Add(both);
        root.Children.Add(Ui.Text("Сохранение не меняет звук Windows. Применение выполняется отдельной командой. При недоступном устройстве частичный результат будет явно показан.", true));
        root.Children.Add(Ui.Button("Сохранить профиль", (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(name.Text) || !int.TryParse(captureLevel.Text, out var cv) || !int.TryParse(playbackLevel.Text, out var pv) || cv is < 0 or > 100 || pv is < 0 or > 100) { Ui.Info(this, "Укажите название и громкость от 0 до 100%."); return; }
            var captureId = ((AudioDevice)capture.SelectedItem).Id; var playbackId = ((AudioDevice)playback.SelectedItem).Id;
            if (captureId == "" && playbackId == "") { Ui.Info(this, "Выберите хотя бы одно устройство."); return; }
            Result = new() { Id = scene.Id, Name = name.Text.Trim(), CaptureId = captureId, PlaybackId = playbackId, CaptureVolume = cv, PlaybackVolume = pv, BothRoles = both.IsChecked == true }; DialogResult = true;
        })); Content = new ScrollViewer { Content = root };
    }
}
public sealed class MicrophonePairWindow : Window
{
    public List<string>? Result { get; private set; }
    public MicrophonePairWindow(MainViewModel model)
    {
        Ui.Setup(this, "Быстрое переключение микрофонов", 600, 400);
        var root = new StackPanel { Margin = new(25) }; var microphones = model.AudioDevices.Where(d => d.Flow == AudioFlow.Recording).ToList();
        var a = new ComboBox { ItemsSource = microphones, SelectedItem = microphones.FirstOrDefault(d => d.Id == model.Config.Settings.QuickMicrophones.ElementAtOrDefault(0)) };
        var b = new ComboBox { ItemsSource = microphones, SelectedItem = microphones.FirstOrDefault(d => d.Id == model.Config.Settings.QuickMicrophones.ElementAtOrDefault(1)) };
        Ui.Field(root, "Основной микрофон", a); Ui.Field(root, "Микрофон беспроводных наушников или другой второй микрофон", b);
        root.Children.Add(Ui.Text("Будут переключаться обычное устройство записи и устройство связи. Сохранение пары не переключает устройства.", true));
        root.Children.Add(Ui.Button("Сохранить пару", (_, _) =>
        {
            if (a.SelectedItem is not AudioDevice first || b.SelectedItem is not AudioDevice second || first.Id == second.Id) { Ui.Info(this, "Выберите два разных микрофона."); return; }
            Result = [first.Id, second.Id]; DialogResult = true;
        })); Content = root;
    }
}

using System.Globalization;
using System.IO;
using System.Security.Principal;
using System.Text.Json;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace KeyboardCommander;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--audit-readonly") return Audit(args[1]);
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("ru-RU");
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(XmlLanguage.GetLanguage("ru-RU")));
        var capture = args.Length == 2 && args[0] == "--capture-ui";
        var data = capture ? Path.Combine(Path.GetFullPath(args[1]), "isolated-configuration") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KeyboardCommander");
        var store = new ConfigurationStore(data); var config = capture ? Configuration.Empty() : store.Load();
        if (args.Contains("--autostart") && (!store.Writable || !config.Settings.StartWithWindows)) return 0;
        var sid = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
        using var mutex = new Mutex(false, "Local\\KeyboardCommander-" + sid + (capture ? "-capture" : ""));
        using var activationEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\KeyboardCommander-Activate-" + sid);
        bool acquired; try { acquired = mutex.WaitOne(0); } catch (AbandonedMutexException) { acquired = true; }
        if (!acquired) { if (!capture) activationEvent.Set(); return 0; }
        try
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Theme.xaml") });
            var model = new MainViewModel(store, config, capture); var main = new MainWindow(model, capture); var captureCode = 0;
            app.DispatcherUnhandledException += (_, e) =>
            {
                if (capture) { captureCode = 1; app.Shutdown(1); }
                else
                {
                    try { model.Pause(true); } catch { model.Router.Paused = true; model.Engine?.Pause(true); }
                    model.Status = "Произошла ошибка. Назначения отключены; обычный ввод не блокируется. Журнал ввода не создавался.";
                }
                e.Handled = true;
            };
            RegisteredWaitHandle? activation = null;
            if (capture)
            {
                Offscreen(main);
                main.Loaded += async (_, _) => { try { await Capture(main, args[1]); } catch { captureCode = 1; } finally { main.Close(); } };
            }
            else
            {
                activation = ThreadPool.RegisterWaitForSingleObject(activationEvent, (_, _) => app.Dispatcher.BeginInvoke(main.RestoreWindow), null, Timeout.Infinite, false);
                if (config.Settings.StartMinimized && store.Writable)
                {
                    main.ShowActivated = false; EventHandler? once = null;
                    once = (_, _) => { main.ContentRendered -= once; main.Hide(); }; main.ContentRendered += once;
                }
            }
            var result = app.Run(main); activation?.Unregister(null); return capture ? captureCode : result;
        }
        catch
        {
            if (!capture) MessageBox.Show("Не удалось запустить Keyboard Commander. Проверьте доступ к пользовательской папке и свободное место.", "Keyboard Commander");
            return 1;
        }
        finally { mutex.ReleaseMutex(); }
    }
    private static int Audit(string file)
    {
        var keyboardCount = -1; var audioCount = -1; var captureCount = -1; var sessionCount = -1; var audioError = "";
        try { keyboardCount = KeyboardCatalog.Enumerate().Count; } catch { }
        try
        {
            using var audio = new AudioService();
            var devices = audio.Invoke(c => c.Devices(false)).GetAwaiter().GetResult();
            audioCount = devices.Count; captureCount = devices.Count(d => d.Flow == AudioFlow.Recording && d.Available);
            sessionCount = audio.Invoke(c => c.Sessions(false).Count).GetAwaiter().GetResult();
        }
        catch (Exception error) { while (error.InnerException is not null) error = error.InnerException; audioError = error.GetType().Name + ": " + error.Message; }
        bool soundpad = false, running = false;
        try { soundpad = SoundpadService.Detect() != ""; running = SoundpadService.IsRunning; } catch { }
        var result = new { KeyboardSources = keyboardCount, AudioEndpoints = audioCount, ActiveMicrophones = captureCount, AudioSessions = sessionCount, AudioError = audioError, SoundpadInstalled = soundpad, SoundpadRunning = running,
            RawInputRegistered = false, HotkeysRegistered = false, InputSent = false, AudioChanged = false, SoundpadCommandsSent = false };
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        File.WriteAllText(file, JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true })); return 0;
    }
    private static void Offscreen(Window window)
    { window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -20000; window.Top = -20000; window.ShowActivated = false; window.ShowInTaskbar = false; }
    private static async Task Render(Window window, string file)
    {
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle); window.UpdateLayout();
        var root = (FrameworkElement)VisualTreeHelper.GetChild(window, 0);
        var bitmap = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32); bitmap.Render(root);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap)); using var output = File.Create(file); png.Save(output);
    }
    private static async Task Capture(MainWindow window, string directory)
    {
        Directory.CreateDirectory(directory);
        var ticks = 0; var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) }; timer.Tick += (_, _) => ticks++; timer.Start();
        await Task.Run(async () => await Task.Delay(350)); timer.Stop(); if (ticks < 3) throw new InvalidOperationException();
        await Render(window, Path.Combine(directory, "01-main.png"));
        window.Sections.SelectedIndex = 1; await Render(window, Path.Combine(directory, "02-keyboards.png"));
        window.Sections.SelectedIndex = 2; await Render(window, Path.Combine(directory, "03-assignments.png"));
        window.Sections.SelectedIndex = 3; await Render(window, Path.Combine(directory, "04-soundpad.png"));
        window.Sections.SelectedIndex = 4; await Render(window, Path.Combine(directory, "05-audio.png"));
        window.Sections.SelectedIndex = 5; await Render(window, Path.Combine(directory, "06-hotkeys.png"));
        var assignment = new AssignmentWindow(window.Model, window.Model.Config.Assignments[1]); Offscreen(assignment); assignment.Show();
        await Render(assignment, Path.Combine(directory, "07-editor.png")); assignment.Close();
        File.WriteAllText(Path.Combine(directory, "Проверка-интерфейса.txt"), $"Настоящие WPF-окна отрисованы с демонстрационными данными. Обработано событий диспетчера: {ticks} за примерно 350 мс. Raw Input, глобальные сочетания, Soundpad, отправка ввода и изменения аудио не выполнялись.");
    }
}

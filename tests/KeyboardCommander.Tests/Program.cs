using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Text;
using KeyboardCommander;

var root = args.FirstOrDefault() ?? Path.Combine(Path.GetTempPath(), "KeyboardCommander-tests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root); var passed = 0;
void Assert(bool value, string message) { if (!value) throw new Exception(message); }
void Test(string name, Action body) { body(); passed++; Console.WriteLine("PASS " + name); }
async Task TestAsync(string name, Func<Task> body) { await body(); passed++; Console.WriteLine("PASS " + name); }
void Fails(Action body) { var failure = false; try { body(); } catch { failure = true; } Assert(failure, "Ожидался отказ"); }
static Configuration Fixture()
{
    var c = Configuration.Empty(); c.Devices = [new() { DevicePath = "КЛАВИАТУРА-А", Controller = true, ProfileId = c.ActiveProfileId }, new() { DevicePath = "КЛАВИАТУРА-Б", Primary = true, ProfileId = c.ActiveProfileId }];
    c.Assignments = [new() { ProfileId = c.ActiveProfileId, DevicePath = "КЛАВИАТУРА-А", KeyToken = "SC:003B", VirtualKey = 0x70, Name = "Действие А" }]; return c;
}
static List<KeyboardDevice> Devices() => [new() { Handle = 1, Path = "КЛАВИАТУРА-А" }, new() { Handle = 2, Path = "КЛАВИАТУРА-Б" }];
static RawKey Key(string device = "КЛАВИАТУРА-А", ushort scan = 0x3B, ushort vk = 0x70, bool up = false, ushort flags = 0, uint extra = 0) => new(device == "КЛАВИАТУРА-А" ? 1 : 2, device, scan, (ushort)(flags | (up ? 1 : 0)), vk, extra);
Test("Основная клавиатура не запускает физическое назначение", () =>
{
    var c = Fixture(); var r = new InputRouter(); r.Rebuild(c, Devices()); var hits = 0; r.Triggered += _ => hits++;
    r.Process(Key("КЛАВИАТУРА-Б")); Assert(hits == 0, "Сработала основная"); r.Process(Key()); Assert(hits == 1, "Не сработал пульт");
});
Test("Одинаковые физические клавиши двух пультов независимы", () =>
{
    var c = Fixture(); c.Devices[1].Primary = false; c.Devices[1].Controller = true; var b = c.Assignments[0].Copy(true); b.DevicePath = "КЛАВИАТУРА-Б"; b.Name = "Действие Б"; c.Assignments.Add(b);
    var r = new InputRouter(); r.Rebuild(c, Devices()); var names = new List<string>(); r.Triggered += a => names.Add(a.Name); r.Process(Key()); r.Process(Key("КЛАВИАТУРА-Б"));
    Assert(names.SequenceEqual(new[] { "Действие А", "Действие Б" }), "Источники объединены");
});
Test("Модификаторы не переносятся между физическими клавиатурами", () =>
{
    var c = Fixture(); c.Assignments[0].Modifiers = Modifiers.Control; var r = new InputRouter(); r.Rebuild(c, Devices()); var hits = 0; r.Triggered += _ => hits++;
    r.Process(Key("КЛАВИАТУРА-Б", 0x1D, 0x11)); r.Process(Key()); Assert(hits == 0, "Чужой Ctrl повлиял на назначение");
    r.Process(Key(up: true)); r.Process(Key(scan: 0x1D, vk: 0x11)); r.Process(Key()); Assert(hits == 1, "Свой Ctrl не распознан");
});
Test("Один цикл нажатия вызывает одно действие без автоповтора", () =>
{
    var r = new InputRouter(); r.Rebuild(Fixture(), Devices()); var hits = 0; r.Triggered += _ => hits++;
    for (var i = 0; i < 50; i++) r.Process(Key()); Assert(hits == 1, "Автоповтор запускает действие"); r.Process(Key(up: true)); r.Process(Key()); Assert(hits == 2, "Новое нажатие пропущено");
});
Test("Повтор громкости ограничен по частоте", () =>
{
    var c = Fixture(); c.Assignments[0].Repeat = true; c.Assignments[0].Steps = [new() { Kind = ActionKind.AudioVolumeStep, Value = 5 }]; var r = new InputRouter(); r.Rebuild(c, Devices()); var hits = 0; r.Triggered += _ => hits++;
    r.Process(Key()); for (var i = 0; i < 20; i++) r.Process(Key()); Assert(hits == 1, "Повтор не ограничен"); Thread.Sleep(140); r.Process(Key()); Assert(hits == 2, "Разрешённый повтор отсутствует");
});
Test("Повтор не разрешён для запуска приложений и последовательностей", () =>
{
    var a = Fixture().Assignments[0]; a.Repeat = true; Assert(Rules.Assignment(a) != "", "Повтор уведомлений разрешён");
    a.Steps = [new() { Kind = ActionKind.Launch, Target = @"C:\ПРИМЕР.exe" }]; Assert(Rules.Assignment(a) != "", "Повтор запуска разрешён");
});
Test("Расширенный Enter и обычный Enter имеют разные идентификаторы", () =>
{
    var normal = Key(scan: 0x1C, vk: 13); var extended = Key(scan: 0x1C, vk: 13, flags: 2); Assert(normal.Token != extended.Token && extended.Token == "SC:E0:001C", "Enter объединён");
});
Test("Pause с E1 не объединяется с NumLock", () => Assert(Key(scan: 0x45, vk: 0x13, flags: 4).Token != Key(scan: 0x45, vk: 0x90).Token, "E1 потерян"));
Test("Искусственный ввод и виртуальные Unicode-пакеты игнорируются", () =>
{
    var r = new InputRouter(); r.Rebuild(Fixture(), Devices()); var hits = 0; r.Triggered += _ => hits++;
    r.Process(Key(extra: RawInputService.SyntheticMarker)); r.Process(Key() with { Device = 0 }); r.Process(Key(vk: 0xE7)); Assert(hits == 0, "Искусственный ввод вызвал назначение");
});
Test("Неоднозначный одинаковый путь не разрешает выполнение", () =>
{
    var r = new InputRouter(); var list = Devices(); list.Add(new() { Handle = 3, Path = "КЛАВИАТУРА-А" }); r.Rebuild(Fixture(), list); var hits = 0; r.Triggered += _ => hits++; r.Process(Key()); Assert(hits == 0, "Неоднозначная привязка принята");
});
Test("Новый идентификатор не получает чужую привязку автоматически", () =>
{
    var r = new InputRouter(); var c = Fixture(); r.Rebuild(c, [new() { Handle = 2, Path = "НОВЫЙ-ИСТОЧНИК" }]); var hits = 0; r.Triggered += _ => hits++;
    r.Process(Key("НОВЫЙ-ИСТОЧНИК")); Assert(hits == 0, "Чужая привязка перенесена");
});
Test("Переподключение точного источника очищает удержание", () =>
{
    var r = new InputRouter(); var c = Fixture(); r.Rebuild(c, Devices()); var hits = 0; r.Triggered += _ => hits++; r.Process(Key()); r.RemoveDevice("КЛАВИАТУРА-А");
    r.Rebuild(c, Devices()); r.Process(Key() with { Device = 44 }); Assert(hits == 2, "Состояние удержания пережило отключение");
});
Test("Смена профиля при удержании не запускает новое назначение", () =>
{
    var c = Fixture(); var r = new InputRouter(); r.Rebuild(c, Devices()); var hits = 0; r.Triggered += _ => hits++; r.Process(Key());
    var p = new KeyboardProfile(); c.Profiles.Add(p); c.Devices[0].ProfileId = p.Id; var second = c.Assignments[0].Copy(true); second.ProfileId = p.Id; c.Assignments.Add(second);
    r.Rebuild(c, Devices()); r.Process(Key()); Assert(hits == 1, "Новый профиль сработал от удержания"); r.Process(Key(up: true)); r.Process(Key()); Assert(hits == 2, "Новый профиль не работает после отпускания");
});
Test("Режим назначения сообщает только диагностическое событие", () =>
{
    var r = new InputRouter { DiagnosticsEnabled = true }; r.Rebuild(Fixture(), Devices()); var actions = 0; var diagnostic = 0; r.Triggered += _ => actions++; r.DiagnosticKey += _ => diagnostic++;
    r.Process(Key()); Assert(actions == 0 && diagnostic == 1, "Режим обучения выполнил действие"); r.DiagnosticsEnabled = false; r.Process(Key()); Assert(actions == 0, "После обучения сработало удержание");
});
Test("Две клавиши Shift на одном устройстве сохраняют модификатор", () =>
{
    var c = Fixture(); c.Assignments[0].Modifiers = Modifiers.Shift; var r = new InputRouter(); r.Rebuild(c, Devices()); var hits = 0; r.Triggered += _ => hits++;
    r.Process(Key(scan: 0x2A, vk: 0x10)); r.Process(Key(scan: 0x36, vk: 0x10)); r.Process(Key(scan: 0x2A, vk: 0x10, up: true)); r.Process(Key()); Assert(hits == 1, "Правый Shift потерян");
});
Test("Защищённые и системные глобальные сочетания отклоняются", () =>
{
    Assert(!Gesture.AllowedGlobal(0x7B, Modifiers.Control) && !Gesture.AllowedGlobal(0x4D, Modifiers.Windows) && !Gesture.AllowedGlobal(0x2E, Modifiers.Control | Modifiers.Alt), "Защищённая комбинация принята");
    Assert(Gesture.AllowedGlobal(0x4D, Modifiers.Control | Modifiers.Alt), "Допустимое сочетание отвергнуто");
});
Test("RegisterHotKey: конфликт и освобождение через тестовый адаптер", () =>
{
    var api = new FakeHotkeys(); var a = Fixture().Assignments[0].Copy(); a.GlobalHotkey = true; a.VirtualKey = 0x4D; a.Modifiers = Modifiers.Control | Modifiers.Alt;
    using (var service = new HotkeyService(1, api))
    {
        var status = service.Apply([a]); Assert(status[a.Id] == "Зарегистрировано" && api.Registered.Values.Single().Item1.HasFlag(0x4000u), "MOD_NOREPEAT отсутствует");
        var firstId = api.Registered.Keys.Single(); service.Apply([a]); Assert(service.Find(firstId) is null && api.Registered.Count == 1, "Старое сообщение горячей клавиши осталось активным");
        api.Fail = true; status = service.Apply([a]); Assert(status[a.Id].Contains("занято") && api.Registered.Count == 0, "Конфликт не распознан");
    }
    Assert(api.Registered.Count == 0, "Горячие клавиши не освобождены");
});
var store = new ConfigurationStore(Path.Combine(root, "Настройки с пробелами"));
Test("Глобальный повтор громкости разрешается отдельно и ограничивается", () =>
{
    var api = new FakeHotkeys(); var a = Fixture().Assignments[0].Copy(); a.GlobalHotkey = true; a.VirtualKey = 0x4D; a.Modifiers = Modifiers.Control | Modifiers.Alt;
    a.Repeat = true; a.Steps = [new() { Kind = ActionKind.AudioVolumeStep, Value = 5 }];
    using var service = new HotkeyService(1, api); service.Apply([a]); var id = api.Registered.Keys.Single();
    Assert((api.Registered[id].Item1 & 0x4000) == 0 && service.Find(id) is not null && service.Find(id) is null, "Повтор не настроен или не ограничен");
});
Test("Настройки по умолчанию без автозапуска и историй ввода", () =>
{
    var c = store.Load(); Assert(!c.Settings.StartWithWindows && c.Devices.Count == 0 && c.Assignments.Count == 0, "Небезопасные значения по умолчанию");
    var json = System.Text.Json.JsonSerializer.Serialize(c); Assert(!json.Contains("LastKey") && !json.Contains("RawKey"), "Диагностика ввода сохранена");
});
Test("Атомарное сохранение, копия и независимое редактирование", () =>
{
    var c = Fixture(); store.Save(c); var copy = ConfigurationStore.Clone(c); copy.Profiles[0].Name = "Переименовано"; store.Save(copy);
    Assert(store.Load().Profiles[0].Name == "Переименовано" && c.Profiles[0].Name != "Переименовано" && File.Exists(store.FilePath + ".bak"), "Сохранение");
    Assert(!Directory.GetFiles(store.DirectoryPath, "*.tmp").Any(), "Остались временные файлы");
});
Test("Повреждённая конфигурация требует явного восстановления", () =>
{
    File.WriteAllText(store.FilePath, "{broken"); var recovered = store.Load(); Assert(!store.Writable && store.Warning != "", "Порча не замечена");
    Fails(() => store.Save(recovered)); store.Recover(recovered); Assert(store.Writable && Directory.GetFiles(store.DirectoryPath, "*.corrupt-*").Length == 1, "Повреждённый файл потерян");
});
Test("Импорт не запускает программы и не разрешает пульты автоматически", () =>
{
    var c = Fixture(); c.Settings.StartWithWindows = true; var imported = ConfigurationStore.ForImport(c);
    Assert(imported.Settings.Paused && !imported.Settings.StartWithWindows && imported.Assignments.All(a => !a.Enabled) && imported.Devices.All(d => !d.Controller), "Импорт активировал действия");
    Assert(c.Devices[0].Controller && c.Assignments[0].Enabled, "Исходная конфигурация изменилась");
});
Test("Ограничения последовательностей, цветов и физических токенов", () =>
{
    var a = Fixture().Assignments[0]; a.Steps = Enumerable.Range(0, 9).Select(_ => new ActionStep()).ToList(); Assert(Rules.Assignment(a) != "", "Разрешена длинная последовательность");
    a.Steps = [new() { DelayMilliseconds = 3001 }]; Assert(Rules.Assignment(a) != "", "Разрешена долгая задержка");
    a.Steps = [new()]; a.Color = "bad"; Assert(Rules.Assignment(a) != "", "Некорректный цвет");
    Assert(Rules.ValidToken("SC:E0:001C") && !Rules.ValidToken("ТЕКСТ:ПАРОЛЬ"), "Физическая клавиша хранится неправильно");
});
Test("Основная клавиатура не может одновременно быть пультом", () => { var c = Fixture(); c.Devices[1].Controller = true; Fails(() => Rules.Validate(c)); });
Test("Четыре визуальные раскладки не ограничивают универсальное назначение", () =>
{
    Assert(Enum.GetValues<LayoutKind>().All(k => KeyboardLayouts.Rows(k).Count > 0), "Нет раскладки");
    var a = Fixture().Assignments[0]; a.KeyToken = "SC:E0:00AA"; Assert(Rules.Assignment(a) == "", "Нестандартный скан-код отвергнут");
});
Test("Микрофон переключается по текущему состоянию Windows, не по счётчику", () =>
{
    using var native = new FakeAudio(); var audio = new AudioController(native);
    audio.Cycle(["mic-a", "mic-b"], AudioFlow.Recording, AudioRole.Both); Assert(native.DefaultId(AudioFlow.Recording, 0) == "mic-b", "Первое переключение");
    native.Current[(AudioFlow.Recording, 0)] = "mic-a"; audio.Cycle(["mic-a", "mic-b"], AudioFlow.Recording, AudioRole.General);
    Assert(native.DefaultId(AudioFlow.Recording, 0) == "mic-b", "Используется внутренний счётчик");
});
Test("Недоступная следующая цель сохраняет текущее устройство без случайной замены", () =>
{
    using var native = new FakeAudio(); native.Items[1] = native.Items[1] with { State = 8 }; var controller = new AudioController(native);
    Fails(() => controller.Cycle(["mic-a", "mic-b"], AudioFlow.Recording, AudioRole.Both)); Assert(native.Writes == 0 && native.DefaultId(AudioFlow.Recording, 0) == "mic-a", "Изменено устройство при недоступной цели");
});
Test("Обычное устройство и связь меняют только выбранные роли", () =>
{
    using var native = new FakeAudio(); var controller = new AudioController(native); controller.Change("mic-b", AudioFlow.Recording, AudioRole.Communications);
    Assert(native.Current[(AudioFlow.Recording, 2)] == "mic-b" && native.Current[(AudioFlow.Recording, 0)] == "mic-a", "Изменена обычная роль");
    controller.Change("mic-b", AudioFlow.Recording, AudioRole.Both); Assert(new[] { 0, 1, 2 }.All(role => native.Current[(AudioFlow.Recording, role)] == "mic-b"), "Изменены не все роли");
});
Test("Частичная смена ролей сообщается явно", () =>
{
    using var native = new FakeAudio { FailRole = 1 }; var controller = new AudioController(native); string message = "";
    try { controller.Change("mic-b", AudioFlow.Recording, AudioRole.Both); } catch (InvalidOperationException e) { message = e.Message; }
    Assert(message.Contains("частично") && native.Current[(AudioFlow.Recording, 0)] == "mic-b", "Частичное изменение скрыто");
});
Test("Звуковой профиль не скрывает частичный результат", () =>
{
    using var native = new FakeAudio(); native.Items[1] = native.Items[1] with { State = 8 }; var controller = new AudioController(native); string message = "";
    try { controller.ApplyScene(new() { CaptureId = "mic-b", PlaybackId = "out-b" }); } catch (InvalidOperationException e) { message = e.Message; }
    Assert(message.Contains("частично") && native.DefaultId(AudioFlow.Playback, 0) == "out-b" && native.DefaultId(AudioFlow.Recording, 0) == "mic-a", "Частичный профиль скрыт");
});
Test("Переключение звуковых профилей сверяет устройства и уровни Windows", () =>
{
    using var native = new FakeAudio(); var controller = new AudioController(native); var a = new AudioScene { CaptureId = "mic-a", PlaybackId = "out-a", CaptureVolume = 80, PlaybackVolume = 50 };
    var b = new AudioScene { CaptureId = "mic-b", PlaybackId = "out-b", CaptureVolume = 90, PlaybackVolume = 40 };
    controller.ToggleScenes(a, b); Assert(controller.Matches(b), "Первый профиль не сменился"); controller.ToggleScenes(a, b); Assert(controller.Matches(a), "Обратное переключение");
});
Test("Громкость и отключение адресуются выбранному устройству", () =>
{
    using var native = new FakeAudio(); var controller = new AudioController(native); controller.SetVolume("mic-b", AudioFlow.Recording, -5, true); controller.SetMute("mic-b", AudioFlow.Recording, true);
    Assert(native.Items.First(d => d.Id == "mic-b").Volume == 85 && native.Items.First(d => d.Id == "mic-b").Muted && !native.Items.First(d => d.Id == "mic-a").Muted, "Изменено другое устройство");
});
await TestAsync("Последовательность выполняется по порядку без внешних действий", async () =>
{
    var runner = new FakeRunner(); using var engine = new ActionEngine(runner); var a = Fixture().Assignments[0]; a.Steps = [new() { Target = "один" }, new() { Target = "два", DelayMilliseconds = 10 }];
    var result = await engine.Submit(a).WaitAsync(TimeSpan.FromSeconds(2)); Assert(result.Success && runner.Calls.SequenceEqual(["один", "два"]), "Порядок нарушен");
});
await TestAsync("Повторное нажатие не создаёт второй запуск выполняющегося действия", async () =>
{
    var runner = new FakeRunner { Wait = true }; using var engine = new ActionEngine(runner); var a = Fixture().Assignments[0];
    var first = engine.Submit(a); var second = await engine.Submit(a); Assert(!second.Success, "Двойной запуск поставлен в очередь"); engine.Pause(true); await first.WaitAsync(TimeSpan.FromSeconds(2));
});
await TestAsync("Аварийная пауза отменяет текущую и ожидающие работы", async () =>
{
    var runner = new FakeRunner { Wait = true }; using var engine = new ActionEngine(runner); var a = Fixture().Assignments[0]; var b = a.Copy(true);
    var first = engine.Submit(a); await Task.Delay(30); var second = engine.Submit(b); engine.Pause(true);
    Assert(!(await first.WaitAsync(TimeSpan.FromSeconds(2))).Success && !(await second.WaitAsync(TimeSpan.FromSeconds(2))).Success, "Пауза не отменила очередь");
    runner.Wait = false; engine.Pause(false); Assert((await engine.Submit(a)).Success, "Возобновление не работает");
});
await TestAsync("Ошибка останавливает оставшуюся последовательность", async () =>
{
    var runner = new FakeRunner { FailOn = "ошибка" }; using var engine = new ActionEngine(runner); var a = Fixture().Assignments[0]; a.Steps = [new() { Target = "один" }, new() { Target = "ошибка" }, new() { Target = "не выполнять" }];
    var result = await engine.Submit(a); Assert(!result.Success && result.Message.Contains("Выполнено действий: 1") && !runner.Calls.Contains("не выполнять"), "Ошибка скрыта или выполнение продолжилось");
});
await TestAsync("Отключение источника отменяет его действия, сохраняя другой пульт", async () =>
{
    var runner = new FakeRunner { Wait = true }; using var engine = new ActionEngine(runner); var a = Fixture().Assignments[0]; var b = a.Copy(true); b.DevicePath = "КЛАВИАТУРА-Б";
    var first = engine.Submit(a); await Task.Delay(30); var second = engine.Submit(b); runner.Wait = false; engine.CancelDevice(a.DevicePath);
    Assert(!(await first.WaitAsync(TimeSpan.FromSeconds(2))).Success && (await second.WaitAsync(TimeSpan.FromSeconds(2))).Success, "Отмена затронула другой источник или не сработала");
});
await TestAsync("Завершение освобождает ожидающие задания", async () =>
{
    var runner = new FakeRunner { Wait = true }; var engine = new ActionEngine(runner); var result = engine.Submit(Fixture().Assignments[0]); await Task.Delay(20); engine.Dispose();
    Assert(!(await result.WaitAsync(TimeSpan.FromSeconds(2))).Success, "Очередь зависла после закрытия");
});
Test("Команды Soundpad соответствуют документированному интерфейсу", () =>
{
    Assert(SoundpadService.Command(new() { Kind = ActionKind.SoundPlay, Value = 7, Speakers = true, Microphone = false }) == "DoPlaySound(7,true,false)", "Воспроизведение");
    Assert(SoundpadService.Command(new() { Kind = ActionKind.SoundReplay }) == "DoPlayCurrentSoundAgain()" && SoundpadService.Command(new() { Kind = ActionKind.SoundStop }) == "DoStopSound()", "Повтор / остановка");
    Fails(() => SoundpadService.Command(new() { Kind = ActionKind.Launch }));
});
Test("XML Soundpad: кириллица, номера, безопасное чтение без DTD", () =>
{
    var sounds = SoundpadService.ParseSounds("<Soundlist><Sound index='2' title='Тестовый звук'/><Sound index='1' title='Ещё один'/></Soundlist>");
    Assert(sounds.Count == 2 && sounds[0].Index == 1 && sounds[1].Title == "Тестовый звук", "Разбор XML");
    Fails(() => SoundpadService.ParseSounds("<!DOCTYPE x [<!ENTITY secret SYSTEM 'file:///C:/НЕЧИТАТЬ'>]><Soundlist>&secret;</Soundlist>"));
});
await TestAsync("Реальный локальный тестовый pipe: большой XML и полный UTF-8 ответ", async () =>
{
    var pipeName = "KeyboardCommander-test-" + Guid.NewGuid().ToString("N");
    using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Message, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    var xml = "<Soundlist>" + string.Concat(Enumerable.Range(1, 1400).Select(i => $"<Sound index='{i}' title='Тестовый звук {i} — проверка Юникода 😃'/>") ) + "</Soundlist>";
    var serving = Task.Run(async () =>
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5)); await server.WaitForConnectionAsync(timeout.Token);
        var buffer = new byte[512]; var count = await server.ReadAsync(buffer, timeout.Token); Assert(Encoding.UTF8.GetString(buffer,0,count) == "GetSoundlist()", "Неправильная команда");
        await server.WriteAsync(Encoding.UTF8.GetBytes(xml), timeout.Token); await server.FlushAsync(timeout.Token);
    });
    using var client = new SoundpadService(pipeName); var sounds = await client.Sounds(); await serving;
    Assert(sounds.Count == 1400 && sounds.Last().Title.EndsWith("😃"), "XML обрезан или UTF-8 повреждён");
});
await TestAsync("Отсутствующий Soundpad не выдаётся за выполненную команду", async () =>
{
    using var service = new SoundpadService("KeyboardCommander-no-server-" + Guid.NewGuid().ToString("N")); using var token = new CancellationTokenSource(200);
    var failed = false; try { await service.Request("IsAlive()", token.Token); } catch { failed = true; } Assert(failed, "Отсутствующий канал принят за успех");
});
await TestAsync("Отказ неподдерживаемой команды Soundpad отображается ошибкой", async () =>
{
    var pipeName = "KeyboardCommander-reject-" + Guid.NewGuid().ToString("N");
    using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Message, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    var serving = Task.Run(async () => { await server.WaitForConnectionAsync(); var buffer = new byte[512]; var bytes = await server.ReadAsync(buffer); Assert(bytes > 0, "Не получена тестовая команда"); await server.WriteAsync(Encoding.UTF8.GetBytes("R-404")); await server.FlushAsync(); });
    using var client = new SoundpadService(pipeName); var failed = false;
    try { await client.Execute(new() { Kind = ActionKind.SoundStop }, default); } catch (InvalidOperationException e) { failed = e.Message.Contains("не поддерживается"); }
    await serving; Assert(failed, "Неподдерживаемая команда выдана за успех");
});
Console.WriteLine($"ПРОЙДЕНО: {passed}. Физические клавиши, настоящие глобальные сочетания, звук Windows и Soundpad не изменялись. Нативный pipe использовался только с уникальным тестовым именем.");

sealed class FakeHotkeys : IHotkeyNative
{
    public bool Fail; public Dictionary<int,(uint,uint)> Registered = [];
    public bool Register(nint window,int id,uint modifiers,uint key) { if (Fail) return false; Registered[id]=(modifiers,key); return true; }
    public void Unregister(nint window,int id) => Registered.Remove(id);
}
static class TestExtensions { public static bool HasFlag(this uint value,uint flag) => (value & flag) != 0; }
sealed class FakeRunner : IActionRunner
{
    public volatile bool Wait; public string FailOn = ""; public ConcurrentQueue<string> Calls = new();
    public async Task<string> Run(ActionStep step,string origin,CancellationToken token)
    { Calls.Enqueue(step.Target); if (Wait) await Task.Delay(5000,token); if (step.Target == FailOn && FailOn != "") throw new InvalidOperationException("Тестовая ошибка"); return "Готово"; }
}
sealed class FakeAudio : IAudioNative
{
    public List<AudioDevice> Items = [new("mic-a","Микрофон А",AudioFlow.Recording,1,true,true,80,false),new("mic-b","Микрофон Б",AudioFlow.Recording,1,false,false,90,false),new("out-a","Вывод А",AudioFlow.Playback,1,true,true,50,false),new("out-b","Вывод Б",AudioFlow.Playback,1,false,false,40,false)];
    public Dictionary<(AudioFlow,int),string> Current = new() { [(AudioFlow.Recording,0)]="mic-a",[(AudioFlow.Recording,1)]="mic-a",[(AudioFlow.Recording,2)]="mic-a",[(AudioFlow.Playback,0)]="out-a",[(AudioFlow.Playback,1)]="out-a",[(AudioFlow.Playback,2)]="out-a" };
    public int Writes; public int FailRole = -1;
    public List<AudioDevice> GetDevices(bool watch=false) => Items.ToList();
    public List<AudioSession> GetSessions(bool watch=false) => [];
    public string DefaultId(AudioFlow flow,int role) => Current[(flow,role)];
    public void SetDefault(string id,int role) { if (role == FailRole) throw new InvalidOperationException("Тестовый отказ"); var flow=Items.First(d=>d.Id==id).Flow; Current[(flow,role)]=id; Writes++; }
    public void Volume(string id,int value,bool relative) { var i=Items.FindIndex(d=>d.Id==id); Items[i]=Items[i] with {Volume=Math.Clamp((relative?Items[i].Volume:0)+value,0,100)}; Writes++; }
    public void Mute(string id,bool? value) { var i=Items.FindIndex(d=>d.Id==id); Items[i]=Items[i] with {Muted=value??!Items[i].Muted}; Writes++; }
    public void Session(string application,int? volume,bool relative,bool toggleMute) { Writes++; }
    public void Dispose() { }
}

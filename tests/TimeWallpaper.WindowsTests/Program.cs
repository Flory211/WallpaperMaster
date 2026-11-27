using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TimeWallpaper;
using TimeWallpaper.Core;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args is ["--playback-smoke", var gif, var video])
        {
            RunPlaybackSmoke(gif, video);
            return;
        }

        var directory = Directory.CreateTempSubdirectory("TimeWallpaper-tests-");
        try
        {
            if (args is ["--window-smoke"])
            {
                RunWindowSmoke(directory.FullName);
                return;
            }

            Run(directory.FullName);
            RunDailyScenes(Directory.CreateDirectory(Path.Combine(directory.FullName, "daily")).FullName);
            RunAnimatedRules(Directory.CreateDirectory(Path.Combine(directory.FullName, "animated")).FullName);
            RunWidgetTests(Directory.CreateDirectory(Path.Combine(directory.FullName, "widgets")).FullName);
            ReleaseUpdateTests.Run().GetAwaiter().GetResult();
            Console.WriteLine("OK  Проверка релизов и целостности пакета обновления");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void RunWidgetTests(string directory)
    {
        var portrait = WriteImage(directory, "Фото.png", 100);
        var monochrome = BitmapSource.Create(2, 1, 96, 96, PixelFormats.Bgra32, null,
            new byte[] { 0, 0, 0, 255, 255, 255, 255, 255 }, 8);
        var backdrop = new WidgetBackdrop();
        backdrop.Prepare(new WallpaperBackdropInfo(null, WallpaperPosition.Stretch, Colors.Black, monochrome),
            new DisplayBounds(0, 0, 1920, 1080), Rect.Empty);
        var darkRegion = backdrop.Luminance(new Rect(0, 0, 0.45, 1));
        var lightRegion = backdrop.Luminance(new Rect(0.55, 0, 0.45, 1));
        Check("Автоконтраст выбирает белый текст над чёрными пикселями и чёрный над белыми",
            WidgetBackdrop.LightText(darkRegion) && !WidgetBackdrop.LightText(lightRegion));
        Check("Автоконтраст сохраняет текущий цвет рядом с порогом яркости",
            WidgetBackdrop.LightText(0.18, previous: true) && !WidgetBackdrop.LightText(0.18, previous: false));

        var kinds = Enum.GetValues<WidgetKind>();
        Check("В библиотеке 20 виджетов, у каждого пять подписанных вариантов",
            kinds.Length == 20 && kinds.All(kind => WidgetCatalog.Variants(kind).Distinct().Count() == 5));
        var styleHashes = new Dictionary<WidgetKind, int>();
        foreach (var kind in kinds)
        {
            var item = new WidgetItem(Guid.NewGuid(), kind);
            var now = new DateTime(2026, 11, 27, 14, 31, 0);
            var view = new WidgetCard();
            var reading = new WidgetReading("За минуту", "Оставшееся время", 0.55,
                [0.3, 0.8, 0.15], ["23:00  Первый", "09:00  Второй", "Третья строка"], portrait, [portrait]);
            var hashes = new HashSet<string>();
            for (var variant = 0; variant < 5; variant++)
            {
                view.Update(item with { Variant = variant }, reading, darkRegion, now);
                var size = new Size(WidgetCard.BaseWidth, WidgetCard.BaseHeight);
                view.Measure(size);
                view.Arrange(new Rect(size));
                view.UpdateLayout();
                var render = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
                render.Render(view);
                var pixels = new byte[(int)(size.Width * size.Height * 4)];
                render.CopyPixels(pixels, (int)size.Width * 4, 0);
                hashes.Add(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(pixels)));
            }
            styleHashes[kind] = hashes.Count;
        }
        Check("Все 100 вариантов отрисованы, пять вариантов каждого виджета различаются",
            styleHashes.Values.All(count => count == 5));
        foreach (var pair in styleHashes.Where(pair => pair.Value != 5))
            Console.WriteLine($"Совпавшие варианты: {pair.Key}, уникальных {pair.Value}");

        using var data = new WidgetData();
        var invalidDate = new WidgetItem(Guid.NewGuid(), WidgetKind.Countdown) { Content = "0001-01-01 +07:00" };
        Check("Недопустимая дата в виджете не прерывает обновление",
            data.Read(invalidDate, DateTime.Now, null).Value == "—");

        var settings = new SettingsStore(directory);
        var expected = new WidgetItem(Guid.NewGuid(), WidgetKind.Note)
        {
            Variant = 4, X = .32, Y = .74, Scale = 1.3, Opacity = .8, Color = "#A73CC8",
            Tone = WidgetTone.Dark, Content = "Важное дело"
        };
        settings.Save(Settings.Empty() with { Decorations = new DecorationOptions(Effect: DecorationEffect.Sakura)
        {
            Widgets = [expected], EffectColor = "#D46C96", EffectDensity = .8, EffectSpeed = 1.5
        } });
        var reloaded = new SettingsStore(directory);
        reloaded.Load();
        Check("Положение, размер, цвет и стиль сохраняются вместе с параметрами эффекта",
            reloaded.Problem == null && reloaded.Current.Decorations.Widgets.Single() == expected
            && reloaded.Current.Decorations.Effect == DecorationEffect.Sakura
            && reloaded.Current.Decorations.EffectColor == "#D46C96"
            && reloaded.Current.Decorations.EffectDensity == .8 && reloaded.Current.Decorations.EffectSpeed == 1.5);
    }

    private static void RunWindowSmoke(string directory)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources["PrimaryButton"] = new Style(typeof(Button));
        app.Resources["Card"] = new Style(typeof(Border));
        var store = new SettingsStore(directory);
        using var scheduler = new WallpaperScheduler(store, () => new TestWallpaper());
        var first = new MainWindow(store, scheduler) { AllowClose = true, ShowActivated = false, ShowInTaskbar = false };
        first.Show();
        first.Width = 760;
        first.Height = 470;
        Pump(TimeSpan.FromMilliseconds(500));
        first.Close();

        var restored = new SettingsStore(directory);
        restored.Load();
        using var reopenedScheduler = new WallpaperScheduler(restored, () => new TestWallpaper());
        var second = new MainWindow(restored, reopenedScheduler) { AllowClose = true, ShowActivated = false, ShowInTaskbar = false };
        second.Show();
        Pump(TimeSpan.FromMilliseconds(100));
        Check("Окно открывается с сохранённой шириной и высотой",
            Math.Abs(second.ActualWidth - 760) < 2 && Math.Abs(second.ActualHeight - 470) < 2);
        var effects = (Button)second.FindName("DecorationsButton");
        var bottom = effects.TranslatePoint(new Point(effects.ActualWidth, effects.ActualHeight), second);
        Check("Кнопка эффектов видна сразу даже в небольшом окне",
            effects.IsVisible && bottom.X <= second.ActualWidth && bottom.Y < 145);
        second.Close();
        app.Shutdown();
    }

    private static void Run(string directory)
    {
        var folder = Directory.CreateDirectory(Path.Combine(directory, "Мои обои")).FullName;
        var firstPath = WriteImage(folder, "Картинка 1.png", 0);
        var secondPath = WriteImage(folder, "Картинка 2.png", 255);
        var singlePath = WriteImage(directory, "Обои второго монитора.png", 128);
        var now = DateTime.Now.AddMinutes(-2);
        var folderRule = new Rule(Guid.NewGuid(), "A", now.DayOfWeek, TimeOnly.FromDateTime(now), null, SourceKind.Folder, folder);
        var fileRule = folderRule with { Id = Guid.NewGuid(), MonitorId = "B", SourceKind = SourceKind.File, Path = singlePath };
        var store = new SettingsStore(directory);
        var decorations = new DecorationOptions(Clock: true, Date: true, NextChange: true,
            Effect: DecorationEffect.Snow, MonitorId: "B");
        var windowSize = new WindowSize(1040, 810, Maximized: true);
        store.Save(Settings.Empty() with
        {
            Rules = [folderRule, fileRule],
            Dark = true,
            Decorations = decorations,
            AutoUpdates = false,
            MainWindowSize = windowSize
        });

        var desktop = new TestWallpaper();
        var scheduler = new WallpaperScheduler(store, () => desktop);
        scheduler.Check();
        var chosen = desktop.Applied["A"];
        Check("Папка и файл применились на разных мониторах",
            (chosen == firstPath || chosen == secondPath) && desktop.Applied["B"] == singlePath);
        Check("Предпросмотр активного правила показывает выбранную картинку",
            scheduler.Preview(folderRule, out var example) == chosen && !example);
        Check("Для неактивной папки показан пример", scheduler.Preview(folderRule with { Id = Guid.NewGuid() }, out example) != null && example);
        scheduler.Check();
        Check("Обычная проверка не повторяет установку", desktop.Calls.Count == 2);
        scheduler.Check(force: true);
        Check("Ручное применение использует прежний выбор", desktop.Calls.Count == 4 && desktop.Applied["A"] == chosen);

        store = new SettingsStore(directory);
        store.Load();
        Check("После перезапуска сохранились тема, правила и выбор", store.Current.Dark
            && store.Current.Rules.SequenceEqual([folderRule, fileRule]) && store.Current.Choices[folderRule.Id].Path == chosen);
        Check("Виджеты, эффект и настройка обновлений сохраняются после перезапуска",
            store.Current.Decorations.Widgets.Count == 0
            && store.Current.Decorations with { Widgets = decorations.Widgets } == decorations
            && !store.Current.AutoUpdates);
        Check("Размер окна и развёрнутое состояние сохраняются после перезапуска",
            store.Current.MainWindowSize == windowSize);
        scheduler = new WallpaperScheduler(store, () => desktop);
        scheduler.Check();
        Check("Запуск применяет ту же случайную картинку", desktop.Applied["A"] == chosen);

        File.Move(chosen, chosen + ".bak");
        scheduler.Check();
        var replacement = desktop.Applied["A"];
        Check("При исчезновении выбранной картинки доступна замена",
            replacement != chosen && (replacement == firstPath || replacement == secondPath));

        File.Move(replacement, replacement + ".bak");
        var bCalls = desktop.Calls.Count(id => id == "B");
        scheduler.Check(force: true);
        Check("Пустая папка не мешает применению на другом мониторе",
            scheduler.Problem?.Contains("В папке нет доступных изображений") == true
            && desktop.Calls.Count(id => id == "B") == bCalls + 1 && desktop.Applied["A"] == replacement);

        File.Move(singlePath, singlePath + ".bak");
        scheduler.Check(force: true);
        Check("Для исчезнувшего файла видна ошибка, обои сохранены",
            scheduler.Problem?.Contains("Файл недоступен") == true && desktop.Applied["B"] == singlePath);

        File.Move(chosen + ".bak", chosen);
        File.Move(replacement + ".bak", replacement);
        var occurrence = Schedule.Active(store.Current.Rules, "A", DateTime.Now)!;
        store.Save(store.Current with
        {
            Choices = new Dictionary<Guid, ImageChoice> { [folderRule.Id] = new(occurrence.Start.AddDays(-7), folder, replacement) }
        });
        scheduler.Check(force: true);
        Check("При новом наступлении правило избегает предыдущей картинки", desktop.Applied["A"] == chosen);

        desktop.Attached.RemoveAt(0);
        bCalls = desktop.Calls.Count(id => id == "A");
        scheduler.Check();
        desktop.Attached.Insert(0, new Display("A", "Монитор A"));
        scheduler.Check();
        Check("После подключения монитора активное правило применено снова",
            desktop.Calls.Count(id => id == "A") == bCalls + 1 && desktop.Applied["A"] == chosen);

        var config = Path.Combine(directory, "settings.json");
        const string damaged = "{broken";
        File.WriteAllText(config, damaged);
        store = new SettingsStore(directory);
        store.Load();
        var backup = Directory.GetFiles(directory, "settings-damaged-*.json").Single();
        Check("Повреждённые настройки и их копия сохранены",
            store.CanRecover && store.Problem != null && File.ReadAllText(config) == damaged && File.ReadAllText(backup) == damaged);
        store.Save(Settings.Empty(), recover: true);
        Check("Пустые настройки создаются явно, копия остаётся",
            store.Problem == null && File.ReadAllText(config) != damaged && File.ReadAllText(backup) == damaged);
    }

    private static void RunDailyScenes(string directory)
    {
        var root = Directory.CreateDirectory(Path.Combine(directory, "Места")).FullName;
        var first = Directory.CreateDirectory(Path.Combine(root, "Лес")).FullName;
        var second = Directory.CreateDirectory(Path.Combine(root, "Горы", "Ракурс 1")).FullName;
        var incomplete = Directory.CreateDirectory(Path.Combine(root, "Проба")).FullName;
        WriteImage(incomplete, "01-Утро.png", 0);
        string[] frames = ["01-Утро.png", "02-День.png", "03-К-вечеру.png", "04-Вечер.png", "05-Ночь.png"];
        foreach (var name in frames)
        {
            WriteImage(first, name, 0);
            WriteImage(second, name, 255);
        }

        TimeOnly[] times = [new(7, 30), new(11, 0), new(15, 0), new(17, 0), new(19, 0)];
        var rules = (from monitor in new[] { "A", "B" }
                     from day in Enum.GetValues<DayOfWeek>()
                     from i in Enumerable.Range(0, frames.Length)
                     select new Rule(Guid.NewGuid(), monitor, day, times[i], null, SourceKind.DailyScene, root)
                     {
                         Frame = (SceneFrame)(i + 1)
                     }).ToList();
        var store = new SettingsStore(directory);
        store.Save(Settings.Empty() with { Rules = rules });
        var dayStart = new DateTime(2026, 11, 29);
        var clock = dayStart.AddHours(8);
        var desktop = new TestWallpaper();
        var scheduler = new WallpaperScheduler(store, () => desktop, () => clock);
        scheduler.Check();
        var choice = Path.GetDirectoryName(desktop.Applied["A"]);
        Check("Место на день общее для двух мониторов, неполный набор пропущен",
            (choice == first || choice == second) && desktop.Applied["A"] == desktop.Applied["B"]);

        foreach (var i in Enumerable.Range(0, frames.Length))
        {
            clock = dayStart.Add(times[i].ToTimeSpan());
            scheduler.Check();
            Check($"Кадр {i + 1} из того же места на обоих мониторах",
                desktop.Applied["A"] == Path.Combine(choice!, frames[i]) && desktop.Applied["A"] == desktop.Applied["B"]);
        }

        clock = dayStart.AddDays(1).AddHours(1);
        store = new SettingsStore(directory);
        store.Load();
        scheduler = new WallpaperScheduler(store, () => desktop, () => clock);
        scheduler.Check(force: true);
        Check("После полуночи и перезапуска сохраняется прошлое место до утра",
            desktop.Applied["A"] == Path.Combine(choice!, frames[4])
            && desktop.Applied["A"] == desktop.Applied["B"]);
        clock = dayStart.AddDays(1).Add(times[0].ToTimeSpan());
        scheduler.Check();
        var nextChoice = Path.GetDirectoryName(desktop.Applied["A"]);
        Check("На границе недели утром выбирается другое место",
            nextChoice != choice && (nextChoice == first || nextChoice == second) && desktop.Applied["A"] == desktop.Applied["B"]);
        var active = Schedule.Active(rules, "A", clock)!.Rule;
        Check("Предпросмотр показывает текущий кадр", scheduler.Preview(active, out var example) == desktop.Applied["A"] && !example);

        File.Move(desktop.Applied["A"], desktop.Applied["A"] + ".bak");
        scheduler.Check();
        Check("При пропаже кадра оба монитора переходят на доступное место",
            desktop.Applied["A"] == Path.Combine(choice!, frames[0]) && desktop.Applied["A"] == desktop.Applied["B"]);

        File.Move(Path.Combine(nextChoice!, frames[0] + ".bak"), Path.Combine(nextChoice!, frames[0]));
        var staggered = rules.Select(rule => rule.MonitorId == "B" && rule.Frame == SceneFrame.Morning
            ? rule with { Start = new TimeOnly(8, 0) } : rule).ToList();
        store.Save(store.Current with { Rules = staggered });
        clock = dayStart.AddDays(2).AddHours(7.75);
        scheduler.Check();
        var shared = Path.GetDirectoryName(desktop.Applied["A"]);
        Check("Если часы смен отличаются, оба монитора всё равно показывают одно место",
            shared == nextChoice && desktop.Applied["B"] == Path.Combine(shared!, frames[4]));

        File.Move(Path.Combine(shared!, frames[4]), Path.Combine(shared!, frames[4] + ".bak"));
        scheduler.Check();
        Check("Пропажа одного из разных кадров обновляет место сразу на обоих мониторах",
            desktop.Applied["A"] == Path.Combine(choice!, frames[0]) && desktop.Applied["B"] == Path.Combine(choice!, frames[4]));

        File.Move(Path.Combine(shared!, frames[4] + ".bak"), Path.Combine(shared!, frames[4]));
        var excluded = string.Equals(choice, second, StringComparison.Ordinal) ? Path.GetDirectoryName(second)! : first;
        File.WriteAllText(Path.Combine(excluded, ".wallpapermaster-ignore"), "");
        scheduler.Check();
        Check("Исключённая папка и её подпапки пропускаются сразу на обоих мониторах",
            desktop.Applied["A"] == Path.Combine(shared!, frames[0]) && desktop.Applied["B"] == Path.Combine(shared!, frames[4]));
        clock = clock.AddDays(1);
        scheduler.Check();
        Check("Исключённое место не возвращается следующим утром",
            desktop.Applied["A"] == Path.Combine(shared!, frames[0]) && desktop.Applied["B"] == Path.Combine(shared!, frames[4]));
    }

    private static void RunAnimatedRules(string directory)
    {
        var still = WriteImage(directory, "Фото.png", 0);
        var gif = Path.Combine(directory, "Кадры.GIF");
        File.WriteAllBytes(gif, Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7"));
        var video = Path.Combine(directory, "Клип.mp4");
        File.WriteAllBytes(video, [0, 0, 0, 20, 0x66, 0x74, 0x79, 0x70, 0x69, 0x73, 0x6f, 0x6d]);
        var monday = new DateTime(2026, 11, 23);
        var now = monday.AddHours(7);
        var morning = new Rule(Guid.NewGuid(), "A", DayOfWeek.Monday, new TimeOnly(8, 0), new TimeOnly(9, 0), SourceKind.File, gif);
        var afternoon = morning with { Id = Guid.NewGuid(), Start = new TimeOnly(11, 0), End = null, Path = video };
        var evening = afternoon with { Id = Guid.NewGuid(), Start = new TimeOnly(14, 0), Path = still };
        var otherScreen = evening with { Id = Guid.NewGuid(), MonitorId = "B", Start = new TimeOnly(0, 0) };
        Check("Правило принимает GIF и MP4", morning.ValidationError() is null && afternoon.ValidationError() is null);
        var store = new SettingsStore(directory);
        store.Save(Settings.Empty() with { Rules = [morning, afternoon, evening, otherScreen] });
        var desktop = new TestWallpaper();
        var animations = new TestAnimations();
        using var scheduler = new WallpaperScheduler(store, () => desktop, () => now, animations);
        now = monday.AddHours(8);
        scheduler.Check();
        Check("GIF запускается на выбранном мониторе, другой показывает фото",
            animations.Playing.GetValueOrDefault("A") == gif && desktop.Applied.GetValueOrDefault("B") == still);
        scheduler.Check();
        Check("Проверка каждые несколько секунд не перезапускает GIF", animations.Starts == 1);
        now = monday.AddHours(9);
        scheduler.Check();
        Check("После окончания периода GIF останавливается", !animations.Playing.ContainsKey("A"));
        now = monday.AddHours(11);
        scheduler.Check();
        Check("Видео запускается по расписанию", animations.Playing.GetValueOrDefault("A") == video);
        animations.ReportFailure!();
        scheduler.Check();
        Check("Ошибка видео видна и не запускает файл заново при каждой проверке",
            scheduler.Problem?.Contains("Не удалось воспроизвести") == true && animations.Starts == 2);
        scheduler.Check(force: true);
        Check("Видео можно повторно запустить вручную", animations.Starts == 3);
        now = monday.AddHours(14);
        scheduler.Check();
        Check("Обычные обои сменяют видео на том же мониторе",
            desktop.Applied.GetValueOrDefault("A") == still && !animations.Playing.ContainsKey("A"));

        var mixed = Path.Combine(directory, "Файлы");
        Directory.CreateDirectory(mixed);
        var badVideo = Path.Combine(mixed, "Нерабочее видео.mp4");
        File.Copy(video, badVideo);
        var fallback = WriteImage(mixed, "Запасные обои.png", 128);
        var folder = afternoon with { Path = mixed, SourceKind = SourceKind.Folder };
        store.Save(Settings.Empty() with
        {
            Rules = [folder],
            Choices = new() { [folder.Id] = new(monday.AddHours(11), mixed, badVideo) }
        });
        scheduler.Check();
        animations.ReportFailure!();
        scheduler.Check();
        Check("Папка после ошибки видео выбирает другой файл",
            desktop.Applied["A"] == fallback && store.Current.Choices[folder.Id].Path == fallback);
    }

    private static void RunPlaybackSmoke(string gif, string video)
    {
        using var wallpaper = new Wallpaper();
        var screen = wallpaper.Displays().Last();
        var bounds = screen.Bounds;
        // Use a small test window on the last monitor without replacing its static background.
        var testArea = screen with { Bounds = bounds with { Width = 320, Height = 180 } };
        using var animations = new DesktopAnimations();
        var failed = false;
        animations.Play(testArea, gif, () => failed = true);
        var image = PresentationSource.CurrentSources.OfType<HwndSource>()
            .Select(source => source.RootVisual).OfType<Image>().Single();
        var bitmap = (BitmapSource)image.Source;
        byte[] Pixels()
        {
            var bytes = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
            bitmap.CopyPixels(bytes, bitmap.PixelWidth * 4, 0);
            return bytes;
        }
        var first = Pixels();
        Pump(TimeSpan.FromMilliseconds(450));
        Check("Реальный GIF на слое рабочего стола меняет кадры",
            !failed && animations.IsPlaying(testArea, gif) && !first.SequenceEqual(Pixels()));
        Check("Автоконтраст получает цветные пиксели работающего GIF",
            HasColor(animations.SampleFrame(testArea.Id)));

        animations.Play(testArea, video, () => failed = true);
        var media = PresentationSource.CurrentSources.OfType<HwndSource>()
            .Select(source => source.RootVisual).OfType<MediaElement>().Single();
        var highest = TimeSpan.Zero;
        var looped = false;
        for (var i = 0; i < 40 && !failed && !looped; i++)
        {
            Pump(TimeSpan.FromMilliseconds(100));
            var position = media.Position;
            if (highest.TotalMilliseconds > 600 && position < highest - TimeSpan.FromMilliseconds(300))
                looped = true;
            if (position > highest)
                highest = position;
        }
        Check("Реальный MP4 на слое рабочего стола зациклен и без звука",
            !failed && media.NaturalVideoWidth > 0 && looped && media.IsMuted && animations.IsPlaying(testArea, video));
        Check("Автоконтраст получает цветные пиксели работающего MP4",
            HasColor(animations.SampleFrame(testArea.Id)));
        animations.Stop(testArea.Id);
        Check("Временное окно обоев освобождено", !animations.IsPlaying(testArea, video));

        static bool HasColor(BitmapSource? frame)
        {
            if (frame == null)
                return false;
            var pixels = new byte[frame.PixelWidth * frame.PixelHeight * 4];
            frame.CopyPixels(pixels, frame.PixelWidth * 4, 0);
            return Enumerable.Range(0, pixels.Length / 4)
                .Any(i => pixels[i * 4] != pixels[i * 4 + 1] || pixels[i * 4 + 1] != pixels[i * 4 + 2]);
        }
    }

    private static void Pump(TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = duration };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private sealed class TestAnimations : IAnimatedWallpaper
    {
        public Dictionary<string, string> Playing { get; } = [];
        public int Starts { get; private set; }
        public Action? ReportFailure { get; private set; }
        public bool IsPlaying(Display display, string path) => Playing.GetValueOrDefault(display.Id) == path;
        public void Play(Display display, string path, Action failed)
        {
            Playing[display.Id] = path;
            Starts++;
            ReportFailure = failed;
        }
        public void Stop(string id) => Playing.Remove(id);
        public void Dispose() => Playing.Clear();
    }

    private static string WriteImage(string directory, string file, byte shade)
    {
        var name = Path.Combine(directory, file);
        var bitmap = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { shade, shade, shade, 255 }, 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(name);
        encoder.Save(stream);
        return name;
    }

    private static void Check(string label, bool condition)
    {
        Console.WriteLine((condition ? "OK  " : "FAIL  ") + label);
        if (!condition)
            Environment.ExitCode = 1;
    }

    private sealed class TestWallpaper : IWallpaper
    {
        public List<Display> Attached { get; } = [new("A", "Монитор A"), new("B", "Монитор B")];
        public Dictionary<string, string> Applied { get; } = [];
        public List<string> Calls { get; } = [];
        public List<Display> Displays() => [.. Attached];
        public void Set(string monitorId, string path)
        {
            Applied[monitorId] = path;
            Calls.Add(monitorId);
        }
        public void Dispose() { }
    }
}

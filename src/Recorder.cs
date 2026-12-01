// metla.txt. Recorder.cs — короткие сцены окна в кадры PNG для GIF в README (ключ --record папка [--scene имя]).
// Данные только выдуманные (как у --demo и --shot): категории, автозапуск и программы из Demo. Окно metla.txt на
// экран не выходит: его содержимое лежит карточкой на выдуманных обоях в одном невидимом окне далеко за краем экрана,
// которое не берёт фокус и не попадает в Alt+Tab и на панель задач. Движение настоящее: идут те же анимации, что на
// экране (появление страницы, набегающее число, лист с вопросом, переключатели), а курсор выдуманный — наведение и
// нажатия идут теми же событиями мыши, что у настоящего. Проверка и очистка в demo мгновенные, поэтому в записи их ход
// растянут выдуманными шагами (MainWindow.RecScan…, RecClean…). Кадр снимается RenderTargetBitmap 25 раз в секунду
// по часам: если снимок не успел, следующий номер повторяет его, и запись идёт с той же скоростью, что и на экране.
// Диск (кроме папки с кадрами), реестр, хаб и сеть не трогаются; прежние кадры в папке не удаляются — нужна пустая.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Path = System.Windows.Shapes.Path;

namespace DevTxt.Metla
{
    // Сцена: что в кадре, его размер, сколько длится и что происходит в момент t (мс от начала)
    class RecScene
    {
        public Grid Root;
        public double W, H, Scale = 1.5;   // 1.5: кадр шире GIF (800), а снимок успевает за 25 к/с
        public int Ms;
        public Action Start;          // перед первым кадром: страница появляется, начальное состояние
        public Action<long> Step;
        public readonly RecPointer Pointer = new RecPointer();
        readonly List<KeyValuePair<long, Action>> events = new List<KeyValuePair<long, Action>>();
        int fired;

        // Разовое событие: нажатие, буква в поиске, шаг проверки. События идут по времени, каждое — один раз.
        public void At(long ms, Action a)
        {
            int i = events.Count;
            while (i > 0 && events[i - 1].Key > ms) i--;
            events.Insert(i, new KeyValuePair<long, Action>(ms, a));
        }

        public void Run(long t)
        {
            while (fired < events.Count && events[fired].Key <= t) events[fired++].Value();
            if (Step != null) Step(t);
        }

        // Курсор — поверх всего кадра
        public void AddPointer()
        {
            Panel.SetZIndex(Pointer.Root, 1000);
            Root.Children.Add(Pointer.Root);
        }
    }

    // Нарисованный курсор: обычная стрелка Windows, при нажатии чуть сжимается (как в записи dock.txt)
    class RecPointer
    {
        public readonly Canvas Root = new Canvas { IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Width = 0, Height = 0 };
        readonly TranslateTransform at = new TranslateTransform();
        readonly ScaleTransform press = new ScaleTransform(1, 1);
        Point now;

        public RecPointer()
        {
            var arrow = new Path
            {
                Data = Geometry.Parse("M0,0 L0,17 L4.1,13.1 L7,19.6 L9.8,18.4 L6.9,12 L12.4,12 Z"), Fill = Brushes.White, Stroke = Brushes.Black, StrokeThickness = 1.1,
                StrokeLineJoin = PenLineJoin.Round, RenderTransform = press,
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 4, ShadowDepth = 1.5, Direction = 270, Opacity = 0.45, Color = Colors.Black }
            };
            Root.Children.Add(arrow);
            Root.RenderTransform = at;
        }

        public Point At { get { return now; } }
        public void Move(Point p) { now = p; at.X = p.X; at.Y = p.Y; }
        public void Press(bool down) { press.ScaleX = press.ScaleY = down ? 0.86 : 1; }
    }

    // Наведение выдуманным курсором: над какой целью он сейчас — той MouseEnter, ушёл — MouseLeave (как у настоящей мыши)
    class RecHover
    {
        readonly FrameworkElement frame;
        public readonly List<FrameworkElement> Targets = new List<FrameworkElement>();
        FrameworkElement hot;

        public RecHover(FrameworkElement frame) { this.frame = frame; }

        public void Update(Point p)
        {
            FrameworkElement now = null;
            foreach (FrameworkElement t in Targets)
                if (t != null && t.IsVisible && t.IsHitTestVisible && Recorder.Bounds(t, frame).Contains(p)) now = t;
            if (now == hot) return;
            if (hot != null) hot.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseLeaveEvent });
            hot = now;
            if (hot != null) hot.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseEnterEvent });
        }
    }

    // Общий вид выдуманного у всей семьи dev.txt: те же обои, что под записями dock.txt (DemoLook там же)
    static class DemoLook
    {
        // Выдуманные обои: тёмная основа, по ней сине-фиолетовый градиент и розоватое свечение снизу справа
        public static Grid Wallpaper()
        {
            var g = new Grid { Background = new SolidColorBrush(Tokens.Dark.Surface), IsHitTestVisible = false };   // audit:ok — обои записи всегда тёмные, как у dock.txt
            g.Children.Add(new Border { Background = new LinearGradientBrush(Ui.Alpha(Tokens.Palette.Blue, 0.62), Ui.Alpha(Tokens.Palette.Purple, 0.62), 20) });
            var glow = new RadialGradientBrush(Ui.Alpha(Tokens.Palette.Pink, 0.38), Ui.Alpha(Tokens.Palette.Pink, 0)) { Center = new Point(0.82, 1.05), GradientOrigin = new Point(0.82, 1.05), RadiusX = 0.55, RadiusY = 0.9 };
            g.Children.Add(new Border { Background = glow });
            return g;
        }
    }

    static class Recorder
    {
        public static readonly string[] Scenes = { "hero", "clean", "startup", "programs" };
        public const int FrameMs = 40;              // 25 кадров в секунду
        const double WinW = 900, WinH = 600;        // окно в кадре — поменьше обычного (минимум 900×560), чтобы текст в GIF читался
        const double Pad = 22;                    // поле обоев вокруг окна

        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hwnd, int index, int value);

        // Имя сцены из --scene: без него — hero; незнакомое — null
        public static string SceneName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "hero";
            return Array.IndexOf(Scenes, name) >= 0 ? name : null;
        }

        // Путь курсора по опорным точкам: t, x, y, t, x, y… Между точками — плавно разгоняется и тормозит.
        public static Point Track(double t, params double[] k)
        {
            if (t <= k[0]) return new Point(k[1], k[2]);
            for (int i = 0; i + 5 < k.Length; i += 3)
            {
                if (t > k[i + 3]) continue;
                double u = Smooth((t - k[i]) / Math.Max(1, k[i + 3] - k[i]));
                return new Point(k[i + 1] + (k[i + 4] - k[i + 1]) * u, k[i + 2] + (k[i + 5] - k[i + 2]) * u);
            }
            return new Point(k[k.Length - 2], k[k.Length - 1]);
        }

        public static double Smooth(double u)
        {
            u = Math.Max(0, Math.Min(1, u));
            return u * u * (3 - 2 * u);
        }

        // В папке уже лежат кадры (0001.png и т. п.): запись их не удаляет и не смешивается с ними
        public static bool HasFrames(string folder)
        {
            if (!Directory.Exists(folder)) return false;
            foreach (string f in Directory.GetFiles(folder, "*.png"))
                if (Regex.IsMatch(System.IO.Path.GetFileName(f), @"^\d{4}\.png$")) return true;
            return false;
        }

        // Место элемента в кадре — из разметки
        public static Rect Bounds(FrameworkElement e, Visual frame)
        {
            return new Rect(e.TranslatePoint(new Point(0, 0), (UIElement)frame), new Size(e.ActualWidth, e.ActualHeight));
        }

        // Точка внутри элемента (fx, fy — доли его ширины и высоты) в координатах кадра
        static Point Spot(FrameworkElement e, Visual frame, double fx, double fy)
        {
            Rect r = Bounds(e, frame);
            return new Point(r.X + r.Width * fx, r.Y + r.Height * fy);
        }

        // Нажатие и отпускание левой кнопки — те же события, что от настоящей мыши
        static void Down(UIElement e) { if (e != null) e.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent }); }
        static void Up(UIElement e) { if (e != null) e.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent }); }

        // Записывает сцену в папку: 0001.png, 0002.png… Код выхода 0 — всё записано; 2 — незнакомая сцена; 1 — не вышло.
        public static int Run(Application app, string folder, string name)
        {
            string scene = SceneName(name);
            if (scene == null) { Console.Error.WriteLine("Нет такой сцены: " + name + " (есть " + string.Join(", ", Scenes) + ")"); return 2; }
            if (HasFrames(folder)) { Console.Error.WriteLine("В папке уже есть кадры, укажите пустую: " + folder); return 1; }
            try { Directory.CreateDirectory(folder); }
            catch (Exception e) { Console.Error.WriteLine("Не удалось создать папку для кадров: " + e.Message); return 1; }

            RecScene s = Build(scene);
            TextElement.SetFontFamily(s.Root, Ui.TextFont);
            TextOptions.SetTextFormattingMode(s.Root, TextFormattingMode.Ideal);
            s.AddPointer();

            // Невидимое окно: далеко за краем любого монитора, без фокуса, без Alt+Tab и панели задач
            var host = new Window
            {
                Title = "metla.txt — запись", WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Topmost = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = -32000, Width = s.W, Height = s.H, Background = Ui.Bg, Content = s.Root,
                FontFamily = Ui.TextFont, UseLayoutRounding = true
            };
            host.SourceInitialized += delegate
            {
                IntPtr h = new WindowInteropHelper(host).Handle;
                SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x08000000 | 0x80);   // GWL_EXSTYLE: WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
            };

            int pw = (int)Math.Round(s.W * s.Scale), ph = (int)Math.Round(s.H * s.Scale), total = s.Ms / FrameMs, written = 0, shots = 0, result = 1;
            long renderMs = 0;
            var rtb = new RenderTargetBitmap(pw, ph, 96 * s.Scale, 96 * s.Scale, PixelFormats.Pbgra32);
            // Сжатие в PNG — в фоне, в несколько потоков: снимок кадра на главном потоке не ждёт диска
            var queue = new BlockingCollection<KeyValuePair<byte[], int[]>>(16);
            var workers = new List<Thread>();
            Exception failure = null;
            for (int i = 0; i < Math.Max(2, Math.Min(4, Environment.ProcessorCount - 1)); i++)
            {
                var th = new Thread(delegate()
                {
                    foreach (var job in queue.GetConsumingEnumerable())
                    {
                        try
                        {
                            BitmapSource bmp = BitmapSource.Create(pw, ph, 96 * s.Scale, 96 * s.Scale, PixelFormats.Pbgra32, null, job.Key, pw * 4);
                            var enc = new PngBitmapEncoder();
                            enc.Frames.Add(BitmapFrame.Create(bmp));
                            byte[] png;
                            using (var ms = new MemoryStream()) { enc.Save(ms); png = ms.ToArray(); }
                            foreach (int n in job.Value) File.WriteAllBytes(System.IO.Path.Combine(folder, n.ToString("0000") + ".png"), png);
                        }
                        catch (Exception e) { failure = e; }
                    }
                });
                th.IsBackground = true;
                th.Start();
                workers.Add(th);
            }

            var clock = Stopwatch.StartNew();
            long start = -1;
            EventHandler frame = null;
            Action finish = delegate
            {
                CompositionTarget.Rendering -= frame;
                queue.CompleteAdding();
                foreach (Thread th in workers) th.Join();
                result = failure == null ? 0 : 1;
                if (failure != null) Console.Error.WriteLine(failure);
                else Console.WriteLine("Записано кадров: " + written + " (снято " + shots + ", остальные — повторы; снимок в среднем " + (renderMs / Math.Max(1, shots)) + " мс) в " + folder);
                try { host.Close(); } catch { }
                app.Shutdown();
            };
            frame = delegate
            {
                if (start < 0) start = clock.ElapsedMilliseconds;
                long t = clock.ElapsedMilliseconds - start;
                s.Run(t);
                int due = Math.Min(total, (int)(t / FrameMs) + 1);
                if (due <= written) return;
                long r0 = clock.ElapsedMilliseconds;
                s.Root.UpdateLayout();
                rtb.Clear();
                rtb.Render(s.Root);
                var px = new byte[pw * ph * 4];
                rtb.CopyPixels(px, pw * 4, 0);
                var numbers = new int[due - written];
                for (int i = 0; i < numbers.Length; i++) numbers[i] = written + 1 + i;
                written = due;
                shots++;
                renderMs += clock.ElapsedMilliseconds - r0;
                queue.Add(new KeyValuePair<byte[], int[]>(px, numbers));
                if (written >= total) finish();
            };
            // Окно разложено и показано (за краем экрана): начальное состояние сцены, потом кадры
            host.ContentRendered += delegate
            {
                if (s.Start != null) s.Start();
                CompositionTarget.Rendering += frame;
            };
            // Что-то пошло не так и кадры не идут — не висим вечно
            var guard = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(s.Ms + 30000) };
            guard.Tick += delegate { guard.Stop(); Console.Error.WriteLine("Запись не закончилась вовремя"); result = 1; app.Shutdown(); };
            guard.Start();
            host.Show();
            app.Run();
            return result;
        }

        // ───────── Кадр: окно metla.txt карточкой на обоях ─────────
        // Окно с выдуманными данными (как у --demo); его содержимое — в кадр, само окно не показывается
        static RecScene Frame(int page, out MainWindow w, out FrameworkElement content)
        {
            w = new MainWindow(true, page);
            w.Recording = true;
            content = (FrameworkElement)w.Content;
            w.Content = null;
            content.Width = WinW; content.Height = WinH;

            var s = new RecScene { W = WinW + 2 * Pad, H = WinH + 2 * Pad };
            var root = new Grid { Width = s.W, Height = s.H, ClipToBounds = true, UseLayoutRounding = true };
            // Обои и тень окна не меняются — рисуются один раз в картинку: размытие тени не пересчитывается на каждом кадре
            var radius = new CornerRadius(Tokens.Radius.Block);
            var back = new Grid { Width = s.W, Height = s.H };
            back.Children.Add(DemoLook.Wallpaper());
            back.Children.Add(new Border
            {
                Width = WinW, Height = WinH, CornerRadius = radius, Background = Ui.Bg,
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 36, ShadowDepth = 10, Direction = 270, Opacity = 0.5, Color = Colors.Black }
            });
            back.Measure(new Size(s.W, s.H));
            back.Arrange(new Rect(0, 0, s.W, s.H));
            back.UpdateLayout();
            var still = new RenderTargetBitmap((int)Math.Round(s.W * s.Scale), (int)Math.Round(s.H * s.Scale), 96 * s.Scale, 96 * s.Scale, PixelFormats.Pbgra32);
            still.Render(back);
            still.Freeze();
            root.Children.Add(new Image { Source = still, Width = s.W, Height = s.H, Stretch = Stretch.Fill, IsHitTestVisible = false });
            // Само окно: скруглённые углы, как у окна Windows 11
            var card = new Border { Width = WinW, Height = WinH, Child = content, Clip = new RectangleGeometry(new Rect(0, 0, WinW, WinH), Tokens.Radius.Block, Tokens.Radius.Block) };
            root.Children.Add(card);
            root.Children.Add(new Border { Width = WinW, Height = WinH, CornerRadius = radius, BorderBrush = Ui.Rim, BorderThickness = new Thickness(1), IsHitTestVisible = false });
            s.Root = root;
            return s;
        }

        static RecScene Build(string scene)
        {
            if (scene == "clean") return Clean();
            if (scene == "startup") return StartupScene();
            if (scene == "programs") return ProgramsScene();
            return Hero();
        }

        // Точка в окне (доли его ширины и высоты) — в координатах кадра
        static Point InWin(double fx, double fy) { return new Point(Pad + WinW * fx, Pad + WinH * fy); }

        // Ход курсора от from к цели, место которой берётся из разметки на каждом кадре (цель может ещё вырастать)
        static Point Glide(long t, long t0, long t1, Point from, Point to)
        {
            double u = Smooth((t - t0) / (double)Math.Max(1, t1 - t0));
            return new Point(from.X + (to.X - from.X) * u, from.Y + (to.Y - from.Y) * u);
        }

        // «Обзор»: идёт проверка по категориям, она кончается, большое число набегает, у категорий появляются размеры;
        // курсор подходит к «Очистить выбранное»
        static RecScene Hero()
        {
            MainWindow w;
            FrameworkElement content;
            RecScene s = Frame(MainWindow.POverview, out w, out content);
            s.Ms = 5200;
            var hover = new RecHover(s.Root);
            hover.Targets.Add(w.MainButton);
            MainWindow win = w;
            s.Start = delegate { win.RecScanStart(); win.ShowPage(MainWindow.POverview); };
            // Шаги проверки — по настоящим названиям категорий
            List<Category> cats = Scanner.Categories();
            for (int i = 0; i < cats.Count; i++)
            {
                string title = cats[i].Title;
                s.At(200 + i * 260, delegate { win.RecScanStep(title); });
            }
            s.At(2100, delegate { win.RecScanDone(); });

            Point rest = InWin(0.66, 0.5);
            Point from = rest, to = rest;
            s.At(2500, delegate { to = Spot(win.MainButton, s.Root, 0.5, 0.55); });
            s.Step = delegate(long t)
            {
                Point p = t < 2500 ? Track(t, 0, rest.X + 30, rest.Y + 40, 1600, rest.X, rest.Y) : Glide(t, 2500, 3600, from, to);
                s.Pointer.Move(p);
                hover.Update(p);
            };
            return s;
        }

        // «Очистка»: курсор включает «Кэш браузеров» (итог в строке состояния растёт), нажимает «Очистить выбранное» —
        // вырастает лист с точными числами; «Удалить …» — идёт ход очистки, внизу — итог
        static RecScene Clean()
        {
            MainWindow w;
            FrameworkElement content;
            RecScene s = Frame(MainWindow.PClean, out w, out content);
            s.Ms = 6600;
            MainWindow win = w;
            FrameworkElement sw = w.CleanView.SwitchOf("browsers");
            var hover = new RecHover(s.Root);
            hover.Targets.Add(sw);
            hover.Targets.Add(w.MainButton);
            s.Start = delegate
            {
                win.ShowPage(MainWindow.PClean);
                // Окно в кадре невысокое: страница прокручена так, чтобы строка «Кэш браузеров» была видна целиком внизу
                content.UpdateLayout();
                ScrollViewer view = win.CleanView.Root;
                double y = sw.TranslatePoint(new Point(0, 0), (UIElement)view.Content).Y;
                view.ScrollToVerticalOffset(Math.Max(0, y + sw.ActualHeight + 34 - view.ViewportHeight));
            };

            Point start = InWin(0.62, 0.36), swAt = start, btnAt = start, yesFrom = start;
            FrameworkElement yes = null;
            s.At(300, delegate { swAt = Spot(sw, s.Root, 0.5, 0.55); });
            s.At(1250, delegate { s.Pointer.Press(true); Down(sw); });
            s.At(1370, delegate { s.Pointer.Press(false); Up(sw); });
            s.At(1500, delegate { btnAt = Spot(win.MainButton, s.Root, 0.5, 0.55); });
            s.At(2550, delegate { s.Pointer.Press(true); Down(win.MainButton); });
            s.At(2670, delegate { s.Pointer.Press(false); Up(win.MainButton); yes = win.SheetConfirm; hover.Targets.Add(yes); });
            s.At(2800, delegate { yesFrom = s.Pointer.At; });
            s.At(3850, delegate { s.Pointer.Press(true); Down(yes); });
            s.At(3970, delegate { s.Pointer.Press(false); Up(yes); });
            Point away = start;
            s.At(4100, delegate { away = s.Pointer.At; });   // откуда курсор отходит после нажатия
            s.At(5700, delegate { win.RecCleanDone(); });
            s.Step = delegate(long t)
            {
                Point p;
                if (t < 300) p = start;
                else if (t < 1500) p = Glide(t, 300, 1150, start, swAt);
                else if (t < 2800) p = Glide(t, 1500, 2450, swAt, btnAt);
                else if (t < 4100) p = yes == null ? yesFrom : Glide(t, 2800, 3700, yesFrom, Spot(yes, s.Root, 0.5, 0.55));
                else p = Glide(t, 4100, 4900, away, new Point(away.X + 70, away.Y + 90));
                s.Pointer.Move(p);
                hover.Update(p);
                if (win.RecCleaning) win.RecCleanStep((t - 4050) / 1500.0);
            };
            return s;
        }

        // «Автозапуск»: курсор выключает одну запись; ниже — группа «Приложения dev.txt» с «Управляется в core.txt»
        static RecScene StartupScene()
        {
            MainWindow w;
            FrameworkElement content;
            RecScene s = Frame(MainWindow.PStartup, out w, out content);
            s.Ms = 4600;
            MainWindow win = w;
            FrameworkElement sw = w.StartupView.SwitchOf("Discord");
            var hover = new RecHover(s.Root);
            hover.Targets.Add(sw);
            s.Start = delegate { win.ShowPage(MainWindow.PStartup); };
            Point start = InWin(0.6, 0.62), to = start;
            s.At(400, delegate { to = Spot(sw, s.Root, 0.5, 0.55); });
            s.At(1450, delegate { s.Pointer.Press(true); Down(sw); });
            s.At(1570, delegate { s.Pointer.Press(false); Up(sw); });
            s.Step = delegate(long t)
            {
                Point p = t < 400 ? start : t < 1800 ? Glide(t, 400, 1300, start, to) : Glide(t, 2000, 2800, to, new Point(to.X - 120, to.Y + 150));
                s.Pointer.Move(p);
                hover.Update(p);
            };
            return s;
        }

        // «Программы»: в поиске по буквам набирается запрос, список сужается
        static RecScene ProgramsScene()
        {
            MainWindow w;
            FrameworkElement content;
            RecScene s = Frame(MainWindow.PPrograms, out w, out content);
            s.Ms = 4400;
            MainWindow win = w;
            Field search = w.ProgramsView.Search;
            s.Start = delegate { win.ShowPage(MainWindow.PPrograms); };
            Point start = InWin(0.72, 0.6), to = start;
            s.At(300, delegate { to = Spot(search.Root, s.Root, 0.82, 0.6); });   // правее набранного: текст не закрыт
            s.At(1200, delegate { s.Pointer.Press(true); });
            s.At(1320, delegate { s.Pointer.Press(false); search.Box.Focus(); });
            const string query = "видео";
            for (int i = 0; i < query.Length; i++)
            {
                string part = query.Substring(0, i + 1);
                s.At(1600 + i * 260, delegate { search.Text = part; });
            }
            s.Step = delegate(long t)
            {
                Point p = t < 300 ? start : t < 3000 ? Glide(t, 300, 1100, start, to) : Glide(t, 3000, 3700, to, new Point(to.X + 60, to.Y + 110));
                s.Pointer.Move(p);
            };
            return s;
        }
    }
}

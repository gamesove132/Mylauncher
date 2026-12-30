using System;
using System.ComponentModel;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using MyLauncher.App.Themes;
using MyLauncher.App.UI;
using MyLauncher.Core;
using MyLauncher.Presentation;
using MyLauncher.Settings;

namespace MyLauncher.App
{
    public partial class MainWindow : Window
    {
        readonly MainViewModel main;
        readonly DispatcherTimer resize = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        readonly DispatcherTimer memory = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        readonly DispatcherTimer moving = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        Shell shell;
        System.Windows.Media.Imaging.BitmapSource blurred;
        Window log;
        TextBox logBox;
        string sceneToken = "";
        double blurScaleX = 1, blurScaleY = 1;

        public MainWindow(MainViewModel main)
        {
            InitializeComponent();
            this.main = main;
            TitleBar.Darken(this);
            var area = SystemParameters.WorkArea;
            Width = Math.Min(Width, area.Width);
            Height = Math.Min(Height, area.Height);
            MinWidth = Math.Min(MinWidth, area.Width);
            MinHeight = Math.Min(MinHeight, area.Height);

            main.Probe = () =>
            {
                var m = LauncherApp.Memory();
                return Performance.Probe(m[0], m[1], RenderCapability.Tier >> 16, SystemParameters.IsRemoteSession);
            };
            main.DetectPerformance(false);
            Build();
            main.Rebuilt += Build;
            main.AppearanceChanged += () => Repaint(true);
            main.App.PropertyChanged += (s, e) => { if (e.PropertyName == "GameRunning") PauseSnow(false); };
            main.PropertyChanged += OnMainChanged;
            main.App.LogAdded += line => Dispatcher.BeginInvoke((Action)(() => AppendLog(line)));

            resize.Tick += (s, e) => { resize.Stop(); Repaint(false); };
            SizeChanged += (s, e) => { resize.Stop(); resize.Start(); };
#if !NET46
            // вікно перетягнули на монітор з іншим масштабом
            DpiChanged += (s, e) => { resize.Stop(); resize.Start(); };
#endif
            memory.Tick += (s, e) => main.RefreshRam();
            memory.Start();
            // під час перетягування вікна та в згорнутому стані сніг не рухається
            moving.Tick += (s, e) => { moving.Stop(); PauseSnow(false); };
            LocationChanged += (s, e) => { PauseSnow(true); moving.Stop(); moving.Start(); };
            StateChanged += (s, e) => PauseSnow(false);
            Loaded += (s, e) => { Repaint(false); Appear(shell.SidebarHost, -14, 0); Appear(shell.ContentHost, 0, 14); };
            // на вкладці імпорту Esc закриває вікно перенесення
            PreviewKeyDown += (s, e) =>
            {
                if (e.Key != System.Windows.Input.Key.Escape || main.PageKey != "import") return;
                main.Import.CloseCommand.Execute(null);
                e.Handled = true;
            };
        }

        void PauseSnow(bool dragging)
        {
            Snow.Pause(dragging || WindowState == WindowState.Minimized || main.App.GameRunning);
        }

        /// <summary>Плавна поява з невеликим зсувом; у режимі без анімацій нічого не робить.</summary>
        void Appear(FrameworkElement element, double fromX, double fromY)
        {
            if (!main.Animations) return;
            var move = new TranslateTransform();
            element.RenderTransform = move;
            var time = TimeSpan.FromMilliseconds(240);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            element.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, time) { FillBehavior = FillBehavior.Stop });
            move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(fromX, 0, time) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
            move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fromY, 0, time) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        }

        /// <summary>Заново створює інтерфейс (зміна мови або папки гри).</summary>
        void Build()
        {
            Layout.Children.Clear();
            shell = new Shell { DataContext = main };
            Layout.Children.Add(shell);
            shell.LayoutUpdated += (s, e) => PlaceBlur();
            ApplyScale();
            UpdateChrome();
            if (IsLoaded) Repaint(false);
        }

        void OnMainChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "PageKey" && shell != null)
            {
                shell.Scroller.ScrollToTop();
                Appear(shell.PageHost, 0, 12);
            }
            if (e.PropertyName == "IsBedrock") UpdateChrome();
        }

        void UpdateChrome()
        {
            shell.JavaButton.SetResourceReference(StyleProperty, main.IsJava ? "Primary" : "Secondary");
            shell.BedrockButton.SetResourceReference(StyleProperty, main.IsBedrock ? "Primary" : "Secondary");
            var caps = main.Theme == "winter" && main.Animations ? Visibility.Visible : Visibility.Collapsed;
            shell.SidebarCap.Visibility = caps;
            shell.ContentCap.Visibility = caps;
        }

        void ApplyScale()
        {
            var k = main.UiScale / 100.0;
            Layout.LayoutTransform = k == 1 ? Transform.Identity : new ScaleTransform(k, k);
        }

        void Repaint(bool fade)
        {
            ApplyScale();
            int w = (int)Root.ActualWidth, h = (int)Root.ActualHeight;
            if (w < 300 || h < 300) return;
            var theme = main.Theme;
            bool full = main.FullEffects, blur = main.BlurEnabled;
            var presentation = PresentationSource.FromVisual(this);
            double dpi = presentation == null || presentation.CompositionTarget == null ? 1 : presentation.CompositionTarget.TransformToDevice.M11;
            var token = string.Join("|", theme, w.ToString(), h.ToString(), dpi.ToString(), theme == "glass" ? main.CustomBackground : "", full.ToString(), blur.ToString());
            if (Palette.Current == null || Palette.Current.Key != theme) Palette.Apply(Application.Current.Resources, theme);
            UpdateChrome();
            if (token != sceneToken)
            {
                sceneToken = token;
                var scene = Scenes.Create(theme, w, h, main.CustomBackground, full, dpi);
                // полегшений режим: удвічі слабше розмиття на ще меншій копії
                blurred = !blur ? scene : Scenes.Blur(scene, Palette.Current.Blur * (full ? 2 : 1), full ? 4 : 8);
                // Viewbox задається в одиницях WPF, а не в пікселях
                blurScaleX = blurred.Width / w;
                blurScaleY = blurred.Height / h;
                SceneOld.BeginAnimation(OpacityProperty, null);
                SceneOld.Source = null;
                if (fade && main.Animations && Scene.Source != null)
                {
                    SceneOld.Source = Scene.Source;
                    SceneOld.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(260)));
                }
                Scene.Source = scene;
                PlaceBlur();
            }
            Snow.Start(theme, main.ShowParticles);
            PauseSnow(false);
        }

        /// <summary>Ефект скла: під панеллю показуємо той самий фрагмент фону, але розмитий.</summary>
        void PlaceBlur()
        {
            if (blurred == null || shell == null) return;
            Place(shell.SidebarHost, shell.SidebarBlur);
            Place(shell.ContentHost, shell.ContentBlur);
        }

        void Place(FrameworkElement host, Border target)
        {
            if (!host.IsVisible || host.ActualWidth < 1 || !Root.IsAncestorOf(host)) return;
            // LayoutInformation замість TransformToAncestor: анімація появи не повинна зсувати фон під склом
            var offset = VisualTreeHelper.GetOffset(host);
            var parent = (Visual)VisualTreeHelper.GetParent(host);
            var area = parent.TransformToAncestor(Root).TransformBounds(new Rect(new Point(offset.X, offset.Y), new Size(host.ActualWidth, host.ActualHeight)));
            var view = new Rect(area.X * blurScaleX, area.Y * blurScaleY, area.Width * blurScaleX, area.Height * blurScaleY);
            var old = target.Background as ImageBrush;
            if (old != null && old.ImageSource == blurred && old.Viewbox == view) return;
            target.Background = new ImageBrush(blurred) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = view };
        }

        public void ShowLog()
        {
            if (log != null) { log.Activate(); return; }
            logBox = new TextBox
            {
                IsReadOnly = true, AcceptsReturn = true, FontFamily = new FontFamily("Consolas"), Text = main.App.LogText(),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalContentAlignment = VerticalAlignment.Top
            };
            log = new Window { Title = I18n.T("Журнал"), Width = 860, Height = 520, Content = logBox, Owner = this };
            log.SetResourceReference(BackgroundProperty, "DialogBack");
            TitleBar.Darken(log);
            log.Closed += (s, e) => { log = null; logBox = null; };
            log.Show();
            logBox.ScrollToEnd();
        }

        void AppendLog(string line)
        {
            if (logBox == null) return;
            // не даємо вікну журналу рости без меж під час довгої гри
            if (logBox.LineCount > LauncherApp.LogKeep) logBox.Text = main.App.LogText();
            else logBox.AppendText(Environment.NewLine + line);
            logBox.ScrollToEnd();
        }

        /// <summary>--selftest: відкриває кожну сторінку в кожній темі та мові; будь-яка помилка XAML завершує з кодом 1.</summary>
        public void SelfTest()
        {
            var errors = new BindingErrors();
            System.Diagnostics.PresentationTraceSources.Refresh();
            System.Diagnostics.PresentationTraceSources.DataBindingSource.Switch.Level = System.Diagnostics.SourceLevels.Error;
            System.Diagnostics.PresentationTraceSources.DataBindingSource.Listeners.Add(errors);
            var pages = new[] { "home", "fps", "import", "mods", "catalog", "packs", "rpcatalog", "skins", "servers", "accounts", "friends", "settings", "storage", "about", "developer", "bhome", "bpacks" };
            main.AutoImportSearch = false; // без сканування дисків під час самоперевірки
            main.App.Config.DeveloperMode = true;
            foreach (var language in Core.I18n.Languages)
            {
                main.SetLanguage(language.Key);
                foreach (var theme in Settings.Config.Themes)
                {
                    main.Theme = theme;
                    foreach (var page in pages)
                    {
                        if (page == "bhome") main.App.Config.Edition = "bedrock";
                        if (page == "home") main.App.Config.Edition = "java";
                        main.Navigate(page);
                        UpdateLayout();
                        Repaint(false);
                        Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, (Action)(() => { }));
                    }
                    main.Navigate("settings");
                    foreach (var tab in main.Settings.Tabs)
                    {
                        main.Settings.Category = tab.Key;
                        UpdateLayout();
                        Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, (Action)(() => { }));
                    }
                    // усі кроки імпорту, щоб створилися шаблони кожного з них
                    main.App.Config.Edition = "java";
                    main.Navigate("import");
                    for (int step = 1; step <= 6; step++)
                    {
                        main.Import.ShowSample(step);
                        UpdateLayout();
                        Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, (Action)(() => { }));
                    }
                }
            }
            // повідомлення прив'язок - для перегляду людиною: частину з них дає сам стандартний стиль WPF
            if (errors.Text.Length > 0) System.IO.File.WriteAllText("selftest-bindings.txt", errors.Text.ToString());
        }

        class BindingErrors : System.Diagnostics.TraceListener
        {
            public readonly StringBuilder Text = new StringBuilder();
            public override void Write(string message) { }
            public override void WriteLine(string message) { if (Text.Length < 8000) Text.AppendLine(message); }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Honest.AppRouter.Setup;

public partial class MainWindow : Window
{
    private const int PageWelcome = 0;
    private const int PageLicense = 1;
    private const int PageDirectory = 2;
    private const int PageComponents = 3;
    private const int PageTasks = 4;
    private const int PageConfirm = 5;
    private const int PageInstall = 6;
    private const int PageFinish = 7;
    private const int PageError = 8;

    private sealed record HudLine(string Text, Brush Brush);

    private readonly bool _testMode;
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly ObservableCollection<HudLine> _hud = new();
    private readonly Dictionary<string, string> _checks = new(StringComparer.OrdinalIgnoreCase);

    private TimeSpan _lastFrame;
    private int _page = PageWelcome;
    private bool _installing;
    private bool _failed;
    private string _lastStage = "prepare";
    private bool _reduceMotion;

    private string _installDir = string.Empty;
    private bool _componentProxyBridge = true;
    private bool _taskDesktop;
    private bool _taskStartMenu = true;
    private bool _taskAutostart;
    private bool _taskLaunchApp = false;
    private bool _licenseAccepted;

    private SetupRunner? _runner;
    private CancellationTokenSource? _cancellation;
    private string _logPath = string.Empty;

    public MainWindow(bool testMode, bool standalone = false)
    {
        _testMode = testMode;

        InitializeComponent();

        _installDir = testMode
            ? Path.Combine(Path.GetTempPath(), "HAR-Cyber-Test")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "HONEST", "AppRouter");

        _logPath = Path.Combine(Path.GetTempPath(), "honest-approuter-install.log");

        LoadLogo();
        HudList.ItemsSource = _hud;

        _timer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(33)
        };
        _timer.Tick += OnAnimationTick;
        _timer.Start();

        if (standalone)
        {
            // Режим --capture: интерфейс никогда не показывается, поэтому дерево
            // отвязывается от окна и рендерится напрямую в RenderTargetBitmap.
            var content = (FrameworkElement)Content;
            Content = null;
            _renderRoot = content;
        }
        else
        {
            Loaded += (_, _) =>
            {
                EnableDarkTitleBar();
                ShowPage(PageWelcome);
                FadeIn(PageHost);
            };
        }

        Closing += (_, e) =>
        {
            if (_installing)
            {
                MessageBox.Show(this,
                    "Установка выполняется. Закройте установщик после её завершения.",
                    "HONEST AppRouter", MessageBoxButton.OK, MessageBoxImage.Information);
                e.Cancel = true;
            }
        };
    }

    // ------------------------------------------------ инфраструктура

    private void LoadLogo()
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri("pack://application:,,,/honest-logo-full.png", UriKind.Absolute);
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            image.Freeze();
            Logo.Source = image;
        }
        catch
        {
            // логотип не критичен для установки
        }
    }

    private void EnableDarkTitleBar()
    {
        try
        {
            var handle = new WindowInteropHelper(this).Handle;
            var enabled = 1;
            DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int));
            DwmSetWindowAttribute(handle, 19, ref enabled, sizeof(int));
        }
        catch
        {
            // тёмный заголовок не критичен
        }
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private void OnAnimationTick(object? sender, EventArgs e)
    {
        var now = _clock.Elapsed;
        var delta = Math.Min(0.2, (now - _lastFrame).TotalSeconds);
        _lastFrame = now;

        Scene.Caption = CaptionForStage(_lastStage);
        Scene.Tick(delta, _reduceMotion);
        Progress.Tick(delta);
    }

    private static string CaptionForStage(string stage) => stage switch
    {
        "prepare" => "PREPARING ENVIRONMENT",
        "prepare-files" => "PREPARING FILES",
        "extract" => "EXTRACTING PAYLOAD",
        "xray" => "XRAY-CORE INSTALLED",
        "proxybridge" => "NETWORK ENGINE READY",
        "windivert" => "DRIVER CONTEXT PREPARED",
        "verify" => "VALIDATING COMPONENTS",
        "done" => "INSTALLATION COMPLETE",
        _ => "SECURE CHANNEL"
    };

    private static void FadeIn(UIElement element)
    {
        element.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        });
    }

    private void ShowPage(int page)
    {
        _page = page;

        PageHost.Content = BuildPage(page);
        FadeIn(PageHost);

        NavBack.Visibility = page is PageWelcome ? Visibility.Collapsed : Visibility.Visible;
        NavNext.Visibility = page is PageInstall or PageFinish ? Visibility.Visible : Visibility.Visible;
        NavCancel.Visibility = page == PageFinish ? Visibility.Collapsed : Visibility.Visible;

        NavBack.IsEnabled = page is >= PageLicense and <= PageConfirm && !_installing;

        NavNext.Content = page switch
        {
            PageConfirm => "Установить",
            PageInstall => "Установка…",
            PageFinish => "Завершить",
            _ => "Далее"
        };

        NavNext.IsEnabled = page switch
        {
            PageInstall => false,
            PageLicense => _licenseAccepted,
            _ => true
        };

        var showProgress = page is PageInstall or PageError;
        ProgressPanel.Visibility = showProgress ? Visibility.Visible : Visibility.Collapsed;
        HudPanel.Visibility = showProgress ? Visibility.Visible : Visibility.Collapsed;

        if (page == PageFinish)
        {
            Scene.Stage = "done";
            _lastStage = "done";
            Progress.Value = 100;
        }

        FooterStatus.Text = page switch
        {
            PageWelcome => "HONEST // READY",
            PageInstall => "HONEST // INSTALLING",
            PageFinish => "HONEST // COMPLETE",
            PageError => "HONEST // FAILED",
            _ => "HONEST // SETUP"
        };
    }

    // ------------------------------------------------ страницы

    private UIElement BuildPage(int page) => page switch
    {
        PageWelcome => BuildWelcome(),
        PageLicense => BuildLicense(),
        PageDirectory => BuildDirectory(),
        PageComponents => BuildComponents(),
        PageTasks => BuildTasks(),
        PageConfirm => BuildConfirm(),
        PageInstall => BuildInstall(),
        PageFinish => BuildFinish(),
        PageError => BuildError(),
        _ => BuildWelcome()
    };

    private static TextBlock Title(string text) => new()
    {
        Text = text,
        Style = (Style)Application.Current.Resources["S.Title"]
    };

    private static TextBlock Subtitle(string text) => new()
    {
        Text = text,
        Style = (Style)Application.Current.Resources["S.Subtitle"]
    };

    private static TextBlock Body(string text) => new()
    {
        Text = text,
        Style = (Style)Application.Current.Resources["S.Body"],
        Margin = new Thickness(0, 10, 0, 0)
    };

    private static Border Card(string icon, string title, string subtitle)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = icon,
            FontSize = 18,
            Foreground = (Brush)Application.Current.Resources["B.NeonCyan"]
        });
        stack.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)Application.Current.Resources["B.Text"],
            Margin = new Thickness(0, 6, 0, 0)
        });
        stack.Children.Add(new TextBlock
        {
            Text = subtitle,
            FontSize = 10.5,
            Foreground = (Brush)Application.Current.Resources["B.TextDim"],
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 0)
        });

        return new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x66, 0x25, 0x23, 0x43)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0x51, 0x41, 0x9A)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 10, 10),
            Width = 196,
            Child = stack
        };
    }

    private UIElement BuildWelcome()
    {
        var root = new StackPanel();
        root.Children.Add(Title("Добро пожаловать в HONEST AppRouter"));
        root.Children.Add(Subtitle("Intelligent Application Routing"));
        root.Children.Add(Body("HONEST AppRouter — управление несколькими VPN-подключениями, локальными прокси и индивидуальной маршрутизацией приложений."));

        var cards = new WrapPanel { Margin = new Thickness(0, 16, 0, 0) };
        cards.Children.Add(Card("◆", "Multi-VPN", "Профили VLESS, локальные SOCKS5 и HTTP"));
        cards.Children.Add(Card("⌁", "Application Routing", "Маршрут для отдельного приложения"));
        cards.Children.Add(Card("⇄", "SOCKS5 / HTTP", "Локальные прокси на 127.0.0.1"));
        cards.Children.Add(Card("◈", "Xray Network Engine", "Xray-core 26.11.9 в комплекте"));
        root.Children.Add(cards);

        root.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x55, 0x15, 0x15, 0x2D)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0x51, 0x41, 0x9A)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(0, 6, 0, 0),
            Child = new TextBlock
            {
                Text = "Установка в Program Files потребует подтверждения UAC. " +
                       "Профили и настройки хранятся отдельно и при обновлении не перезаписываются.",
                Style = (Style)Application.Current.Resources["S.Body"],
                Margin = new Thickness(0)
            }
        });

        return root;
    }

    private UIElement BuildLicense()
    {
        var root = new StackPanel();
        root.Children.Add(Title("Лицензионное соглашение"));
        root.Children.Add(Subtitle("Пожалуйста, прочитайте условия"));

        var text = new TextBox
        {
            Text = LoadEula(),
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Height = 260,
            Margin = new Thickness(0, 12, 0, 10),
            Background = new SolidColorBrush(Color.FromArgb(0xAA, 0x15, 0x15, 0x2D)),
            Foreground = (Brush)Application.Current.Resources["B.Lavender"],
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0x51, 0x41, 0x9A)),
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 10.5,
            Padding = new Thickness(10)
        };

        root.Children.Add(text);

        var check = new CheckBox
        {
            Content = "Я принимаю условия лицензионного соглашения",
            Style = (Style)Application.Current.Resources["S.Check"],
            IsChecked = _licenseAccepted
        };

        check.Checked += (_, _) => { _licenseAccepted = true; NavNext.IsEnabled = true; };
        check.Unchecked += (_, _) => { _licenseAccepted = false; NavNext.IsEnabled = false; };

        root.Children.Add(check);
        return root;
    }

    private static string LoadEula()
    {
        try
        {
            using var stream = typeof(MainWindow).Assembly.GetManifestResourceStream("EULA.txt");

            if (stream != null)
            {
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            }
        }
        catch
        {
            // игнорируем
        }

        return "Текст лицензионного соглашения доступен в файле EULA.txt рядом с установщиком.";
    }

    private UIElement BuildDirectory()
    {
        var root = new StackPanel();
        root.Children.Add(Title("Каталог установки"));
        root.Children.Add(Subtitle("Куда установить HONEST AppRouter"));

        var row = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var box = new TextBox
        {
            Text = _installDir,
            Style = (Style)Application.Current.Resources["S.Input"],
            Margin = new Thickness(0, 0, 10, 0)
        };

        box.TextChanged += (_, _) => _installDir = box.Text;

        var browse = new Button
        {
            Content = "Обзор…",
            Style = (Style)Application.Current.Resources["S.GhostButton"],
            MinWidth = 96
        };

        browse.Click += (_, _) =>
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog
            {
                Title = "Выберите каталог установки",
                InitialDirectory = Directory.Exists(_installDir) ? _installDir : Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
            };

            if (dialog.ShowDialog(this) == true)
            {
                box.Text = dialog.FolderName;
            }
        };

        Grid.SetColumn(box, 0);
        Grid.SetColumn(browse, 1);
        row.Children.Add(box);
        row.Children.Add(browse);
        root.Children.Add(row);

        root.Children.Add(Body("По умолчанию: C:\\Program Files\\HONEST\\AppRouter.\nПользовательские данные (профили, подписки, настройки) хранятся в %APPDATA%\\HONEST\\AppRouter и не зависят от каталога установки."));

        if (_testMode)
        {
            root.Children.Add(new TextBlock
            {
                Text = "ТЕСТОВЫЙ РЕЖИМ: установка без UAC в каталог %TEMP%, системные файлы не затрагиваются.",
                Foreground = (Brush)Application.Current.Resources["B.Gold"],
                FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                FontSize = 10.5,
                Margin = new Thickness(0, 12, 0, 0),
                TextWrapping = TextWrapping.Wrap
            });
        }

        return root;
    }

    private UIElement BuildComponents()
    {
        var root = new StackPanel();
        root.Children.Add(Title("Компоненты"));
        root.Children.Add(Subtitle("Что будет установлено"));

        var main = new CheckBox
        {
            Content = "HONEST AppRouter — интерфейс, ядро, Xray-core 26.11.9",
            IsChecked = true,
            IsEnabled = false,
            Style = (Style)Application.Current.Resources["S.Check"]
        };

        var bridge = new CheckBox
        {
            Content = "ProxyBridge + WinDivert — движок маршрутизации приложений (1 МБ)",
            IsChecked = _componentProxyBridge,
            Style = (Style)Application.Current.Resources["S.Check"]
        };

        bridge.Checked += (_, _) => _componentProxyBridge = true;
        bridge.Unchecked += (_, _) => _componentProxyBridge = false;

        root.Children.Add(main);
        root.Children.Add(bridge);

        root.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x55, 0x15, 0x15, 0x2D)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0x51, 0x41, 0x9A)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 16, 0, 0),
            Child = new TextBlock
            {
                Text = "ProxyBridge и WinDivert устанавливаются локальной копией в каталог приложения. " +
                       "Системные копии других программ не изменяются. Глобальный перехват трафика не включается.",
                Style = (Style)Application.Current.Resources["S.Body"],
                Margin = new Thickness(0)
            }
        });

        return root;
    }

    private UIElement BuildTasks()
    {
        var root = new StackPanel();
        root.Children.Add(Title("Дополнительно"));
        root.Children.Add(Subtitle("Ярлыки и параметры запуска"));

        CheckBox Make(string text, bool value, Action<bool> setter)
        {
            var check = new CheckBox
            {
                Content = text,
                IsChecked = value,
                Style = (Style)Application.Current.Resources["S.Check"]
            };

            check.Checked += (_, _) => setter(true);
            check.Unchecked += (_, _) => setter(false);
            return check;
        }

        root.Children.Add(Make("Создать ярлык на рабочем столе", _taskDesktop, v => _taskDesktop = v));
        root.Children.Add(Make("Создать ярлык в меню «Пуск»", _taskStartMenu, v => _taskStartMenu = v));
        root.Children.Add(Make("Запускать при входе в Windows (по умолчанию выключено)", _taskAutostart, v => _taskAutostart = v));
        root.Children.Add(Make("Уменьшить декоративную анимацию", _reduceMotion, v => _reduceMotion = v));

        root.Children.Add(new Border
        {
            Height = 1,
            Background = new SolidColorBrush(Color.FromArgb(0x33, 0xA8, 0x55, 0xF7)),
            Margin = new Thickness(0, 16, 0, 12)
        });

        root.Children.Add(Make("Запустить HONEST AppRouter после установки", _taskLaunchApp, v => _taskLaunchApp = v));

        return root;
    }

    private UIElement BuildConfirm()
    {
        var root = new StackPanel();
        root.Children.Add(Title("Готовы к установке"));
        root.Children.Add(Subtitle("Проверьте параметры"));

        var lines = new List<(string Key, string Value)>
        {
            ("Каталог", _installDir),
            ("Компоненты", _componentProxyBridge ? "AppRouter, Xray-core, ProxyBridge + WinDivert" : "AppRouter, Xray-core"),
            ("Ярлыки", BuildShortcutSummary()),
            ("Автозапуск", _taskAutostart ? "включён" : "выключен"),
            ("После установки", _taskLaunchApp ? "запустить приложение" : "не запускать")
        };

        var grid = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        for (var i = 0; i < lines.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var key = new TextBlock
            {
                Text = lines[i].Key,
                FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                FontSize = 10.5,
                Foreground = (Brush)Application.Current.Resources["B.TextDim"],
                Margin = new Thickness(0, 0, 0, 8)
            };

            var value = new TextBlock
            {
                Text = lines[i].Value,
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["B.Text"],
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            };

            Grid.SetRow(key, i);
            Grid.SetRow(value, i);
            Grid.SetColumn(value, 1);
            grid.Children.Add(key);
            grid.Children.Add(value);
        }

        root.Children.Add(grid);

        root.Children.Add(new TextBlock
        {
            Text = "Установщик не изменяет системный прокси, не включает глобальный перехват и не затрагивает другие VPN-клиенты.",
            Style = (Style)Application.Current.Resources["S.Body"],
            Foreground = (Brush)Application.Current.Resources["B.Success"],
            Margin = new Thickness(0, 10, 0, 0)
        });

        return root;
    }

    private string BuildShortcutSummary()
    {
        var parts = new List<string>();

        if (_taskDesktop)
        {
            parts.Add("рабочий стол");
        }

        if (_taskStartMenu)
        {
            parts.Add("меню «Пуск»");
        }

        return parts.Count == 0 ? "не создавать" : string.Join(", ", parts);
    }

    private UIElement BuildInstall()
    {
        var root = new StackPanel();
        root.Children.Add(Title("Установка HONEST AppRouter"));
        root.Children.Add(Subtitle("Сетевые компоненты и маршрутизация"));

        root.Children.Add(Body(
            "Распаковка приложения, Xray-core и сетевого движка. " +
            "Прогресс на панели ниже — фактический прогресс установщика, статусы появляются по мере реальных проверок."));

        return root;
    }

    private UIElement BuildFinish()
    {
        var root = new StackPanel();

        root.Children.Add(new TextBlock
        {
            Text = "INSTALLATION COMPLETE",
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 11,
            Foreground = (Brush)Application.Current.Resources["B.Success"],
            Margin = new Thickness(0, 0, 0, 4)
        });

        root.Children.Add(Title("HONEST AppRouter установлен"));
        root.Children.Add(Subtitle("Сетевые компоненты готовы к использованию"));

        // Крупная галочка с расходящимися кольцами
        var badge = new Grid { Width = 74, Height = 74, Margin = new Thickness(0, 14, 0, 4), HorizontalAlignment = HorizontalAlignment.Left };
        badge.Children.Add(new System.Windows.Shapes.Ellipse
        {
            Stroke = new SolidColorBrush(Color.FromArgb(0x66, 0x32, 0xD5, 0x83)),
            StrokeThickness = 1.2,
            Margin = new Thickness(-8)
        });
        badge.Children.Add(new System.Windows.Shapes.Ellipse
        {
            Stroke = new SolidColorBrush(Color.FromArgb(0x33, 0x32, 0xD5, 0x83)),
            StrokeThickness = 1,
            Margin = new Thickness(-18)
        });
        badge.Children.Add(new System.Windows.Shapes.Ellipse
        {
            Fill = new SolidColorBrush(Color.FromArgb(0x22, 0x32, 0xD5, 0x83)),
            Stroke = new SolidColorBrush(Color.FromArgb(0xAA, 0x32, 0xD5, 0x83)),
            StrokeThickness = 1.6
        });
        badge.Children.Add(new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M 18,38 L 31,51 L 57,22"),
            Stroke = (Brush)Application.Current.Resources["B.Success"],
            StrokeThickness = 4,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        });
        root.Children.Add(badge);

        var panel = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };

        void Line(string label, string detail, string state)
        {
            var (icon, colorKey) = state switch
            {
                "ok" => ("\u2713", "B.Success"),        // ✓
                "warn" => ("!", "B.Gold"),
                "fail" => ("\u2715", "B.Error"),        // ✕
                _ => ("\u25CB", "B.TextDim")            // ○
            };

            var row = new Grid { Margin = new Thickness(0, 4, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var iconBlock = new TextBlock
            {
                Text = icon,
                FontSize = 14,
                FontWeight = FontWeights.Bold,
                Foreground = (Brush)Application.Current.Resources[colorKey]
            };

            var textBlock = new TextBlock
            {
                Text = label,
                FontSize = 13.5,
                Foreground = (Brush)Application.Current.Resources["B.Text"]
            };

            var detailBlock = new TextBlock
            {
                Text = detail,
                FontSize = 11.5,
                Foreground = (Brush)Application.Current.Resources["B.TextDim"],
                Margin = new Thickness(0, 1, 0, 0)
            };

            var stack = new StackPanel();
            stack.Children.Add(textBlock);
            stack.Children.Add(detailBlock);

            Grid.SetColumn(textBlock, 1);
            Grid.SetColumn(stack, 1);
            row.Children.Add(iconBlock);
            row.Children.Add(stack);
            panel.Children.Add(row);
        }

        var appState = _checks.GetValueOrDefault("app", "fail");
        var xrayState = _checks.GetValueOrDefault("xray", "fail");
        var bridgeState = _checks.GetValueOrDefault("proxybridge", "skip");
        var divState = _checks.GetValueOrDefault("windivert", "skip");
        var profilesState = _checks.GetValueOrDefault("profiles", "none");

        Line("HONEST AppRouter", appState == "ok" ? "приложение установлено" : "файлы не найдены", appState);
        Line("Xray-core 26.11.9", xrayState == "ok" ? "сетевой движок установлен" : "отсутствует", xrayState);
        Line("ProxyBridge", bridgeState == "ok" ? "движок маршрутизации установлен" : "не выбран при установке",
            bridgeState == "ok" ? "warn" : "skip");
        Line("WinDivert", divState == "ok" ? "файлы драйвера установлены (загружается по требованию)" : "не выбран",
            divState == "ok" ? "warn" : "skip");

        if (profilesState == "kept")
        {
            Line("Пользовательские данные", "профили и настройки сохранены", "ok");
        }
        else
        {
            Line("VPN-профили", "ещё не добавлены — это нормально для чистой установки", "skip");
        }

        root.Children.Add(panel);

        root.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x55, 0x15, 0x15, 0x2D)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0x51, 0x41, 0x9A)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(0, 14, 0, 0),
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock
                    {
                        Text = "Следующий шаг",
                        FontSize = 12,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = (Brush)Application.Current.Resources["B.NeonCyan"]
                    },
                    new TextBlock
                    {
                        Text = "Добавьте VLESS-профиль или подписку и настройте маршрутизацию приложений.",
                        Style = (Style)Application.Current.Resources["S.Body"],
                        Margin = new Thickness(0, 4, 0, 0)
                    }
                }
            }
        });

        var launch = new CheckBox
        {
            Content = "Запустить HONEST AppRouter",
            IsChecked = _taskLaunchApp,
            Style = (Style)Application.Current.Resources["S.Check"],
            Margin = new Thickness(0, 14, 0, 0)
        };

        launch.Checked += (_, _) => _taskLaunchApp = true;
        launch.Unchecked += (_, _) => _taskLaunchApp = false;
        root.Children.Add(launch);

        var openLog = new Button
        {
            Content = "Открыть журнал установки",
            Style = (Style)Application.Current.Resources["S.GhostButton"],
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 12, 0, 0),
            MinWidth = 220
        };

        openLog.Click += (_, _) => OpenLog();
        root.Children.Add(openLog);

        return root;
    }

    private static string ValueOr(Dictionary<string, string> map, string key, string fallback)
        => map.TryGetValue(key, out var value) ? (value == "ok" ? "установлен" : value) : fallback;

    private UIElement BuildError()
    {
        var root = new StackPanel();
        root.Children.Add(new TextBlock
        {
            Text = "INSTALLATION FAILED",
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 11,
            Foreground = (Brush)Application.Current.Resources["B.Error"],
            Margin = new Thickness(0, 0, 0, 6)
        });

        root.Children.Add(Title("Установка не завершена"));
        root.Children.Add(Body("Ядро установки вернуло ошибку. Ниже — код возврата и путь к журналу. " +
                               "Пользовательские профили и настройки не изменялись."));

        root.Children.Add(new TextBlock
        {
            Text = _errorText,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 11,
            Foreground = (Brush)Application.Current.Resources["B.Text"],
            Margin = new Thickness(0, 12, 0, 0),
            TextWrapping = TextWrapping.Wrap
        });

        var openLog = new Button
        {
            Content = "Открыть журнал установки",
            Style = (Style)Application.Current.Resources["S.GhostButton"],
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 16, 0, 0),
            MinWidth = 200
        };

        openLog.Click += (_, _) => OpenLog();
        root.Children.Add(openLog);

        return root;
    }

    private string _errorText = string.Empty;

    private string? _captureDir;
    private FrameworkElement? _renderRoot;
    private int _captureNextPercent;
    private int _captureIndex;

    internal static void LogInstallError(string source, Exception? ex)
    {
        try
        {
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "har-cyber-install.log"),
                $"[{DateTime.Now:HH:mm:ss}] {source}: {ex}\r\n");
        }
        catch
        {
            // журнал недоступен
        }
    }

    /// <summary>Режим --capture: рендерит страницы мастера и этапы установки в PNG (без доступа к экрану).</summary>
    internal async System.Threading.Tasks.Task RunCaptureAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        _captureDir = directory;

        await System.Threading.Tasks.Task.Delay(900);

        var pages = new (int Index, string Name)[]
        {
            (PageWelcome, "01-welcome"),
            (PageLicense, "02-license"),
            (PageDirectory, "03-directory"),
            (PageComponents, "04-components"),
            (PageTasks, "05-tasks"),
            (PageConfirm, "06-confirm")
        };

        foreach (var (index, name) in pages)
        {
            ShowPage(index);
            await System.Threading.Tasks.Task.Delay(450);
            SaveSnapshot(name);
        }

        _licenseAccepted = true;
        ShowPage(PageConfirm);
        await System.Threading.Tasks.Task.Delay(200);

        _captureNextPercent = 0;
        LogInstallError("capture-start", null);
        await StartInstallAsync();
        LogInstallError("capture-end page=" + _page, null);
    }

    private void SaveSnapshot(string name)
    {
        if (_captureDir == null)
        {
            return;
        }

        try
        {
            var root = _renderRoot ?? (FrameworkElement)Content;
            root.Measure(new Size(980, 640));
            root.Arrange(new Rect(0, 0, 980, 640));
            root.UpdateLayout();
            var dpi = VisualTreeHelper.GetDpi(this);
            File.AppendAllText(Path.Combine(_captureDir, "capture.log"),
                $"{name}: root={root.ActualWidth:F0}x{root.ActualHeight:F0} dpi={dpi.DpiScaleX:F2}\r\n");
            var width = (int)Math.Ceiling(root.ActualWidth * dpi.DpiScaleX);
            var height = (int)Math.Ceiling(root.ActualHeight * dpi.DpiScaleY);

            if (width <= 0 || height <= 0)
            {
                return;
            }

            var bitmap = new RenderTargetBitmap(width, height, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
            bitmap.Render(root);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));

            var path = Path.Combine(_captureDir, name + ".png");

            using var stream = File.Create(path);
            encoder.Save(stream);
        }
        catch
        {
            // снимок не критичен для установки
        }
    }

    /// <summary>
    /// Безопасный режим предпросмотра: показывает страницу, ничего не устанавливает,
    /// не пишет в реестр и не запускает ядро. Демонстрационные данные помечены PREVIEW.
    /// </summary>
    internal void EnterPreview(int page)
    {
        switch (page)
        {
            case PageInstall:
                _previewDemo = true;
                Progress.IsIndeterminate = false;
                Progress.Value = 68;
                ProgressCaption.Text = "Установка сетевых компонентов…  (PREVIEW)";
                AddHud("PREVIEW: демонстрационный режим, установка не выполняется", "warn");
                AddHud("Приложение установлено", "ok");
                AddHud("Xray-core установлен", "ok");
                AddHud("Подготовка сетевых компонентов", "work");
                AddHud("Финальная проверка", "pending");
                Scene.Stage = "proxybridge";
                break;

            case PageFinish:
                _previewDemo = true;
                _checks["app"] = "ok";
                _checks["xray"] = "ok";
                _checks["proxybridge"] = "ok";
                _checks["windivert"] = "ok";
                _checks["profiles"] = "none";
                Progress.Value = 100;
                break;

            case PageError:
                _errorText = "PREVIEW: демонстрация страницы ошибки. Код возврата: 5 (демо).";
                break;
        }

        ShowPage(page);
        FooterStatus.Text = "HONEST // PREVIEW";
    }

    private bool _previewDemo;

    private void OpenLog()
    {
        try
        {
            if (File.Exists(_logPath))
            {
                Process.Start(new ProcessStartInfo("notepad.exe", _logPath) { UseShellExecute = true });
            }
        }
        catch
        {
            // журнал недоступен
        }
    }

    // ------------------------------------------------ навигация и установка

    private void OnBack(object sender, RoutedEventArgs e)
    {
        if (_installing || _page <= PageWelcome)
        {
            return;
        }

        ShowPage(_page - 1);
    }

    private async void OnNext(object sender, RoutedEventArgs e)
    {
        if (_page == PageFinish)
        {
            // Единственная точка запуска приложения: кнопка «Завершить» и установленная галочка.
            if (_taskLaunchApp && !_failed && Directory.Exists(_installDir))
            {
                LaunchApplication();
            }

            Close();
            return;
        }

        if (_page == PageConfirm)
        {
            await StartInstallAsync();
            return;
        }

        if (_page < PageConfirm)
        {
            ShowPage(_page + 1);
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        if (_installing)
        {
            // Принудительное завершение Inno в середине записи системных файлов небезопасно,
            // поэтому отмена недоступна до завершения текущего этапа.
            MessageBox.Show(this,
                "Отмена недоступна: установщик завершает текущий этап записи системных файлов." + Environment.NewLine + Environment.NewLine +
                "Дождитесь окончания установки — это займёт несколько секунд.",
                "HONEST AppRouter", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        Close();
    }

    internal async System.Threading.Tasks.Task StartInstallAsync()
    {
        if (_installing)
        {
            return;
        }

        _installing = true;
        _hud.Clear();
        _checks.Clear();
        _lastStage = "prepare";
        Scene.Stage = "prepare";
        Scene.Intensity = 0.45;
        Progress.Value = 0;
        Progress.IsIndeterminate = true;

        AddHud("Инициализация установщика", "work");

        ShowPage(PageInstall);
        NavCancel.IsEnabled = true;

        _logPath = Path.Combine(Path.GetTempPath(), "honest-approuter-install.log");
        _cancellation = new CancellationTokenSource();

        try
        {
            _runner = new SetupRunner();

            _runner.ProgressChanged += percent =>
            {
                Dispatcher.Invoke(() =>
                {
                    Progress.IsIndeterminate = false;
                    Progress.Value = percent;
                    Scene.Intensity = Math.Min(1.0, 0.45 + percent / 180.0);

                    if (_captureDir != null && percent >= _captureNextPercent)
                    {
                        _captureNextPercent = percent + 12;
                        _captureIndex++;
                        SaveSnapshot($"07-install-{_captureIndex:00}-{percent:00}pct");
                    }
                });
            };

            _runner.StageChanged += stage =>
            {
                Dispatcher.Invoke(() => OnStage(stage));
            };

            _runner.CheckReported += (name, state) =>
            {
                Dispatcher.Invoke(() => OnCheck(name, state));
            };

            var options = new SetupRunner.SetupOptions
            {
                InstallDirectory = _installDir,
                PrivilegesLowest = _testMode,
                LogPath = _logPath
            };

            if (!_componentProxyBridge)
            {
                options.Components.Remove("proxybridge");
            }

            if (_taskDesktop)
            {
                options.Tasks.Add("desktopicon");
            }

            if (_taskStartMenu)
            {
                options.Tasks.Add("startmenuicon");
            }

            if (_taskAutostart)
            {
                options.Tasks.Add("autostart");
            }

            var exitCode = await _runner.RunAsync(options, _cancellation.Token).ConfigureAwait(true);

            if (exitCode == 0)
            {
                OnStage("done");
                Progress.IsIndeterminate = false;
                Progress.Value = 100;
                _installing = false;
                LogInstallError("ipc-stats", new InvalidOperationException($"sharingRetries={_runner?.SharingRetries ?? 0}; checks={string.Join(";", _checks.Select(kv => kv.Key + "=" + kv.Value))}"));
                ShowPage(PageFinish);
                SaveSnapshot("08-finish");
            }
            else
            {
                _failed = true;
                LogInstallError("exit-code", new InvalidOperationException($"exit={exitCode} log={_logPath}"));
                _errorText = $"Код возврата: {exitCode}\nЖурнал: {_logPath}";
                AddHud($"Ошибка установки (код {exitCode})", "error");
                Scene.Caption = "INSTALLATION FAILED";
                _installing = false;
                ShowPage(PageError);
            }
        }
        catch (OperationCanceledException)
        {
            LogInstallError("cancelled", null);
            AddHud("Установка отменена пользователем", "warn");
            _errorText = "Установка отменена.\nЖурнал: " + _logPath;
            _installing = false;
            ShowPage(PageError);
        }
        catch (Exception ex)
        {
            LogInstallError("exception", ex);
            _failed = true;
            _errorText = ex.Message + "\nЖурнал: " + _logPath;
            AddHud("Исключение: " + ex.Message, "error");
            _installing = false;
            ShowPage(PageError);
        }
        finally
        {
            _runner?.Cleanup();
            _runner = null;
            _cancellation?.Dispose();
            _cancellation = null;
            NavCancel.IsEnabled = true;
        }
    }

    private void LaunchApplication()
    {
        try
        {
            var exe = Path.Combine(_installDir, "Honest.AppRouter.exe");

            if (File.Exists(exe))
            {
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
            }
        }
        catch
        {
            // запуск не критичен для установки
        }
    }

    private void OnStage(string stage)
    {
        _lastStage = stage;
        Scene.Stage = stage;

        switch (stage)
        {
            case "prepare-files":
                ProgressCaption.Text = "Подготовка файлов…";
                AddHud("Подготовка файлов", "work");
                break;

            case "extract":
                ProgressCaption.Text = "Распаковка файлов…";
                AddHud("Распаковка файлов", "work");
                break;

            case "verify":
                ProgressCaption.Text = "Проверка компонентов…";
                AddHud("Распаковка файлов завершена", "ok");
                AddHud("Проверка компонентов", "work");
                break;

            case "done":
                ProgressCaption.Text = "Установка завершена";
                AddHud("Проверка завершена", "ok");
                break;
        }
    }

    private void OnCheck(string name, string state)
    {
        _checks[name] = state;

        var (text, kind) = (name, state) switch
        {
            ("app", "ok") => ("Приложение установлено", "ok"),
            ("app", _) => ("Приложение: файлы не найдены", "error"),
            ("xray", "ok") => ("Xray-core установлен", "ok"),
            ("xray", _) => ("Xray-core: файлы не найдены", "error"),
            ("proxybridge", "ok") => ("ProxyBridge обнаружен", "ok"),
            ("proxybridge", _) => ("ProxyBridge не выбран", "skip"),
            ("windivert", "ok") => ("WinDivert подготовлен (драйвер загружается по требованию)", "ok"),
            ("windivert", _) => ("WinDivert: неполный комплект", "warn"),
            ("profiles", "kept") => ("Профили пользователя сохранены", "ok"),
            ("profiles", _) => ("Профили отсутствуют (норма для чистой установки)", "skip"),
            _ => (string.Empty, "skip")
        };

        if (text.Length > 0)
        {
            AddHud(text, kind);
        }

        // Сцена меняет акцент по фактически подтверждённым компонентам.
        Scene.Stage = name switch
        {
            "xray" => "proxybridge",
            "proxybridge" => "windivert",
            "windivert" or "profiles" => "verify",
            _ => Scene.Stage
        };
    }

    private void AddHud(string text, string state)
    {
        var brushKey = state switch
        {
            "ok" => "B.Success",
            "work" => "B.NeonViolet",
            "warn" => "B.Gold",
            "error" => "B.Error",
            _ => "B.TextDim"
        };

        var prefix = state switch
        {
            "ok" => "[ OK ] ",
            "work" => "[ .. ] ",
            "warn" => "[ !! ] ",
            "error" => "[ ERR] ",
            _ => "[ -- ] "
        };

        _hud.Add(new HudLine(prefix + text, (Brush)Application.Current.Resources[brushKey]));
    }
}

using System.Drawing;
using System.Windows.Forms;
using Honest.AppRouter.Core.Models;
using Honest.AppRouter.UI.ViewModels;

namespace Honest.AppRouter.UI.Services;

/// <summary>
/// Иконка в системном трее с контекстным меню. Состояние иконки: серый — остановлено,
/// фиолетовый — готово, голубой — активно, оранжевый — частичная ошибка, красный — ошибка.
/// Иконки загружаются один раз: обновление значка не должно ронять UI-поток.
/// </summary>
public sealed class TrayService : IDisposable
{
    private static readonly string[] States = { "stopped", "ready", "active", "warning", "error" };

    private readonly NotifyIcon _notifyIcon;
    private readonly MainViewModel _vm;
    private readonly Dictionary<string, Icon> _icons = new(StringComparer.OrdinalIgnoreCase);
    private readonly ToolStripMenuItem? _routingItem;
    private string _lastState = string.Empty;
    private bool _disposed;

    public TrayService(MainViewModel vm, Action showWindow, Action exit)
    {
        _vm = vm;

        LoadIcons();

        var menu = new ContextMenuStrip
        {
            BackColor = Color.FromArgb(38, 33, 70),
            ForeColor = Color.FromArgb(240, 238, 249),
            Renderer = new ToolStripProfessionalRenderer(new DarkColorTable())
        };

        var openItem = new ToolStripMenuItem("Открыть HONEST AppRouter", null, (_, _) => showWindow());
        _routingItem = new ToolStripMenuItem("Запустить маршрутизацию", null, (_, _) => _vm.ToggleRoutingCommand.Execute(null));

        var profilesItem = new ToolStripMenuItem("VPN-профили", null, (_, _) => { showWindow(); _vm.NavigateTo("profiles"); });
        var proxiesItem = new ToolStripMenuItem("Активные прокси", null, (_, _) => { showWindow(); _vm.NavigateTo("proxies"); });
        var testItem = new ToolStripMenuItem("Проверить подключения", null, (_, _) => { showWindow(); _vm.NavigateTo("diagnostics"); });
        var logsItem = new ToolStripMenuItem("Открыть журналы", null, (_, _) => { showWindow(); _vm.NavigateTo("logs"); });
        var exitItem = new ToolStripMenuItem("Выход", null, (_, _) => exit());

        menu.Items.AddRange(new ToolStripItem[]
        {
            openItem,
            new ToolStripSeparator(),
            _routingItem,
            profilesItem,
            proxiesItem,
            testItem,
            logsItem,
            new ToolStripSeparator(),
            exitItem
        });

        _notifyIcon = new NotifyIcon
        {
            Text = "HONEST AppRouter",
            ContextMenuStrip = menu,
            Icon = IconFor("stopped")
        };

        _notifyIcon.DoubleClick += (_, _) => showWindow();
        _notifyIcon.Visible = true;
    }

    private void LoadIcons()
    {
        foreach (var state in States)
        {
            try
            {
                var resource = System.Windows.Application.GetResourceStream(
                    new Uri($"pack://application:,,,/Assets/tray-{state}.ico"));

                if (resource == null)
                {
                    continue;
                }

                using var stream = resource.Stream;
                // Фиксированный размер кадра: не полагаемся на выбор кадра по умолчанию.
                _icons[state] = new Icon(stream, new Size(32, 32));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"tray icon '{state}': {ex.Message}");
            }
        }
    }

    private Icon IconFor(string state) =>
        _icons.TryGetValue(state, out var icon)
            ? icon
            : _icons.TryGetValue("stopped", out var fallback) ? fallback : SystemIcons.Application;

    private string ResolveState()
    {
        if (_vm.Core.RoutingActive)
        {
            return "active";
        }

        if (_vm.Core.XrayState == ComponentState.Error || _vm.Core.BridgeState == ComponentState.Error)
        {
            return "error";
        }

        if (_vm.Core.XrayState == ComponentState.Running)
        {
            return "ready";
        }

        return _vm.Core.BridgeState == ComponentState.Unsupported ? "warning" : "stopped";
    }

    /// <summary>Обновляет значок и подсказку. Никогда не выбрасывает исключений наружу.</summary>
    public void Refresh()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            var state = ResolveState();

            if (state != _lastState)
            {
                _lastState = state;
                _notifyIcon.Icon = IconFor(state);
            }

            _notifyIcon.Text = state switch
            {
                "active" => "HONEST AppRouter — маршрутизация активна",
                "ready" => "HONEST AppRouter — ядро готово",
                "error" => "HONEST AppRouter — ошибка",
                "warning" => "HONEST AppRouter — ProxyBridge не установлен",
                _ => "HONEST AppRouter — остановлено"
            };

            if (_routingItem != null)
            {
                _routingItem.Text = _vm.Core.RoutingActive
                    ? "Остановить маршрутизацию"
                    : "Запустить маршрутизацию";
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"tray refresh: {ex}");
        }
    }

    public void ShowBalloon(string title, string text)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _notifyIcon.ShowBalloonTip(4000, title, text, ToolTipIcon.Info);
        }
        catch
        {
            // уведомления могут быть отключены системой
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
        }
        catch
        {
            // значок мог быть уже удалён системой
        }

        foreach (var icon in _icons.Values)
        {
            try
            {
                icon.Dispose();
            }
            catch
            {
                // не критично
            }
        }

        _icons.Clear();
    }

    private sealed class DarkColorTable : ProfessionalColorTable
    {
        public override Color MenuItemSelected => Color.FromArgb(81, 65, 154);

        public override Color MenuItemSelectedGradientBegin => Color.FromArgb(81, 65, 154);

        public override Color MenuItemSelectedGradientEnd => Color.FromArgb(81, 65, 154);

        public override Color MenuItemBorder => Color.FromArgb(90, 82, 140);

        public override Color ToolStripDropDownBackground => Color.FromArgb(38, 33, 70);

        public override Color ImageMarginGradientBegin => Color.FromArgb(38, 33, 70);

        public override Color ImageMarginGradientMiddle => Color.FromArgb(38, 33, 70);

        public override Color ImageMarginGradientEnd => Color.FromArgb(38, 33, 70);

        public override Color SeparatorDark => Color.FromArgb(58, 53, 99);

        public override Color SeparatorLight => Color.FromArgb(58, 53, 99);
    }
}

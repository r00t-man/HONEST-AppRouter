using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Honest.AppRouter.UI.Services;
using Honest.AppRouter.UI.ViewModels;

namespace Honest.AppRouter.UI.Dialogs;

public partial class ProcessPickerDialog : Window
{
    private readonly List<RunningProcessInfo> _all = new();
    private readonly ObservableCollection<RunningProcessInfo> _view = new();

    public ProcessPickerDialog()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => WindowTheme.ApplyDarkTitleBar(this);

        FilterBox.Text = "Введите имя процесса для поиска";
        LoadProcesses();

        ProcessList.ItemsSource = _view;
        ApplyFilter(string.Empty);
    }

    public RunningProcessInfo? SelectedProcess => ProcessList.SelectedItem as RunningProcessInfo;

    private void LoadProcesses()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var process in Process.GetProcesses().OrderBy(p => p.ProcessName))
        {
            try
            {
                if (process.Id <= 4)
                {
                    continue;
                }

                var path = process.MainModule?.FileName;

                if (string.IsNullOrWhiteSpace(path) || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var key = path.ToLowerInvariant();
                if (!seen.Add(key))
                {
                    continue;
                }

                _all.Add(new RunningProcessInfo
                {
                    DisplayName = $"{process.ProcessName}.exe · PID {process.Id}",
                    ProcessName = $"{process.ProcessName}.exe",
                    Path = path
                });
            }
            catch
            {
                // системные процессы без доступа к модулям
            }
            finally
            {
                process.Dispose();
            }
        }
    }

    private void ApplyFilter(string filter)
    {
        _view.Clear();

        var filtered = string.IsNullOrWhiteSpace(filter)
            ? _all
            : _all.Where(p =>
                p.ProcessName.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                p.Path.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();

        foreach (var item in filtered.Take(400))
        {
            _view.Add(item);
        }
    }

    private void OnFilterChanged(object sender, TextChangedEventArgs e)
    {
        var text = FilterBox.Text;

        if (text.StartsWith("Введите имя", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        ApplyFilter(text);
    }

    private void OnDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (SelectedProcess != null)
        {
            DialogResult = true;
        }
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        if (SelectedProcess == null)
        {
            return;
        }

        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}

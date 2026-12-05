using System.Windows;
using Honest.AppRouter.UI.Services;

namespace Honest.AppRouter.UI.Dialogs;

public partial class ImportVlessDialog : Window
{
    public ImportVlessDialog()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => WindowTheme.ApplyDarkTitleBar(this);

        TryPasteFromClipboard();
    }

    public string LinksText => LinksBox.Text.Trim();

    public bool CreateProxies => CreateProxiesToggle.IsChecked == true;

    private void TryPasteFromClipboard()
    {
        try
        {
            if (Clipboard.ContainsText())
            {
                var text = Clipboard.GetText();

                if (text.Contains("vless://", StringComparison.OrdinalIgnoreCase))
                {
                    LinksBox.Text = text.Trim();
                }
            }
        }
        catch
        {
            // буфер обмена может быть занят другим процессом
        }
    }

    private void OnLinksChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        ImportButton.IsEnabled = LinksBox.Text.Contains("vless://", StringComparison.OrdinalIgnoreCase);
    }

    private void OnImport(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}

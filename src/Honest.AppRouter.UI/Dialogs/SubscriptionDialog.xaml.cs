using System.Windows;
using Honest.AppRouter.UI.Services;

namespace Honest.AppRouter.UI.Dialogs;

public partial class SubscriptionDialog : Window
{
    public SubscriptionDialog()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => WindowTheme.ApplyDarkTitleBar(this);
        Loaded += (_, _) =>
        {
            try
            {
                if (Clipboard.ContainsText())
                {
                    var text = Clipboard.GetText().Trim();
                    if (text.StartsWith("http", StringComparison.OrdinalIgnoreCase) && text.Length < 2048)
                    {
                        UrlBox.Text = text;
                    }
                }
            }
            catch
            {
                // буфер обмена недоступен
            }

            NameBox.Focus();
        };
    }

    public string SubscriptionName => string.IsNullOrWhiteSpace(NameBox.Text) ? "HONEST VPN" : NameBox.Text.Trim();

    public string SubscriptionUrl => UrlBox.Text.Trim();

    private void OnAdd(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(UrlBox.Text))
        {
            System.Windows.MessageBox.Show(this, "Укажите URL подписки.", "HONEST AppRouter",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}

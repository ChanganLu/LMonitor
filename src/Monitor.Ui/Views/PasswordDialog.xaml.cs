using System.Windows;

namespace LMonitor.Ui.Views;

public partial class PasswordDialog : Window
{
    public PasswordDialog(string prompt)
    {
        InitializeComponent();
        PromptText.Text = prompt;
        Loaded += (_, _) =>
        {
            UiLanguage.Apply(this);
            PasswordInput.Focus();
        };
    }

    public string Password => PasswordInput.Password;

    private void OnOk(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}

using System.Windows;
using System.Windows.Input;

namespace KerkenezMental.UI.Dialogs;

public partial class PassphraseDialog : Window
{
    public PassphraseDialog(string title, string message)
    {
        InitializeComponent();
        Title = title;
        TxtTitle.Text = title;
        TxtMessage.Text = message;
        Loaded += (_, _) => PwdBox.Focus();
    }

    public string EnteredPassphrase { get; private set; } = string.Empty;

    private void Confirm()
    {
        if (string.IsNullOrEmpty(PwdBox.Password))
            return;

        EnteredPassphrase = PwdBox.Password;
        PwdBox.Clear();
        DialogResult = true;
    }

    private void BtnOk_Click(object sender, RoutedEventArgs e) => Confirm();

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        PwdBox.Clear();
        DialogResult = false;
    }

    private void PwdBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            Confirm();
        }
        else if (e.Key == Key.Escape)
        {
            PwdBox.Clear();
            DialogResult = false;
        }
    }
}

using System.Windows;

namespace RogBrightness;

public partial class ConfirmDialog : Window
{
    public ConfirmDialog(string title, string message, string yesText = "Evet", string noText = "Vazgeç", bool showNo = true)
    {
        InitializeComponent();
        TxtTitle.Text = title;
        TxtMessage.Text = message;
        BtnYes.Content = yesText;
        BtnNo.Content = noText;
        BtnNo.Visibility = showNo ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BtnYes_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void BtnNo_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    public static bool Ask(Window owner, string title, string message, string yesText = "Evet", string noText = "Vazgeç")
    {
        var dlg = new ConfirmDialog(title, message, yesText, noText, showNo: true) { Owner = owner };
        return dlg.ShowDialog() == true;
    }

    public static void Info(Window owner, string title, string message, string okText = "Tamam")
    {
        var dlg = new ConfirmDialog(title, message, okText, "", showNo: false) { Owner = owner };
        dlg.ShowDialog();
    }
}

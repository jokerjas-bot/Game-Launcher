using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GameLauncher.App.ViewModels;

namespace GameLauncher.App.Views;

public partial class SettingsView : UserControl
{
    public SettingsView() => InitializeComponent();

    private void OnSaveKey(object sender, RoutedEventArgs e) => SaveKey();

    private void OnKeyBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            SaveKey();
            e.Handled = true;
        }
    }

    /// <summary>Der Inhalt einer PasswordBox lässt sich absichtlich nicht binden und wird darum hier übergeben.</summary>
    private async void SaveKey()
    {
        if (await ((SettingsViewModel)DataContext).SaveKeyAsync(KeyBox.Password))
        {
            KeyBox.Clear();
        }
    }
}

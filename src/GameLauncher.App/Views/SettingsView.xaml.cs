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

/// <summary>
/// Für Umschalter mit mehreren Werten: Ein Knopf ist gewählt, wenn der Wert seinem Parameter entspricht,
/// z. B. "Minimize" oder "10". Ein Klick setzt den Wert auf den Parameter.
/// </summary>
public sealed class ChoiceConverter : System.Windows.Data.IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
        string.Equals(value?.ToString(), parameter as string, StringComparison.OrdinalIgnoreCase);

    public object? ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
    {
        if (value is not true || parameter is not string text)
        {
            return System.Windows.Data.Binding.DoNothing;
        }

        return targetType.IsEnum ? Enum.Parse(targetType, text) : System.Convert.ChangeType(text, targetType, System.Globalization.CultureInfo.InvariantCulture);
    }
}

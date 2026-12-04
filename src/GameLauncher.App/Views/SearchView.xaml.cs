using System.Windows.Controls;

namespace GameLauncher.App.Views;

/// <summary>Suchfeld. In der Kachelansicht steht es in der Kopfzeile, in der Listenansicht über den Spielen.</summary>
public partial class SearchView : UserControl
{
    public SearchView() => InitializeComponent();

    /// <summary>Setzt den Cursor ins Feld und markiert den alten Suchbegriff zum Überschreiben.</summary>
    public void Activate()
    {
        Input.Focus();
        Input.SelectAll();
    }
}

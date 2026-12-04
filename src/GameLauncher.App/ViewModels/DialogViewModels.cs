using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameLauncher.App.Imaging;
using GameLauncher.App.Services;
using GameLauncher.Core.Data;
using GameLauncher.Core.Services;

namespace GameLauncher.App.ViewModels;

/// <summary>Rückfrage vor einer Aktion.</summary>
public sealed partial class ConfirmViewModel(string title, string text, string confirmLabel, Func<Task> confirm) : ObservableObject
{
    public string Title { get; } = title;

    public string Text { get; } = text;

    public string ConfirmLabel { get; } = confirmLabel;

    [RelayCommand]
    private Task ConfirmAsync() => confirm();
}

/// <summary>Spiel von Hand hinzufügen oder bearbeiten.</summary>
public sealed partial class ManualGameViewModel(ManualGame game, bool isNew, IDesktop desktop, Func<ManualGame, Task> save) : ObservableObject
{
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private string _title = game.Title;

    [ObservableProperty]
    private string _executablePath = game.ExecutablePath;

    [ObservableProperty]
    private string _arguments = game.Arguments;

    public string Heading { get; } = isNew ? "Spiel hinzufügen" : "Spiel bearbeiten";

    public string SaveLabel { get; } = isNew ? "Hinzufügen" : "Speichern";

    private bool CanSave => !string.IsNullOrWhiteSpace(Title);

    /// <summary>Viele Spiele tragen ihren Namen in der EXE, sonst hilft der Dateiname.</summary>
    public static string GuessTitle(string executablePath)
    {
        var fallback = Path.GetFileNameWithoutExtension(executablePath);
        try
        {
            return FileVersionInfo.GetVersionInfo(executablePath).ProductName is { } name && !string.IsNullOrWhiteSpace(name)
                ? name.Trim()
                : fallback;
        }
        catch (FileNotFoundException)
        {
            return fallback;
        }
    }

    [RelayCommand]
    private void PickExecutable() => ExecutablePath = desktop.PickExecutable() ?? ExecutablePath;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private Task SaveAsync() => save(game with
    {
        Title = Title.Trim(),
        ExecutablePath = ExecutablePath,
        Arguments = Arguments.Trim(),
    });
}

public sealed record CoverChoice(GridCover Cover, ImageSource Preview);

/// <summary>Auswahl eines Covers aus den Treffern von SteamGridDB.</summary>
public sealed partial class CoverPickerViewModel(
    GameTileViewModel tile, SteamGridDbClient steamGridDb, CoverService covers, Func<string, Task> choose) : ObservableObject
{
    private const int MaxChoices = 24;

    [ObservableProperty]
    private string? _status = "Cover werden gesucht …";

    public string Heading { get; } = $"Cover für {tile.Title}";

    public ObservableCollection<CoverChoice> Choices { get; } = [];

    public async Task LoadAsync()
    {
        try
        {
            var found = (await steamGridDb.FindCoversAsync(tile.Game)).Take(MaxChoices).ToList();
            await Task.WhenAll(found.Select(AddChoiceAsync));
            Status = Choices.Count > 0 ? null : "SteamGridDB hat kein passendes Cover. Du kannst auch ein eigenes Bild wählen.";
        }
        catch (SteamGridDbException e)
        {
            Status = e.Message;
        }
    }

    private async Task AddChoiceAsync(GridCover cover)
    {
        if (await covers.DownloadPreviewAsync(cover) is { } data && await CoverLoader.LoadAsync(data) is { } preview)
        {
            Choices.Add(new CoverChoice(cover, preview.Image));
            Status = null;
        }
    }

    [RelayCommand]
    private async Task ChooseAsync(CoverChoice choice)
    {
        Status = "Cover wird geladen …";
        if (await covers.DownloadCustomAsync(tile.Game, choice.Cover) is { } fileName)
        {
            await choose(fileName);
        }
        else
        {
            Status = "Das Cover konnte nicht geladen werden. Versuch es mit einem anderen.";
        }
    }
}

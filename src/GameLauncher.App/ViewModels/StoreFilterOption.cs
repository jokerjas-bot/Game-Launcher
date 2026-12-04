namespace GameLauncher.App.ViewModels;

/// <param name="ProviderId">Null steht für alle Spiele ohne Einschränkung.</param>
public sealed record StoreFilterOption(string? ProviderId, string Name);

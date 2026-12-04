using System.Globalization;

namespace GameLauncher.App.ViewModels;

/// <summary>Texte zu Datum und Dauer, wie sie unter den Kacheln stehen.</summary>
public static class PlayedText
{
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    /// <summary>Beispiele: "Gestern · 3,5 Std.", "Vor 6 Tagen gespielt", "Noch nicht gespielt".</summary>
    public static string Summary(DateTimeOffset? lastPlayed, TimeSpan? playtime, DateTime now) => (lastPlayed, playtime) switch
    {
        (null, null) => "Noch nicht gespielt",
        (null, { } total) => $"{Duration(total)} gespielt",
        ({ } date, null) => $"{Date(date.LocalDateTime, now)} gespielt",
        ({ } date, { } total) => $"{Date(date.LocalDateTime, now)} · {Duration(total)}",
    };

    public static string Date(DateTime time, DateTime now) => (now.Date - time.Date).Days switch
    {
        <= 0 => "Heute",
        1 => "Gestern",
        < 7 and var days => $"Vor {days} Tagen",
        _ => time.ToString("dd.MM.yyyy", German),
    };

    public static string Duration(TimeSpan time) => time.TotalMinutes switch
    {
        < 1 => "unter 1 Min.",
        < 60 => $"{(int)time.TotalMinutes} Min.",
        < 6000 => $"{(Math.Floor(time.TotalHours * 10) / 10).ToString("0.#", German)} Std.",
        _ => $"{((int)time.TotalHours).ToString("N0", German)} Std.",
    };
}

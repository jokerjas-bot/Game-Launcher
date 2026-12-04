namespace GameLauncher.App.ViewModels;

internal static class RelativeDate
{
    public static string Format(DateTime time, DateTime now) => (now.Date - time.Date).Days switch
    {
        <= 0 => "Heute gespielt",
        1 => "Gestern gespielt",
        < 7 and var days => $"Vor {days} Tagen gespielt",
        _ => $"Gespielt am {time:dd.MM.yyyy}",
    };
}

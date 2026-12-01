namespace Shink.Shared;

public static class PersonalPlaylistLimits
{
    public const int MaximumPerAccount = 5;
    public static string LimitMessage => $"Jy kan tot {MaximumPerAccount} eie speellyste hê.";
}

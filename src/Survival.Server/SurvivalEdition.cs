namespace TarkovSurvival.Server;

public static class SurvivalEdition
{
    public const string Standard = "Tarkov Survival";
    public const string Soft = "Tarkov Survival (Soft)";

    public static bool Matches(string? edition) => edition == Standard || edition == Soft;
}

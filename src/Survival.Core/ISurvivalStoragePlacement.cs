namespace TarkovSurvival
{
    // Lets the construction UI request the native storage adapter without
    // linking the two client plugins to each other's assemblies.
    public interface ISurvivalStoragePlacement
    {
        bool RequestStoragePlacement(object actor);
    }
}

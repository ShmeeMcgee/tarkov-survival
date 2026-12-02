namespace TarkovSurvival
{
    // Lets the construction UI request the native storage adapter without
    // linking the two client plugins to each other's assemblies.
    public interface ISurvivalStoragePlacement
    {
        bool RequestStoragePlacement(object actor);
        // Why a storage box cannot be built where the actor is aiming right now (null = it can).
        string StoragePlacementProblem(object actor);
    }

    // Picking an empty storage box back up (build mode's Demolish). Kept apart from the placement interface so an
    // older world plugin without it is simply asked nothing.
    public interface ISurvivalStorageRemoval
    {
        // Null when the box the collider belongs to can be picked up now, otherwise why not ("Empty it first.").
        string StorageRemovalProblem(object actor, object collider);
        // Removes it from both saves and the world; returns the message to show.
        string RemoveStorage(object actor, object collider);
    }
}

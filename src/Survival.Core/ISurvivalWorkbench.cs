namespace TarkovSurvival
{
    public interface ISurvivalWorkbench
    {
        bool RequestWorkbenchPlacement(object actor);
        // Why a workbench cannot be built where the actor is aiming right now (null = it can).
        string WorkbenchPlacementProblem(object actor);
    }
}

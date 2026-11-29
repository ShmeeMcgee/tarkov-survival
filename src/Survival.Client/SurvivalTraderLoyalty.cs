using EFT;
using HarmonyLib;

namespace TarkovSurvival.Client
{
    internal static class SurvivalTraderLoyalty
    {
        private static readonly System.Reflection.FieldInfo Level = AccessTools.Field(typeof(GlobalConfiguration.TraderLoyaltyLevel), "MinProfileLevel");
        internal static void Attach(Harmony harmony)
        {
            harmony.Patch(AccessTools.DeclaredMethod(typeof(Profile.TraderInfo), "UpdateLevel"),
                prefix: new HarmonyMethod(typeof(SurvivalTraderLoyalty), nameof(BeforeUpdate)));
        }

        private static void BeforeUpdate(Profile.TraderInfo __instance)
        {
            // One immutable launcher account per local process. Keep the same
            // requirements for native calculations and their UI presentation.
            if (!SurvivalProfile.IsActive) return;
            var requirements = __instance.Settings?.LoyaltyLevels;
            if (requirements == null) return;
            for (int index = 0; index < requirements.Length; index++)
            {
                if (requirements[index].MinProfileLevel == 0) continue;
                object copy = requirements[index];
                Level.SetValue(copy, 0);
                requirements[index] = (GlobalConfiguration.TraderLoyaltyLevel)copy;
            }
        }
    }
}

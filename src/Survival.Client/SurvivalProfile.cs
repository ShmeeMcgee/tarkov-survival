using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace TarkovSurvival.Client
{
    internal static class SurvivalProfile
    {
        private const string TokenOption = "-token=";
        private const string BackendOption = "-config=";
        private const string Edition = "Tarkov Survival";
        internal const string SoftEdition = "Tarkov Survival (Soft)";
        private static string activeEdition;
        // Soft start: Standard kit, every skill at level 10, a starter cabin on the first Woods spawn.
        internal static bool IsSoft => IsActive && (string.Equals(activeEdition, SoftEdition, StringComparison.Ordinal) || QaSoftOverride);
        // QA only: a file next to the mod's configs makes the active character count as Soft for the starter cabin (the
        // disposable QA character is a normal Survival edition), so the cabin placement can be checked in the lab.
        internal static bool QaSoftOverride => ActiveProfile.Value != null && ActiveProfile.Value.StartsWith("6afe8131", StringComparison.Ordinal) &&
            File.Exists(Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "qa-soft-start.txt"));
        private static readonly Lazy<string> ActiveProfile = new Lazy<string>(() =>
            ReadActiveProfile(BepInEx.Paths.GameRootPath, Environment.GetCommandLineArgs()));

        public static bool Matches(string profileId) => profileId != null &&
            string.Equals(ActiveProfile.Value, profileId, StringComparison.OrdinalIgnoreCase);

        internal static bool IsActive => ActiveProfile.Value != null;
        internal static string ActiveId => ActiveProfile.Value;

        // The quest campaign's own switch (the server mod's quests-native/quest-campaign.json): QaOnly true keeps the
        // campaign's client hooks on the disposable SurvQa profile; false applies them to every Survival character.
        private static readonly Lazy<bool> CampaignForAll = new Lazy<bool>(() =>
        {
            try
            {
                var path = Path.Combine(BepInEx.Paths.GameRootPath, "SPT_Runtime", "user", "mods", "TarkovSurvival", "quests-native", "quest-campaign.json");
                var settings = JObject.Parse(File.ReadAllText(path));
                return settings["Enabled"]?.Value<bool>() != false && settings["QaOnly"]?.Value<bool>() == false;
            }
            catch { return false; }
        });

        internal static bool QuestCampaignApplies(EFT.Profile profile) => profile != null &&
            (CampaignForAll.Value || profile.Info?.Nickname?.StartsWith("SurvQa", StringComparison.OrdinalIgnoreCase) == true);

        internal static string ReadActiveProfile(string gameRoot, string[] arguments)
        {
            try
            {
                string id = ReadOption(arguments, TokenOption);
                string backend = ReadOption(arguments, BackendOption);
                if (id == null || id.Length != 24 || !id.All(Uri.IsHexDigit) || backend == null)
                    return null;
                var options = JObject.Parse(backend);
                if (!Uri.TryCreate((string)options["BackendUrl"], UriKind.Absolute, out Uri address) ||
                    !address.IsLoopback || address.Scheme != Uri.UriSchemeHttps)
                    return null;

                string profile = Path.Combine(gameRoot, "SPT_Runtime", "user", "profiles", id + ".json");
                using (var reader = new JsonTextReader(File.OpenText(profile)))
                    while (reader.Read())
                        if (reader.TokenType == JsonToken.String && reader.Path == "info.edition")
                        {
                            string edition = (string)reader.Value;
                            bool survival = string.Equals(edition, Edition, StringComparison.Ordinal) || string.Equals(edition, SoftEdition, StringComparison.Ordinal);
                            if (survival) activeEdition = edition;
                            return survival ? id : null;
                        }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (JsonException) { }
            return null;
        }

        private static string ReadOption(string[] arguments, string option) =>
            arguments.FirstOrDefault(argument => argument.StartsWith(option, StringComparison.OrdinalIgnoreCase))
                ?.Substring(option.Length);
    }
}

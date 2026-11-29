using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace TarkovSurvival
{
    // The Survival ending (Claude, Nov 24 2026; see STORY.md). Pure rules: what the character has done (a snapshot the
    // client fills from the base save, the native profile and the inventory) -> which story beats are unlocked and
    // whether the Lighthouse escape is open. Nothing here touches a save.
    public sealed class MilestoneSnapshot
    {
        public int Bedrolls;
        public int Foundations;
        public int Walls;
        public int Doors;
        public int TasksFinished;
        public IReadOnlyList<double> TraderStandings = Array.Empty<double>();
        public int RareItemsCarried;
        // The "Still Breathing" campaign (150 tasks): finished campaign tasks and the campaign's size. Total 0 = unknown.
        public int CampaignTasksFinished;
        public int CampaignTasksTotal;
    }

    public sealed class MilestoneRules
    {
        public int Foundations = 2;          // "a place to stand": a bedroll, two foundations, four walls and a door
        public int Walls = 4;
        public int Doors = 1;
        public int TasksForQuestline = 5;    // beat 4
        public double NodStanding = 0.10;    // beat 5: three traders at this standing
        public double NameStanding = 0.20;   // "a name": three traders at this standing
        public int NameTraders = 3;
        public int RareItems = 1;            // "something they want": a rare item carried to the boat
        public int NightStartHour = 21, NightEndHour = 5;
        public float EscapeRadius = 8f;
        public float EscapeHoldSeconds = 10f;
        public bool AllCampaignTasks = true; // user, Nov 25: every campaign task must be complete before the ending

        public static readonly string[] RareTemplates =
        {
            "5c0530ee86f774697952d952", // LEDX
            "57347ca924597744596b4e71", // graphics card
            "59faff1d86f7746c51718c9c", // physical bitcoin
            "5bc9bc53d4351e00367fbcee", // golden rooster
            "5c12620d86f7743f8b198b72", // Tetriz
            "59faf7ca86f7740dbe19f6c2", // Roler watch
        };
    }

    public sealed class StoryBeat
    {
        public string Id; public string Title; public string[] Lines;
    }

    public static class SurvivalMilestones
    {
        public static readonly StoryBeat[] Beats =
        {
            new StoryBeat { Id = "beat-bedroll", Title = "First bedroll", Lines = new[] { "Day one. A roof, of sorts.", "If Hollow is out there, she'd laugh at the knots." } },
            new StoryBeat { Id = "beat-walls", Title = "Walls", Lines = new[] { "Walls up. First night I slept more than an hour.", "Still no signal." } },
            new StoryBeat { Id = "beat-task", Title = "First job", Lines = new[] { "They pay in roubles and suspicion.", "Fine. Both spend." } },
            new StoryBeat { Id = "beat-questline", Title = "A rumour", Lines = new[] { "Somebody on the coast says they heard a medic", "asking about a man called Kestrel." } },
            new StoryBeat { Id = "beat-standing", Title = "Known faces", Lines = new[] { "People nod now. Nobody trusts anybody here,", "but they know my face." } },
            new StoryBeat { Id = "beat-rare", Title = "Something they want", Lines = new[] { "Found something Skier would look at like gold.", "Maybe it is. Maybe it buys a seat." } },
            new StoryBeat { Id = "beat-escape", Title = "The way out", Lines = new[] { "Boat. Pass. Timetable. Lighthouse, after dark.", "Don't die on the last night." } },
        };

        public static readonly string[] EndingLines =
        {
            "The boat runs without lights. Behind you, the Lighthouse beam turns over the water.",
            "Nobody asks your name at the other side. Nobody needs to.",
            "Hollow's last message was three words: \"Still holding. Come back.\"",
            "You made it out. That was never the whole job.",
        };

        public static bool PlaceToStand(MilestoneSnapshot s, MilestoneRules r) =>
            s.Bedrolls >= 1 && s.Foundations >= r.Foundations && s.Walls >= r.Walls && s.Doors >= r.Doors;
        public static int TradersAt(MilestoneSnapshot s, double standing) => s.TraderStandings.Count(value => value >= standing - 1e-9);
        public static bool Name(MilestoneSnapshot s, MilestoneRules r) => TradersAt(s, r.NameStanding) >= r.NameTraders;
        public static bool SomethingTheyWant(MilestoneSnapshot s, MilestoneRules r) => s.RareItemsCarried >= r.RareItems;
        public static bool CampaignDone(MilestoneSnapshot s, MilestoneRules r) =>
            !r.AllCampaignTasks || (s.CampaignTasksTotal > 0 && s.CampaignTasksFinished >= s.CampaignTasksTotal);
        public static bool EscapeOpen(MilestoneSnapshot s, MilestoneRules r) => CampaignDone(s, r) && PlaceToStand(s, r) && Name(s, r) && SomethingTheyWant(s, r);

        // Beats are unlocked by what has been done; the escape beat only when the escape is open.
        public static IEnumerable<string> UnlockedBeats(MilestoneSnapshot s, MilestoneRules r)
        {
            if (s.Bedrolls >= 1) yield return "beat-bedroll";
            if (s.Foundations >= 1 && s.Walls >= 1) yield return "beat-walls";
            if (s.TasksFinished >= 1) yield return "beat-task";
            if (s.TasksFinished >= r.TasksForQuestline) yield return "beat-questline";
            if (TradersAt(s, r.NodStanding) >= r.NameTraders) yield return "beat-standing";
            if (s.RareItemsCarried >= 1) yield return "beat-rare";
            if (EscapeOpen(s, r)) yield return "beat-escape";
        }

        // Checklist lines for the Story page: what the way out still needs.
        public static IEnumerable<string> Checklist(MilestoneSnapshot s, MilestoneRules r)
        {
            if (r.AllCampaignTasks)
                yield return Tick(CampaignDone(s, r)) + " Every task of the campaign: " + Math.Min(s.CampaignTasksFinished, Math.Max(s.CampaignTasksTotal, 0)) + "/" +
                             (s.CampaignTasksTotal > 0 ? s.CampaignTasksTotal.ToString(CultureInfo.InvariantCulture) : "?");
            yield return Tick(PlaceToStand(s, r)) + " A place to stand: bedroll " + Math.Min(s.Bedrolls, 1) + "/1, foundations " +
                         Math.Min(s.Foundations, r.Foundations) + "/" + r.Foundations + ", walls " + Math.Min(s.Walls, r.Walls) + "/" + r.Walls +
                         ", door " + Math.Min(s.Doors, r.Doors) + "/" + r.Doors;
            yield return Tick(Name(s, r)) + " A name: " + Math.Min(TradersAt(s, r.NameStanding), r.NameTraders) + "/" + r.NameTraders +
                         " traders at standing " + r.NameStanding.ToString("0.00", CultureInfo.InvariantCulture) + " or more";
            yield return Tick(SomethingTheyWant(s, r)) + " Something they want: carry a rare item (LEDX, graphics card, bitcoin, golden rooster, Tetriz or Roler)";
            yield return "Then: the Lighthouse, after dark (" + r.NightStartHour.ToString("00") + ":00-" + r.NightEndHour.ToString("00") +
                         ":00), at the boat by the water.";
        }

        private static string Tick(bool done) => done ? "[x]" : "[ ]";

        public static bool IsNight(int hour, MilestoneRules r) =>
            r.NightStartHour > r.NightEndHour ? hour >= r.NightStartHour || hour < r.NightEndHour : hour >= r.NightStartHour && hour < r.NightEndHour;

        // "3 days, 4 h" of in-game time from seconds spent in the world (Tarkov's clock runs 7x real time).
        public static string ZoneTime(double realSeconds)
        {
            var game = TimeSpan.FromSeconds(Math.Max(0, realSeconds) * 7);
            return (int)game.TotalDays + (game.TotalDays >= 1 && game.TotalDays < 2 ? " day, " : " days, ") + game.Hours + " h";
        }
    }
}

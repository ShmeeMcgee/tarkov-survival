using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.Quests;

namespace TarkovSurvival.Client
{
    internal static class NativeQuestAvailabilityClient
    {
        internal static void RequireCurrent(GameWorld world, Player actor, Func<bool> scope)
        {
            if (SynchronizationContext.Current?.GetType().FullName != "UnityEngine.UnitySynchronizationContext")
                throw new InvalidOperationException("Quest availability requires the Unity main thread.");
            if (!NativeQuestInventoryPrototype.AppliesTo(actor?.Profile))
                throw new InvalidOperationException("Quest availability requires a disposable Survival QA player.");
            if (world == null || actor == null || !Singleton<GameWorld>.Instantiated ||
                !ReferenceEquals(Singleton<GameWorld>.Instance, world) || !ReferenceEquals(world.MainPlayer, actor) ||
                actor.HealthController?.IsAlive != true || scope?.Invoke() != true)
                throw new InvalidOperationException("The field quest availability request is no longer current.");
        }

        internal static async Task<List<QuestTemplate>> Fetch(GameWorld world, Player actor, Func<bool> scope)
        {
            RequireCurrent(world, actor, scope);
            if (!TarkovApplication.Exist(out var app) || !(app.Session is IQuestSession session) || app.Session.Profile?.Id != actor.ProfileId)
                throw new InvalidOperationException("The native quest session is unavailable.");
            var templates = await session.RequestQuestsTemplates(true);
            RequireCurrent(world, actor, scope);
            if (templates == null || templates.Count > 4096 || templates.Any(template => template == null ||
                template.Id == null || template.Id.Length != 24 || template.Id.Any(character => !Uri.IsHexDigit(character))) ||
                templates.Select(template => template.Id).Distinct(StringComparer.Ordinal).Count() != templates.Count)
                throw new InvalidOperationException("The native quest template response is invalid.");
            return templates;
        }
    }
}

using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Mod;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Utils.Cloners;

namespace TarkovSurvival.Server;

public sealed record Metadata : IModMetadata
{
    public string ModGuid { get; init; } = "com.shmees.tarkovsurvival";
    public string Name { get; init; } = "Shmees-TarkovSurvival";
    public string Author { get; init; } = "Shmees";
    public SemanticVersioning.Version Version { get; init; } = new("0.9.1");
    public SemanticVersioning.Range SptVersion { get; init; } = new("4.1.6");
    public string License { get; init; } = "Custom - free to play, no redistribution (LICENSE.txt)";
    public List<string>? Contributors { get; init; }
    public bool HasPrepatcher { get; init; }
    public List<string>? Incompatibilities { get; init; }
    public Dictionary<string, SemanticVersioning.Range>? ModDependencies { get; init; }
    public string? Url { get; init; } = "https://shmees.dev/tarkov-survival.html";
}

[Injectable(TypePriority = OnLoadOrder.PostLoad + 1)]
public sealed class EmptyStartProfile(
    TemplateTable templates,
    LocaleTable locales,
    ICloner cloner,
    ISptLogger<EmptyStartProfile> logger) : IOnLoad
{
    private const string Edition = "Tarkov Survival";
    private const string DescriptionKey = "profile-tarkov-survival-description";
    internal const string WaistPouch = "5732ee6a24597719ae0c0281";
    private const string StarterPouchId = "6b0420000000000000005e41";
    // A Camper axe (Tarkov's small hatchet) in the melee slot, so a new character can chop wood straight away.
    internal const string CamperAxe = "5c012ffc0db834001d23f03f";
    private const string StarterHatchetId = "6b0420000000000000005e42";

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var template = cloner.Clone(templates.Profiles["SPT Zero to hero"]);
        if (template?.Bear?.Character?.Inventory is not { } bear ||
            template.Usec?.Character?.Inventory is not { } usec)
        {
            throw new InvalidOperationException("Could not load the 4.1.6 Zero to hero inventory templates.");
        }

        ClearGear(bear);
        ClearGear(usec);
        templates.Profiles.Add(Edition, template with { DescriptionLocaleKey = DescriptionKey });
        foreach (var menu in locales.Menu.Values)
            menu[DescriptionKey] = "A PMC with empty pockets, a hatchet, a Waist pouch that survives death, no other equipment and an empty stash.";

        logger.Success("Tarkov Survival registered an empty-start PMC edition for BEAR and USEC.");
        return Task.CompletedTask;
    }

    private static void ClearGear(BotBaseInventory inventory)
    {
        string equipment = inventory.Equipment?.ToString() ??
                           throw new InvalidOperationException("The PMC inventory has no equipment root.");
        var items = inventory.Items ?? throw new InvalidOperationException("The PMC inventory has no items.");
        var pockets = items.Single(item => item.ParentId == equipment && item.SlotId == "Pockets");
        var keep = new HashSet<string>(StringComparer.Ordinal) { equipment, pockets.Id.ToString() };
        foreach (var root in new[]
                 {
                     inventory.Stash, inventory.SortingTable, inventory.QuestRaidItems,
                     inventory.QuestStashItems, inventory.HideoutCustomizationStashId
                 })
        {
            if (root.HasValue)
                keep.Add(root.Value.ToString());
        }
        if (inventory.HideoutAreaStashes != null)
        {
            foreach (var root in inventory.HideoutAreaStashes.Values)
                keep.Add(root.ToString());
        }

        items.RemoveAll(item => !keep.Contains(item.Id.ToString()));
        // The one thing a Survival character keeps on death: a native 2x2 Waist pouch in the secure slot.
        items.Add(new Item
        {
            Id = new MongoId(StarterPouchId), Template = new MongoId(WaistPouch),
            ParentId = equipment, SlotId = "SecuredContainer"
        });
        items.Add(new Item
        {
            Id = new MongoId(StarterHatchetId), Template = new MongoId(CamperAxe),
            ParentId = equipment, SlotId = "Scabbard"
        });
        inventory.FastPanel?.Clear();
        inventory.FavoriteItems = [];
    }
}

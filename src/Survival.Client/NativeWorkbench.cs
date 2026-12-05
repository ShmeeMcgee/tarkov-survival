using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BepInEx.Configuration;
using BepInEx.Logging;
using Comfort.Common;
using Diz.LanguageExtensions;
using EFT;
using EFT.InputSystem;
using EFT.InventoryLogic;
using HarmonyLib;
using UnityEngine;

namespace TarkovSurvival.Client
{
    internal sealed class NativeWorkbench : IDisposable
    {
        private static NativeWorkbench active;
        internal static bool RequiresRecovery { get; private set; }
        private readonly ConfigEntry<bool> enabled;
        private readonly ConfigEntry<KeyCode> interact;
        private readonly NativeCheckpointProbe checkpoint;
        private readonly ManualLogSource log;
        private readonly Dictionary<GameObject, Building> bodies = new Dictionary<GameObject, Building>();
        private readonly HashSet<Slot> operationSlots = new HashSet<Slot>();
        private GameWorld world;
        private Player actor, requested;
        private float requestUntil;
        private Building bench;
        private Weapon weapon;
        private Slot selectedSlot;
        private Item[] candidates = Array.Empty<Item>();
        private InputTree inputTree;
        private WorkbenchInput input;
        private bool busy;
        private int generation;
        private Vector2 scroll;
        private string status;
        private float statusUntil;
        private GUIStyle textStyle, buttonStyle;
        private bool crafting;                       // Dec 3: the bench's Craft page (NativeCrafting)
        private float nextCraftCheck;
        private readonly Dictionary<NativeCrafting.Recipe, string> craftMissing = new Dictionary<NativeCrafting.Recipe, string>();
        internal bool IsCrafting => crafting;        // QA
        internal bool IsOpen => input != null;

        internal NativeWorkbench(ConfigFile config, NativeCheckpointProbe checkpoint, ManualLogSource log, Harmony harmony)
        {
            this.checkpoint=checkpoint; this.log=log;
            enabled=config.Bind("Workbench", "EnableBaseWorkbench", true,
                "Build a workbench at your base (Woods, Shoreline, Lighthouse) and change the attachments on guns you carry.");
            interact=NativeStorageProbe.OffNumpad(config.Bind("Controls", "InteractWithWorkbench", KeyCode.F9,
                "Aim at your placed workbench within three metres to modify a carried weapon."), KeyCode.KeypadMultiply);
            harmony.Patch(AccessTools.DeclaredMethod(typeof(Mod), nameof(Mod.CanBeMoved), new[]{typeof(IContainer)}),
                postfix:new HarmonyMethod(typeof(NativeWorkbench), nameof(AfterModCanBeMoved)));
            // ItemManipulator.MovePathCheck builds CannotModifyVitalInRaidError/NotRaidModdableError
            // directly for required slots, bypassing Mod.CanBeMoved. Scope its raid-only refusal the same way.
            harmony.Patch(AccessTools.DeclaredMethod(typeof(ItemManipulator), nameof(ItemManipulator.MovePathCheck),
                    new[]{typeof(Item),typeof(ItemAddress),typeof(ItemController)}),
                postfix:new HarmonyMethod(typeof(NativeWorkbench), nameof(AfterMovePathCheck)));
            active=this;
        }

        internal bool RequestPlacement(object value)
        {
            var player=value as Player;
            if(!enabled.Value || RequiresRecovery || IsOpen || requested!=null || player==null || player!=world?.MainPlayer ||
                player!=actor || !Rules.AllowsBuilding(world.LocationId) || !checkpoint.CanCaptureImportantChange(world,player)) return false;
            requested=player; requestUntil=Time.realtimeSinceStartup+3f; return true;
        }

        internal string PlacementProblem(object value)
        {
            var player=value as Player;
            if(player==null || world==null || player!=actor) return "The workbench is not available right now.";
            return NativeWorkbenchPlacement.TryPosition(world,player,out _)?null:NativeWorkbenchPlacement.LastFailure;
        }

        internal void Update()
        {
            var current=Singleton<GameWorld>.Instantiated?Singleton<GameWorld>.Instance:null;
            var player=current?.MainPlayer;
            bool live=enabled.Value && current!=null && player!=null && player.IsYourPlayer &&
                player.HealthController?.IsAlive==true && SurvivalProfile.Matches(player.ProfileId) &&
                Singleton<AbstractGame>.Instantiated && Singleton<AbstractGame>.Instance is LocalGame game && game.InRaid;
            if(!live || world!=current || actor!=player)
            {
                Close(); requested=null;
                foreach(var body in bodies.Keys) if(body!=null) UnityEngine.Object.Destroy(body);
                bodies.Clear(); world=null; actor=null;
                if(!live) return;
                world=current; actor=player;
                foreach(var saved in Store().LoadWorkbenches(world.LocationId))
                    bodies.Add(NativeWorkbenchPlacement.Create(saved.Position,true),saved);
            }
            // A bench picked up with the Demolish tool (building plugin) is gone from the scene: forget it here too.
            if(bodies.Count>0 && bodies.Keys.Any(body=>body==null))
            {
                if(IsOpen) Close();
                foreach(var gone in bodies.Keys.Where(body=>body==null).ToList()) bodies.Remove(gone);
            }
            if(IsOpen)
            {
                if(!CanUse(bench) || RequiresRecovery) { Close(); return; }
                if(!busy && Input.GetKeyDown(KeyCode.Escape)) Close();
                return;
            }
            if(requested!=null && (requested!=actor || Time.realtimeSinceStartup>requestUntil)) requested=null;
            if(requested!=null && Cursor.lockState==CursorLockMode.Locked)
            {
                requested=null; Craft(); return;
            }
            if(Cursor.lockState!=CursorLockMode.Locked || !Input.GetKeyDown(interact.Value) || RequiresRecovery) return;
            var camera=RaidAim.CameraFor(actor);
            if(camera!=null && RaidAim.TryHit(RaidAim.CenterRay(camera),actor,3f,out var hit))
            {
                var found=bodies.FirstOrDefault(pair=>hit.collider.gameObject==pair.Key || hit.collider.transform.IsChildOf(pair.Key.transform));
                if(found.Value!=null) Open(found.Value);
            }
        }

        private void Craft()
        {
            if(!Rules.AllowsBuilding(world.LocationId)) { Show(Rules.BuildingMapMessage); return; }
            if(!NativeWorkbenchPlacement.TryPosition(world,actor,out var point)) { Show(NativeWorkbenchPlacement.LastFailure ?? "The workbench can't go here."); log.LogInfo("Workbench refused: "+NativeWorkbenchPlacement.LastFailure+" ("+NativeWorkbenchPlacement.LastDetail+")"); return; }
            GameObject created=null;
            try
            {
                created=NativeWorkbenchPlacement.Create(point,false);
                var rules=Rules.Load(Path.Combine(BepInEx.Paths.ConfigPath,"TarkovSurvival","survival.json"));
                if(!Store().TryPlaceWorkbench(point,rules,out var saved,out int wood))
                { Show("The workbench can't go here. Check your wood, the space and that a bedroll is nearby."); return; }
                bodies.Add(created,saved); created.SetActive(true); created=null;
                SurvivalFeedback.Hammer(new Vector3(point.X,point.Y+.6f,point.Z));
                Show("Workbench built. Wood left: "+wood+". Look at it and press "+interact.Value+" to work on a gun.");
            }
            catch(Exception error) { log.LogWarning("Workbench placement failed: "+error.Message); Show("Workbench could not be placed. Check the saved wood balance."); }
            finally { if(created!=null) UnityEngine.Object.Destroy(created); }
        }

        private BaseMarkerStore Store() => new BaseMarkerStore(Path.Combine(BepInEx.Paths.ConfigPath,"TarkovSurvival","base-markers"),actor.ProfileId);
        private bool CanUse(Building place) => place!=null && world!=null && actor==world.MainPlayer && actor.HealthController?.IsAlive==true &&
            Rules.AllowsBuilding(world.LocationId) && place.Position.Map==world.LocationId &&
            bodies.Any(pair=>pair.Key!=null && ReferenceEquals(pair.Value,place)) &&
            Vector3.Distance(actor.Position,new Vector3(place.Position.X,place.Position.Y,place.Position.Z))<=3f;
        private bool Owns(Item item) => item!=null && actor.InventoryController.Inventory.Equipment.GetAllItems().Any(candidate=>ReferenceEquals(candidate,item));
        private bool Unheld(Weapon item) => item!=null && Owns(item) && !ReferenceEquals(actor.HandsController?.Item,item);

        internal void Open(Building place)
        {
            if(IsOpen) return;
            if(!CanUse(place) || RequiresRecovery || busy || !checkpoint.TryCaptureImportantChange(world,actor)) return;
            if(Singleton<AbstractGame>.Instance is LocalGame game) game.PlayerOwner.CloseInventoryIfOpen();
            NativeMoveProbe.ClearOutside(null);
            inputTree=GameObject.Find("___Input")?.GetComponent<InputTree>();
            if(inputTree==null) throw new InvalidOperationException("Native workbench input tree unavailable.");
            var host=new GameObject("Survival workbench input"); input=host.AddComponent<WorkbenchInput>(); input.Blocking=true;
            inputTree.Add(input); bench=place; weapon=null; crafting=false; nextCraftCheck=0; selectedSlot=null; candidates=Array.Empty<Item>(); scroll=Vector2.zero;
            status="Select a gun you are not holding. Bring attachments in your carried inventory."; statusUntil=float.PositiveInfinity;
        }

        internal void Close()
        {
            generation++;
            if(input!=null)
            {
                input.Blocking=false;
                if(inputTree!=null) inputTree.Remove(input);
                UnityEngine.Object.Destroy(input.gameObject);
            }
            input=null; inputTree=null; bench=null; weapon=null; crafting=false; selectedSlot=null; candidates=Array.Empty<Item>(); operationSlots.Clear(); busy=false;
        }

        private void Show(string value) { log.LogInfo(value); if(!IsOpen && SurvivalFeedback.Report(value)) { status=null; statusUntil=0; return; } status=value; statusUntil=Time.realtimeSinceStartup+7f; }
        private static string Name(Item item) => item==null?"empty":EFT.LocalizationExtensions.Localized(item.TemplateId+" Name",null);

        internal async Task<bool> PutHeldGunAway()
        {
            if(busy || !IsOpen || !CanUse(bench) || RequiresRecovery) return false;
            if(!(actor.HandsController?.Item is Weapon held)) return true;
            int expected=generation; var owner=actor; busy=true;
            try
            {
                var completion=new TaskCompletionSource<bool>();
                owner.SetEmptyHands(result=>completion.TrySetResult(result.Succeed));
                if(await Task.WhenAny(completion.Task,Task.Delay(15000))!=completion.Task || !await completion.Task) return false;
                if(generation!=expected || actor!=owner || !CanUse(bench)) return false;
                if(!await WaitForInventoryReady(owner,expected)) return false;
                bool ready=!ReferenceEquals(owner.HandsController?.Item,held);
                status=ready?"Gun put away. Select it below to work on it.":"The gun could not be put away yet. Try again.";
                return ready;
            }
            catch(Exception error) { log.LogWarning("Workbench could not put the held gun away: "+error.Message); return false; }
            finally { if(generation==expected) busy=false; }
        }

        internal void Draw()
        {
            if(!IsOpen)
            {
                if(status!=null && Time.realtimeSinceStartup<statusUntil)
                    GUI.Box(new Rect((Screen.width-600)*.5f,120,600,42),status,SurvivalSkin.Notice);
                return;
            }
            if(textStyle==null)
            {
                textStyle=new GUIStyle(GUI.skin.label){fontSize=17,wordWrap=true,richText=false};
                buttonStyle=new GUIStyle(GUI.skin.button){fontSize=17,wordWrap=true,richText=false};
            }
            float w=Mathf.Min(900,Screen.width-32), h=Mathf.Min(760,Screen.height-32);
            int depth=GUI.depth; GUI.depth=-1100;
            try { GUI.ModalWindow(0x534c5742,new Rect((Screen.width-w)*.5f,(Screen.height-h)*.5f,w,h),id=>DrawPage(w,h),"Base workbench"); }
            finally { GUI.depth=depth; }
        }

        private void DrawPage(float width,float height)
        {
            GUI.Label(new Rect(20,35,width-40,62),busy?(crafting?"Crafting…":"Saving the weapon change…"):status,textStyle);
            bool wasEnabled=GUI.enabled; GUI.enabled=wasEnabled&&!busy;
            if(crafting) { DrawCrafting(width,height); GUI.enabled=wasEnabled; return; }
            var guns=actor.InventoryController.Inventory.Equipment.GetAllItems().OfType<Weapon>().Where(Unheld).ToArray();
            int rows=weapon==null?guns.Length+1:selectedSlot==null?weapon.AllSlots.Count():candidates.Length+1;
            bool holding=actor.HandsController?.Item is Weapon;
            if(holding && GUI.Button(new Rect(20,100,width-40,38),"Put held gun away to work on it",buttonStyle)) _=PutHeldGunAway();
            float top=holding?150:105;
            scroll=GUI.BeginScrollView(new Rect(16,top,width-32,height-top-76),scroll,new Rect(0,0,width-52,Math.Max(80,rows*48)));
            try
            {
                float y=0;
                if(weapon==null)
                {
                    if(GUI.Button(new Rect(8,y,width-76,42),"Craft items ("+NativeCrafting.Recipes(log).Count+" recipes)  >",buttonStyle)) OpenCrafting();
                    y+=54;
                    if(guns.Length==0) GUI.Label(new Rect(8,y,width-80,72),"No unheld carried gun. Switch to another item or put the gun in a backpack, then reopen the bench.",textStyle);
                    foreach(var gun in guns)
                    {
                        if(GUI.Button(new Rect(8,y,width-76,42),Name(gun),buttonStyle)) _=PrepareGun(gun);
                        y+=48;
                    }
                }
                else if(selectedSlot==null)
                {
                    foreach(var slot in weapon.AllSlots.ToArray())
                    {
                        if(GUI.Button(new Rect(8,y,width-76,42),slot.LocalizedName()+" — "+Name(slot.ContainedItem),buttonStyle)) ChooseSlot(slot);
                        y+=48;
                    }
                }
                else
                {
                    if(selectedSlot.ContainedItem!=null && GUI.Button(new Rect(8,y,width-76,42),"Remove "+Name(selectedSlot.ContainedItem),buttonStyle)) _=Modify(selectedSlot,null);
                    y+=48;
                    foreach(var item in candidates)
                    {
                        if(GUI.Button(new Rect(8,y,width-76,42),"Install "+Name(item),buttonStyle)) _=Modify(selectedSlot,item);
                        y+=48;
                    }
                    if(candidates.Length==0) GUI.Label(new Rect(8,y,width-76,70),"No compatible carried attachment fits this slot, or there is no room for the removed part.",textStyle);
                }
            }
            finally { GUI.EndScrollView(); }
            if(GUI.Button(new Rect(20,height-58,180,38),weapon==null?"Close":"Back",buttonStyle))
            { if(selectedSlot!=null) selectedSlot=null; else if(weapon!=null) weapon=null; else Close(); scroll=Vector2.zero; }
            GUI.Label(new Rect(220,height-62,width-245,52),"Only your carried parts. Modding does not repair the gun. The world stays active.",textStyle);
            GUI.enabled=wasEnabled;
        }

        internal void OpenCrafting() { crafting=true; nextCraftCheck=0; scroll=Vector2.zero; status="Craft from parts in your bags, rig and pockets. Tools are kept; used meds and food don't count."; }

        // The Craft page: every recipe with what it needs; the button is live when you carry it all.
        private void DrawCrafting(float width,float height)
        {
            var recipes=NativeCrafting.Recipes(log);
            if(Time.realtimeSinceStartup>=nextCraftCheck)
            {
                nextCraftCheck=Time.realtimeSinceStartup+1f; craftMissing.Clear();
                foreach(var recipe in recipes) { try { craftMissing[recipe]=NativeCrafting.Missing(actor,recipe); } catch(Exception error) { craftMissing[recipe]="Unavailable ("+error.GetBaseException().Message+")"; } }
            }
            bool wasEnabled=GUI.enabled;
            float top=105, row=74;
            scroll=GUI.BeginScrollView(new Rect(16,top,width-32,height-top-76),scroll,new Rect(0,0,width-52,Math.Max(80,recipes.Count*row)));
            try
            {
                float y=0;
                if(recipes.Count==0) GUI.Label(new Rect(8,0,width-80,72),NativeCrafting.LoadProblem??"No recipes. Add some to BepInEx/config/TarkovSurvival/recipes.json.",textStyle);
                foreach(var recipe in recipes)
                {
                    craftMissing.TryGetValue(recipe,out var missing);
                    string needs=string.Join(", ",recipe.Ingredients.Select(i=>i.Count+" x "+NativeCrafting.ItemName(i.Template)))+
                        (recipe.Tools.Count>0?"   Tools: "+string.Join(", ",recipe.Tools.Select(t=>NativeCrafting.ItemName(t.Template))):"")+
                        (recipe.Power?"   Needs power":"");
                    GUI.enabled=wasEnabled&&missing==null&&!busy;
                    if(GUI.Button(new Rect(8,y,230,64),"Craft "+(recipe.Count>1?recipe.Count+" x ":"")+"\n"+NativeCrafting.ItemName(recipe.Product),buttonStyle)) _=CraftRecipe(recipe);
                    GUI.enabled=wasEnabled;
                    GUI.Label(new Rect(248,y,width-310,64),needs+(missing!=null?"\n"+missing:""),textStyle);
                    y+=row;
                }
            }
            finally { GUI.EndScrollView(); GUI.enabled=wasEnabled; }
            if(GUI.Button(new Rect(20,height-58,180,38),"Back",buttonStyle)) { crafting=false; scroll=Vector2.zero; status="Select a gun you are not holding, or craft items."; }
            GUI.Label(new Rect(220,height-62,width-245,52),"Recipes: BepInEx/config/TarkovSurvival/recipes.json. The world stays active.",textStyle);
        }

        internal async Task<bool> CraftRecipe(NativeCrafting.Recipe recipe)
        {
            if(busy || !IsOpen || RequiresRecovery || !CanUse(bench)) return false;
            int expected=generation; var owner=actor; var place=bench; busy=true;
            try
            {
                var result=await NativeCrafting.Craft(world,actor,checkpoint,recipe,()=>generation==expected && actor==owner && IsOpen && CanUse(place),log);
                if(result.ok)
                {
                    // Save the crafted inventory (the pre-craft save already protects against a crash before this).
                    float until=Time.realtimeSinceStartup+20f;
                    while(!checkpoint.TryCaptureImportantChange(world,owner) && Time.realtimeSinceStartup<until) await Task.Delay(500);
                }
                if(generation==expected) { status=result.message; nextCraftCheck=0; }
                if(result.ok) SurvivalFeedback.Hammer(owner.Position+Vector3.up);
                return result.ok;
            }
            finally { if(generation==expected) busy=false; }
        }

        private void ChooseSlot(Slot slot)
        {
            selectedSlot=slot; scroll=Vector2.zero;
            var excluded=new HashSet<string>(weapon.GetAllItems().Select(item=>item.Id.ToString()),StringComparer.Ordinal);
            candidates=actor.InventoryController.Inventory.Equipment.GetAllItems().Where(item=>
                (item is Mod || item is Magazine) && !excluded.Contains(item.Id) && actor.InventoryController.Examined(item) &&
                TryPlan(slot,item,out _,out _)).ToArray();
        }

        private CompoundItem[] Collections() => actor.InventoryController.Inventory.Equipment.GetAllItems().OfType<CompoundItem>()
            .Where(item=>!(item is Weapon) && item.Grids?.Length>0).ToArray();

        private bool TryPlan(Slot slot,Item replacement,out OperationResult operation,out string reason)
        {
            operation=default; reason="Unavailable attachment operation.";
            if(!CanUse(bench) || !Unheld(weapon) || !weapon.AllSlots.Contains(slot) ||
                (replacement!=null && (!Owns(replacement) || weapon.GetAllItems().Any(item=>ReferenceEquals(item,replacement)) ||
                    (actor.HandsController?.Item is CompoundItem held && held.GetAllItems().Any(item=>ReferenceEquals(item,replacement)))))) return false;
            operationSlots.Clear(); operationSlots.Add(slot);
            if(replacement?.CurrentAddress?.Container is Slot source) operationSlots.Add(source);
            try
            {
                var controller=actor.InventoryController;
                var old=slot.ContainedItem;
                if(old==null)
                {
                    if(replacement==null) return false;
                    operation=ItemManipulator.Move(replacement,slot.CreateItemAddress(),controller,true);
                }
                else
                {
                    var free=ItemManipulator.QuickFindAppropriatePlace(old,controller,Collections(),ItemManipulator.EMoveItemOrder.PrioritizeTargetsOrder,true);
                    if(free.Failed || !(free.Value is IToEmptyAddressResult target))
                    { reason="No free carried space for the removed attachment."; log.LogWarning("Workbench remove proposal: "+free.Error); return false; }
                    operation=replacement==null ? (OperationResult)free : ItemManipulator.Swap(old,target.To,replacement,slot.CreateItemAddress(),controller,true);
                }
                reason=operation.Error?.ToString(); return operation.Succeeded;
            }
            finally { operationSlots.Clear(); }
        }

        internal async Task<bool> Modify(Slot slot,Item replacement)
        {
            if(busy || !IsOpen || RequiresRecovery || !CanUse(bench) || !Unheld(weapon)) return false;
            if(!checkpoint.TryCaptureImportantChange(world,actor)) { status="Save unavailable. Try again after the current action finishes."; return false; }
            if(!TryPlan(slot,replacement,out var operation,out string error))
            { status=error; log.LogWarning("Workbench native proposal refused: "+error); return false; }
            string targetId=replacement?.Id;
            operationSlots.Add(slot);
            if(replacement?.CurrentAddress?.Container is Slot source) operationSlots.Add(source);
            return await Execute(operation,()=>slot.ContainedItem?.Id==targetId);
        }

        internal async Task<bool> PrepareGun(Weapon gun)
        {
            if(busy || !IsOpen || RequiresRecovery || !CanUse(bench) || !Unheld(gun)) return false;
            if(!(gun.CurrentAddress?.Container is Grid))
            {
                if(!checkpoint.TryCaptureImportantChange(world,actor)) { status="Save unavailable. Try again."; return false; }
                var move=ItemManipulator.QuickFindAppropriatePlace(gun,actor.InventoryController,Collections(),ItemManipulator.EMoveItemOrder.PrioritizeTargetsOrder,true);
                if(move.Failed || !(move.Value is IToEmptyAddressResult))
                { status="Make room in a carried bag or rig for the complete gun before working on it."; log.LogWarning("Workbench gun preparation refused: "+move.Error); return false; }
                if(!await Execute(move,()=>gun.CurrentAddress?.Container is Grid)) return false;
            }
            if(!IsOpen || !CanUse(bench)) return false;
            weapon=gun; selectedSlot=null; scroll=Vector2.zero;
            status="Select an attachment slot. Examine unfamiliar parts in your inventory first."; return true;
        }

        private async Task<bool> Execute(OperationResult operation, Func<bool> applied)
        {
            var before=NativeCheckpointProbe.EquipmentOf(actor);
            int expectedGeneration=generation;
            var transactionActor=actor; var transactionWorld=world;
            busy=true;
            try
            {
                var result=await actor.InventoryController.TryRunNetworkTransaction(operation,null);
                if(generation!=expectedGeneration || actor!=transactionActor || world!=transactionWorld || !CanUse(bench)) return false;
                if(!await WaitForInventoryReady(transactionActor,expectedGeneration))
                    throw new InvalidOperationException("Native inventory events did not finish after the workbench transaction.");
                var after=NativeCheckpointProbe.EquipmentOf(actor);
                if(before.Count!=after.Count || before.Any(item=>!after.Any(observed=>observed.Id==item.Id &&
                    observed.TemplateId==item.TemplateId && observed.NativeStateJson==item.NativeStateJson)))
                {
                    RequiresRecovery=true;
                    log.LogError("Workbench item conservation failed. Further saving is blocked; restart to recover the last committed inventory.");
                    Close(); return false;
                }
                bool changed=applied();
                while(!checkpoint.TryCaptureImportantChange(world,actor))
                {
                    await Task.Delay(1000);
                    if(generation!=expectedGeneration || actor!=transactionActor || world!=transactionWorld || !CanUse(bench)) return false;
                }
                status=changed?"Weapon change saved.":"Tarkov refused the change; the current inventory is saved.";
                log.LogInfo("Workbench native transaction completed and inventory saved; applied="+changed+", nativeError="+result.Error);
                selectedSlot=null; candidates=Array.Empty<Item>(); return changed;
            }
            catch(Exception failure)
            {
                if(generation!=expectedGeneration || actor!=transactionActor || world!=transactionWorld)
                { log.LogWarning("Workbench operation ended after its world/actor closed: "+failure.Message); return false; }
                // A failed native call may already have changed objects. Protect the
                // preflight checkpoint rather than publishing an uncertain graph.
                RequiresRecovery=true;
                log.LogError("Workbench transaction requires restart recovery: "+failure);
                Close(); return false;
            }
            finally { if(generation==expectedGeneration) { operationSlots.Clear(); busy=false; } }
        }

        private async Task<bool> WaitForInventoryReady(Player player,int expected)
        {
            float until=Time.realtimeSinceStartup+15f;
            // Native callbacks can run before hands/transfer events are removed.
            // Let that final native update run before another operation is planned.
            await Task.Delay(50);
            while(player.InventoryController.IsInventoryBlocked() || player.InventoryController.ActiveEvents.Count>0)
            {
                if(generation!=expected || actor!=player || !CanUse(bench) || Time.realtimeSinceStartup>=until) return false;
                await Task.Delay(50);
            }
            return generation==expected && actor==player && CanUse(bench);
        }

        private static void AfterModCanBeMoved(Mod __instance, IContainer __0, ref Option<bool> __result)
        {
            var value=active;
            if(!__result.Failed || !(__result.Error is CannotModifyVitalInRaidError || __result.Error is NotRaidModdableError) ||
                !(__0 is Slot slot) || value==null || RequiresRecovery ||
                !value.IsOpen || !value.CanUse(value.bench) || !value.Unheld(value.weapon) ||
                !value.operationSlots.Contains(slot) || !value.Owns(__instance) || !value.Owns(slot.ParentItem)) return;
            __result=true;
        }

        // Replaces ONLY the native raid-only refusal for the exact planned, owned slot transfer at an owned
        // nearby bench. Everything after the native InRaid block is re-run unchanged: the equipment-slot
        // removal rule (kept as a refusal) and DestinationCheck (compatibility, space, locks, ownership).
        private static void AfterMovePathCheck(Item __0, ItemAddress __1, ItemController __2, ref Option<None> __result)
        {
            if(!__result.Failed || !(__result.Error is CannotModifyVitalInRaidError || __result.Error is NotRaidModdableError)) return;
            var value=active;
            if(value==null || RequiresRecovery || !value.IsOpen || __0==null || __1==null || value.actor==null ||
                !ReferenceEquals(__2,value.actor.InventoryController) || !value.CanUse(value.bench) || !value.Unheld(value.weapon) ||
                !value.Owns(__0) || !value.Owns(__1.Container?.ParentItem)) return;
            var destination=(__1 as SlotItemAddress)?.Slot;
            var source=(__0.Parent as SlotItemAddress)?.Slot;
            if(destination==null && source==null) return;
            bool touchesWeapon=false;
            foreach(var slot in new[]{destination,source})
            {
                if(slot==null) continue;
                if(!value.operationSlots.Contains(slot) || !value.Owns(slot.ParentItem)) return;
                if(value.weapon.GetAllItems().Any(item=>ReferenceEquals(item,slot.ParentItem))) touchesWeapon=true;
            }
            if(!touchesWeapon) return;
            // Native keeps an extra raid rule for compound items leaving equipment slots. Workbench transfers only
            // touch weapon slots, so any such move keeps the original refusal (stricter than native).
            if(__0 is CompoundItem && __0.Parent is SlotItemAddress && !(__0.Parent.Container is IItemOwner) &&
                __0.Parent.Container.ParentItem is InventoryEquipment) return;
            var native=ItemManipulator.DestinationCheck(__0.Parent,__1,__2);
            if(native.Failed) __result=native.Error;
            else __result=None._;
        }

        public void Dispose()
        {
            Close(); requested=null;
            foreach(var body in bodies.Keys) if(body!=null) UnityEngine.Object.Destroy(body);
            bodies.Clear(); if(active==this) active=null;
        }
    }

    internal sealed class WorkbenchInput : InputNode
    {
        internal bool Blocking;
        public override ECursorResult ShouldLockCursor() => Blocking?ECursorResult.ShowCursor:ECursorResult.Ignore;
        public override ETranslateResult TranslateCommand(ECommand command) => Blocking?ETranslateResult.BlockAll:ETranslateResult.Ignore;
        public override void TranslateAxes(ref float[] axes) { if(Blocking && axes!=null) Array.Clear(axes,0,axes.Length); }
    }
}

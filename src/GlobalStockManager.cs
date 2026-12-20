// Global Stock Manager for Graveyard Keeper 2. Original code, C# 5.
// Game API contract inspected from the supplied Assembly-CSharp.dll.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace GK2.GlobalStockManager
{
    [BepInPlugin("pl.gk2.globalstockmanager", "Global Stock Manager", "0.1.7")]
    public sealed class Plugin : BaseUnityPlugin
    {
        internal static Plugin Me;
        internal readonly Dictionary<string,int> Limits = new Dictionary<string,int>(StringComparer.Ordinal);
        internal readonly Dictionary<string,long> Stock = new Dictionary<string,long>(StringComparer.Ordinal);
        internal readonly Dictionary<string,List<string>> Groups = new Dictionary<string,List<string>>(StringComparer.Ordinal);
        internal readonly Dictionary<string,string> GroupFor = new Dictionary<string,string>(StringComparer.Ordinal);
        internal readonly Dictionary<string,object> Definitions = new Dictionary<string,object>(StringComparer.Ordinal);
        internal readonly Dictionary<string,string> Names = new Dictionary<string,string>(StringComparer.Ordinal);
        private readonly Dictionary<string,string> drafts = new Dictionary<string,string>();
        private readonly HashSet<string> reported = new HashSet<string>();
        private Harmony harmony;
        private ConfigEntry<bool> enabled, harvestDiagnostics, gardenLimits, safeFlax;
        private readonly HarvestLogGate harvestLog = new HarvestLogGate();
        private Func<string,long> readAmount;
        private ConfigEntry<KeyCode> hotkey;
        private ConfigEntry<float> windowScale;
        private ConfigEntry<string> panelSortSetting;
        private string configFile;
        private string info = "";
        private string search = "";
        private bool open, onlyLimits, onlyStock, showVariants, ready, stockValid;
        private bool legacyInput = true;
        private int page;
        private float nextIndex, nextReconcile;
        private object scannedWorld, catalogBalance;
        // Only chest definitions and configured item IDs, never the entire scene's objects.
        private readonly List<string> chestDefIds = new List<string>();
        private readonly HashSet<string> trackedItems = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<Inventory,Dictionary<string,long>> chestStock =
            new Dictionary<Inventory,Dictionary<string,long>>(ReferenceComparer.Instance);
        private readonly HashSet<Inventory> dirtyChests = new HashSet<Inventory>(ReferenceComparer.Instance);
        private bool scopeDirty = true;
        private const float IndexInterval = 5f;
        private const float ReconcileInterval = 3f;
        private Vector2 scroll;
        private const int PageSize = 15;
        private const string GroupPrefix = "group:";
        internal bool Active { get { return ready && enabled.Value && Limits.Count > 0; } }

        private void Awake()
        {
            Me = this;
            enabled = Config.Bind("General", "Enabled", true, "Enable all production caps.");
            readAmount = Amount;
            gardenLimits = Config.Bind("Agriculture", "GardenLimits", true, "Enable F6 gardening controls independently of other production caps.");
            safeFlax = Config.Bind("Agriculture", "SafeFlaxHarvest", true, "Authorize flax orders by the flax cap only; let native harvesting finish. May exceed seed cap or flax cap by pending harvests. False restores strict legacy checks.");
            harvestDiagnostics = Config.Bind("Diagnostics", "HarvestBlocks", false, "Log actual blocked harvest item/group, stored units, batch and cap; max once per 15s per cause.");
            hotkey = Config.Bind("General", "OpenKey", KeyCode.F6, "Open/close Global Stock Manager.");
            windowScale = Config.Bind("Panel", "WindowScale", 1.15f, "Preferred F6 window scale; fit to screen automatically.");
            panelSortSetting = Config.Bind("Panel", "SortOrder", "NameAsc", "F6 sort: NameAsc, NameDesc, AmountDesc, AmountAsc.");
            panelSort=ValidPanelSort(panelSortSetting.Value)?panelSortSetting.Value:"NameAsc";
            preferredScale=windowScale.Value;
            if(Single.IsNaN(preferredScale)||Single.IsInfinity(preferredScale)||preferredScale<=0f) preferredScale=1.15f;
            configFile = Path.Combine(Paths.ConfigPath, "pl.gk2.globalstockmanager.limits.tsv");
            LoadLimits();
            harmony = new Harmony("pl.gk2.globalstockmanager");
            try
            {
                // Resolve all required targets before applying a single patch.
                var targets = new List<PatchSpec> {
                    new PatchSpec("CraftComponent", "GetStartCraftStatus", "CraftStatus", "AfterStartStatus", false, "CraftElementBase", "MultiInventory"),
                    new PatchSpec("CraftComponent", "PreFinishUpdate", "System.Void", "BeforePreFinish", true, "System.Single"),
                    new PatchSpec("PlantOrder", "CanBeTakenBy", "System.Boolean", "AfterPlantOrder", false, "ZombieWgoData"),
                    new PatchSpec("GatherOrder", "CanBeTakenBy", "System.Boolean", "AfterGatherOrder", false, "ZombieWgoData"),
                    new PatchSpec("ZombieHPActivity", "UseTool", "System.Void", "BeforeHarvestHit", true, "Item", "System.Int32"),
                    new PatchSpec("ZombieWgoData", "FisherFinishFishing", "System.Void", "BeforeFishingFinish", true),
                    new PatchSpec("Inventory", "NotifyItemsAdded", "System.Void", "AfterChestChanged", false, "List<Item>"),
                    new PatchSpec("Inventory", "NotifyItemsRemoved", "System.Void", "AfterChestChanged", false, "List<Item>")
                };
                foreach (var t in targets) t.Resolve();
                // Critical fields/properties required by the stock scanner and completion guard.
                string[] checks = { "GameBalance.wgoDefs", "WGODef.interactionType", "WGODef.inventorySize", "WgoData.Inventory", "Item.Inventory", "Item.Count", "Inventory.Data", "GameBalance.itemDefs", "GameBalance.starGroupItemsCache", "CraftComponent.finishHeldTimer", "CraftElementBase.PreOutputItems", "CraftElementBase.PreToWgoOnFinishItems", "CraftElementBase.isFinishOutputUpdated", "CraftComponent.HasPreFinishUpdate", "CraftComponent.IsPreFinishHeld", "ZombieHPActivity.WgoData", "ZombieWgoData.fisherFishingDefId" };
                foreach (string check in checks) { int i=check.IndexOf('.'); if (R.Member(R.Type(check.Substring(0,i)),check.Substring(i+1))==null) throw new MissingMemberException(check); }
                foreach (var t in targets) t.Apply(harmony);
                ready = true;
                Logger.LogInfo("Global Stock Manager 0.1.7: chest-index cache enabled; 8 hook points. F6 opens the panel. GardenLimits="+gardenLimits.Value+"; SafeFlaxHarvest="+safeFlax.Value);
            }
            catch (Exception ex)
            {
                ready=false;
                try { harmony.UnpatchSelf(); } catch { }
                info = "Niezgodna wersja gry lub Harmony. Limity nieaktywne. Sprawdź LogOutput.log.";
                Logger.LogError(ex);
            }
        }
        private void OnDestroy() { if (harmony!=null) harmony.UnpatchSelf(); if (ReferenceEquals(Me,this)) Me=null; }
        internal void Warn(string where, Exception ex)
        {
            string key=where+":"+ex.GetType().Name+":"+ex.Message;
            if(reported.Add(key)) Logger.LogWarning(where+" (native game allowed): "+ex);
            info="Uwaga: wykryto błąd odczytu gry. Sprawdź LogOutput.log; część limitów może być nieaktywna.";
        }
        internal object World()
        {
            object main=R.Static("MainGame","Instance");
            if(main==null || Convert.ToString(R.Get(main,"gameState"))!="InGame") return null;
            // Single-player only, deliberately avoid unsupported multiplayer synchronization.
            if(R.Bool(R.Static("LazyNetwork","IsInitialized"))) {
                object net=R.Static("LazyNetwork","NetworkManager");
                if(R.Bool(R.Get(net,"IsCoopGame"))) return null;
            }
            return R.Get(R.Get(main,"GameSave"),"WorldData");
        }
        internal bool EnsureCatalog()
        {
            object balance=R.Static("GameBalance","Me");
            if(balance==null) return false;
            if(ReferenceEquals(catalogBalance,balance) && Definitions.Count>0) return true;
            Definitions.Clear(); Names.Clear(); Groups.Clear(); GroupFor.Clear();
            foreach(object d in R.Many(R.Get(balance,"itemDefs"))) {
                string id=R.Id(d); if(String.IsNullOrEmpty(id)) continue;
                Definitions[id]=d;
                string name=id;
                try { string n=Convert.ToString(R.Call(d,"GetHeader",Type.EmptyTypes)); if(!String.IsNullOrEmpty(n)) name=n; } catch { }
                Names[id]=name;
            }
            IDictionary map=R.Get(balance,"starGroupItemsCache") as IDictionary;
            if(map!=null) foreach(DictionaryEntry e in map) {
                string id=Convert.ToString(e.Key);
                List<string> members=R.Many(e.Value).Select(R.Id).Where(x=>!String.IsNullOrEmpty(x)&&Definitions.ContainsKey(x)).Distinct().ToList();
                if(members.Count<2) continue;
                string key=GroupPrefix+id; Groups[key]=members;
                foreach(string m in members) GroupFor[m]=key;
                Names[key]=Names[members[0]]+" (wszystkie jakości)";
            }
            chestDefIds.Clear();
            foreach(WGODef def in ((GameBalance)balance).wgoDefs) {
                if(def==null || def.interactionType!=WGODef.InteractionType.Chest || def.inventorySize==0) continue;
                string id=R.Id(def);
                if(!String.IsNullOrEmpty(id)) chestDefIds.Add(id);
            }
            catalogBalance=balance; scopeDirty=true; nextIndex=0f;
            return Definitions.Count>0;
        }
        internal string GroupKey(string id) { string key; return GroupFor.TryGetValue(id,out key)?key:(Groups.ContainsKey(GroupPrefix+id)?GroupPrefix+id:null); }
        internal string Label(string key) { string n; return Names.TryGetValue(key,out n)?n:key; }
        internal long Amount(string key)
        {
            List<string> members; long n;
            if(Groups.TryGetValue(key,out members)) { long total=0; foreach(string id in members) if(Stock.TryGetValue(id,out n)) total+=n; return total; }
            return Stock.TryGetValue(key,out n)?n:0;
        }
        private void ResetStock()
        {
            Stock.Clear(); chestStock.Clear(); dirtyChests.Clear(); trackedItems.Clear(); harvestLog.Clear();
            scopeDirty=true; stockValid=false; nextIndex=0f; nextReconcile=0f;
        }
        private void ResetScope()
        {
            trackedItems.Clear();
            foreach(string key in Limits.Keys) {
                List<string> members;
                if(Groups.TryGetValue(key,out members)) trackedItems.UnionWith(members);
                else if(!key.StartsWith(GroupPrefix,StringComparison.Ordinal)) trackedItems.Add(key);
            }
            Stock.Clear();
            foreach(var entry in chestStock) { entry.Value.Clear(); dirtyChests.Add(entry.Key); }
            scopeDirty=false; nextIndex=0f; nextReconcile=0f;
        }
        internal bool IsMeasured(string key)
        {
            if(scopeDirty || !stockValid) return false;
            List<string> members;
            return Groups.TryGetValue(key,out members)
                ? members.All(m=>trackedItems.Contains(m)) : trackedItems.Contains(key);
        }
        private void ApplyDelta(Dictionary<string,long> amounts,int sign)
        {
            foreach(var e in amounts) {
                long n; Stock.TryGetValue(e.Key,out n);
                n+=sign*e.Value;
                if(n<=0) Stock.Remove(e.Key); else Stock[e.Key]=n;
            }
        }
        private void RefreshChestIndex(WorldData world)
        {
            // Game's own cached lookup by definition ID. No wgoDataList traversal.
            var current=new HashSet<Inventory>(ReferenceComparer.Instance);
            var roots=new HashSet<Item>(ReferenceComparer.Instance);
            foreach(string id in chestDefIds) {
                var entries=world.GetWgoDataList(id);
                if(entries==null) continue;
                foreach(WgoData wgo in entries) {
                    if(wgo==null || wgo is ZombieWgoData) continue;
                    Inventory inv=wgo.Inventory;
                    if(inv!=null && inv.Data!=null && roots.Add(inv.Data)) current.Add(inv);
                }
            }
            foreach(Inventory inv in chestStock.Keys.ToArray()) {
                if(current.Contains(inv)) continue;
                ApplyDelta(chestStock[inv],-1); chestStock.Remove(inv); dirtyChests.Remove(inv);
            }
            foreach(Inventory inv in current) {
                if(chestStock.ContainsKey(inv)) continue;
                chestStock.Add(inv,new Dictionary<string,long>(StringComparer.Ordinal));
                dirtyChests.Add(inv);
            }
        }
        private void RefreshChest(Inventory inv)
        {
            var amounts=new Dictionary<string,long>(StringComparer.Ordinal);
            Item root=inv.Data;
            if(root!=null && root.Inventory!=null) {
                foreach(Item item in root.Inventory) {
                    if(item==null) continue;
                    string id=R.Id(item);
                    if(trackedItems.Contains(id) && item.Count>0) Add(amounts,id,item.Count);
                }
            }
            ApplyDelta(chestStock[inv],-1);
            chestStock[inv]=amounts; ApplyDelta(amounts,1);
        }
        internal void ChestChanged(Inventory inv,List<Item> items)
        {
            // The common case (a zombie, player or workbench inventory) is O(1).
            if(!stockValid || trackedItems.Count==0 || !chestStock.ContainsKey(inv)) return;
            if(items==null || items.Count==0) { dirtyChests.Add(inv); return; }
            foreach(Item item in items) {
                if(item!=null && trackedItems.Contains(R.Id(item))) {
                    dirtyChests.Add(inv); return;
                }
            }
        }
        internal bool Scan(bool force)
        {
            WorldData world=World() as WorldData;
            if(world==null) { if(scannedWorld!=null || stockValid) ResetStock(); scannedWorld=null; return false; }
            if(!ReferenceEquals(world,scannedWorld)) { ResetStock(); scannedWorld=world; }
            float now=Time.realtimeSinceStartup;
            if(!force && !scopeDirty && stockValid && dirtyChests.Count==0 && now<nextIndex && now<nextReconcile) return true;
            if(!EnsureCatalog()) return false;
            try {
                if(scopeDirty) ResetScope();
                if(trackedItems.Count==0) {
                    Stock.Clear();
                    // An open panel needs the chest index even without production caps.
                    // Do not count untracked items in the production cache.
                    if(open) {
                        if(force || now>=nextIndex) {
                            RefreshChestIndex(world); nextIndex=now+IndexInterval;
                        }
                    } else { chestStock.Clear(); nextIndex=now+IndexInterval; }
                    dirtyChests.Clear(); nextReconcile=now+ReconcileInterval; stockValid=true; return true;
                }
                if(force || now>=nextIndex) {
                    RefreshChestIndex(world); nextIndex=now+IndexInterval;
                }
                // Only changed chests normally; reconcile direct item-count changes as a fallback.
                if(force || now>=nextReconcile) {
                    dirtyChests.UnionWith(chestStock.Keys); nextReconcile=now+ReconcileInterval;
                }
                foreach(Inventory inv in dirtyChests) RefreshChest(inv);
                dirtyChests.Clear(); stockValid=true; return true;
            } catch { ResetStock(); throw; }
        }
        internal void Invalidate() { scopeDirty=true; }
        internal bool HasLimitFor(string id)
        {
            if(String.IsNullOrEmpty(id)) return false;
            if(Limits.ContainsKey(id)) return true;
            List<string> members;
            if(Groups.TryGetValue(id,out members)) {
                foreach(string m in members) if(Limits.ContainsKey(m)) return true;
                return false;
            }
            string group=GroupKey(id);
            return group!=null && Limits.ContainsKey(group);
        }
        private void AddLimited(Dictionary<string,long> target,string id,long quantity)
        {
            if(HasLimitFor(id)) Add(target,id,quantity);
        }
        // Only used to estimate a crop's output, not to scan the global stock.
        private void AddInventory(object inv,Dictionary<string,long> target,HashSet<object> seen)
        {
            AddItem(R.Get(inv,"Data"),target,seen,false);
        }
        private void AddItem(object item,Dictionary<string,long> target,HashSet<object> seen,bool countSelf)
        {
            if(item==null || !seen.Add(item)) return;
            if(countSelf) {
                string id=R.Id(item);
                if(HasLimitFor(id) && !R.Bool(R.Get(item,"IsEmpty"))) Add(target,id,R.Num(R.Get(item,"Count")));
            }
            foreach(object child in R.Many(R.Get(item,"inventory"))) AddItem(child,target,seen,true);
        }
        internal static void Add(Dictionary<string,long> target,string id,long quantity) {
            if(String.IsNullOrEmpty(id)||quantity<=0) return; long old; target.TryGetValue(id,out old); target[id]=old+quantity;
        }
        // Evaluate limits on exact item IDs and shared quality groups. Potential group output is conservative.
        internal bool WouldBlock(Dictionary<string,long> output,bool thresholdOnly)
        {
            StockBlock ignored;
            return FindBlock(output,thresholdOnly,out ignored);
        }

        /// <summary>Reuse the original combined cap calculation and chest cache, returning its exact denial.</summary>
        private bool FindBlock(Dictionary<string,long> output,bool thresholdOnly,out StockBlock block)
        {
            block = new StockBlock();
            if(!Active || output.Count==0) return false;
            var combined=new Dictionary<string,long>(StringComparer.Ordinal);
            foreach(var e in output) {
                long quantity=thresholdOnly?1:e.Value;
                if(e.Key.StartsWith(GroupPrefix,StringComparison.Ordinal)) {
                    if(Limits.ContainsKey(e.Key)) Add(combined,e.Key,quantity);
                    List<string> members;
                    if(Groups.TryGetValue(e.Key,out members))
                        foreach(string m in members) if(Limits.ContainsKey(m)) Add(combined,m,quantity);
                } else {
                    if(Limits.ContainsKey(e.Key)) Add(combined,e.Key,quantity);
                    string g=GroupKey(e.Key);
                    if(g!=null && Limits.ContainsKey(g)) Add(combined,g,quantity);
                }
            }
            // Unrelated production never triggers even a cached stock query.
            if(combined.Count==0 || !Scan(false)) return false;
            return HarvestLimitPolicy.Find(combined,thresholdOnly,Limits,readAmount ?? new Func<string,long>(Amount),out block);
        }

        /// <summary>Report an actual F6 denial without altering the limit, harvesting, or native job decision.</summary>
        internal bool GardenBlocked(object wgo,string phase,Dictionary<string,long> output,bool thresholdOnly)
        {
            StockBlock block;
            if(!FindBlock(output,thresholdOnly,out block)) return false;
            if((harvestDiagnostics!=null && harvestDiagnostics.Value) || GardenPolicy.IsFlaxPlot(R.Id(wgo))) {
                try {
                    string crop=R.Id(wgo);
                    string key=crop+"|"+phase+"|"+block.Key;
                    if(harvestLog.Allow(key,Time.realtimeSinceStartup))
                        Logger.LogInfo("F6 HarvestBlock: pole="+crop+" etap="+phase+" blokada="+block.Key+
                            " stan="+block.Current+" partia="+block.Incoming+" limit="+block.Limit+
                            " prog="+(thresholdOnly?"tak":"nie"));
                } catch(Exception ex) { Warn("Harvest diagnostic",ex); }
            }
            return true;
        }
        internal Dictionary<string,long> CraftPotential(object element,object wgo)
        {
            var result=new Dictionary<string,long>(StringComparer.Ordinal);
            object def=R.Get(element,"Def");
            AddOutputDefinition(R.Get(def,"outputItems"),wgo,result,false);
            AddOutputDefinition(R.Get(def,"addItemsToWgoOnFinish"),wgo,result,false);
            // Precomputed game output, if already available, also captures custom result IDs.
            AddItemCounts(R.Get(element,"PreOutputItems"),result,true);
            AddItemCounts(R.Get(element,"PreToWgoOnFinishItems"),result,true);
            if(R.Bool(R.Get(element,"HasCustomCraftOutput")))
                foreach(object item in R.Many(R.Get(element,"customCraftOutput"))) AddLimited(result,R.Id(item),1);
            return result;
        }
        internal Dictionary<string,long> ExactCraft(object element)
        {
            var result=new Dictionary<string,long>(StringComparer.Ordinal);
            bool custom=R.Bool(R.Get(element,"HasCustomCraftOutput"));
            if(custom) foreach(object item in R.Many(R.Get(element,"customCraftOutput"))) {
                string id=R.Id(item);
                if(HasLimitFor(id)) Add(result,id,R.Num(R.Get(item,"Count")));
            }
            else AddItemCounts(R.Get(element,"PreOutputItems"),result,false);
            AddItemCounts(R.Get(element,"PreToWgoOnFinishItems"),result,false);
            return result;
        }
        private void AddItemCounts(object list,Dictionary<string,long> target,bool onlyPresence)
        {
            foreach(object item in R.Many(list)) {
                string id=Convert.ToString(R.Get(item,"itemId"));
                if(HasLimitFor(id)) Add(target,id,onlyPresence?1:R.Num(R.Get(item,"count")));
            }
        }
        private void AddOutputDefinition(object output,object wgo,Dictionary<string,long> result,bool upperBound)
        {
            foreach(object e in R.Many(R.Get(output,"chanceOutputItems"))) AddChance(e,wgo,result,upperBound);
            foreach(object group in R.Many(R.Get(output,"groupChanceOutputItems"))) foreach(object e in R.Many(R.Get(group,"chanceItems"))) AddChance(e,wgo,result,upperBound);
        }
        private void AddChance(object e,object wgo,Dictionary<string,long> result,bool upperBound)
        {
            string id=Convert.ToString(R.Get(e,"id")); if(String.IsNullOrEmpty(id)) return;
            if(R.Bool(R.Get(e,"isStarGroup")) && Groups.ContainsKey(GroupPrefix+id)) id=GroupPrefix+id;
            if(!HasLimitFor(id)) return;
            long qty=1;
            if(upperBound) {
                // Use maximum rather than re-rolling random harvest output.
                object expr=R.Get(e,"count");
                if(!R.Bool(R.Get(expr,"HasExpression"))) expr=R.Get(e,"maxValue");
                if(!R.Bool(R.Get(expr,"HasExpression"))) expr=R.Get(e,"minValue");
                if(R.Bool(R.Get(expr,"HasExpression"))) qty=Math.Max(0,R.Num(R.Call(expr,"EvaluateInt",new[]{R.Type("WgoData")},wgo)));
            }
            Add(result,id,qty);
        }
        private static bool IsStandingCrop(object wgo,object def)
        {
            string id=R.Id(wgo);
            return Convert.ToString(R.Get(def,"interactionType"))=="Garden" || (R.Bool(R.Get(def,"dropInventoryOnDeath")) && (id.StartsWith("garden_",StringComparison.Ordinal) || id.StartsWith("vineyard_",StringComparison.Ordinal)));
        }
        internal Dictionary<string,long> Harvest(object wgo,bool upperBound)
        {
            var result=new Dictionary<string,long>(StringComparer.Ordinal);
            if(wgo==null) return result;
            object def=R.Get(wgo,"Definition");
            AddOutputDefinition(R.Get(def,"deathChanceItems"),wgo,result,upperBound);
            // Garden contents are deliberately excluded from global stock until harvested.
            if(IsStandingCrop(wgo,def) && R.Bool(R.Get(def,"dropInventoryOnDeath"))) {
                var seen=new HashSet<object>(ReferenceComparer.Instance);
                AddInventory(R.Get(wgo,"inventory"),result,seen);
            }
            return result;
        }
        internal Dictionary<string,long> Plant(object order)
        {
            var result=new Dictionary<string,long>(StringComparer.Ordinal);
            // TryPlacePlantOrder constructs the seed ID as cropId + "_seed".
            string seed=R.Id(R.Get(order,"Item"));
            int pos=seed.LastIndexOf("_seed",StringComparison.Ordinal);
            if(pos>=0) {
                string crop=GardenPolicy.StockCrop(seed.Substring(0,pos));
                string key=GroupKey(crop);
                AddLimited(result,key??crop,1);
                // Some seed names have a quality suffix. The shared crop group is authoritative.
            }
            return result;
        }
        /// <summary>Determine whether F6 may guard this craft, leaving gardeners to native operation when requested.</summary>
        internal bool ZombieWorker(object component,object element)
        {
            object craftable=R.Get(component,"CraftableObject");
            object worker=R.Get(R.Get(element,"ParamsData"),"WorkerForParams")??R.Get(craftable,"CraftableAttachedWorker");
            if(!R.Is(worker,"ZombieWgoData")) return false;
            return GardenPolicy.GuardCraft(gardenLimits.Value,safeFlax.Value,
                Convert.ToString(R.Get(worker,"ZombieType"))=="Gardener",R.Id(craftable));
        }

        /// <summary>Independent master switch for the native gardening hooks.</summary>
        internal bool GardenLimitsEnabled { get { return gardenLimits.Value; } }

        /// <summary>Test only the main flax cap when starting an order; leave the legacy policy for other crops.</summary>
        internal bool GatherBlocked(object field)
        {
            string plot=R.Id(field);
            if(!GardenPolicy.NativeFlax(safeFlax.Value,plot)) return GardenBlocked(field,"zlecenie",Harvest(field,false),true);
            bool blocked=GardenBlocked(field,"zlecenie-len",GardenPolicy.FlaxOutput(),true);
            LogFlax(plot,"zlecenie",blocked?"blokada":"dozwolone");
            return blocked;
        }

        /// <summary>Do not interrupt an accepted natural flax harvest, which avoids a permanently active stalled HP worker.</summary>
        internal bool HarvestHitAllowed(object field)
        {
            string plot=R.Id(field);
            if(GardenPolicy.NativeFlax(safeFlax.Value,plot)) { LogFlax(plot,"zbior","gra-natywna"); return true; }
            return !GardenBlocked(field,"zbior",Harvest(field,true),false);
        }

        /// <summary>Report an observed flax decision at most once every 15 seconds per type and stage, without additional stock queries.</summary>
        private void LogFlax(string plot,string phase,string decision)
        {
            try {
                if(harvestLog.Allow("flax:"+plot+"|"+phase+"|"+decision,Time.realtimeSinceStartup))
                    Logger.LogInfo("F6 FlaxTest: pole="+plot+" etap="+phase+" wynik="+decision);
            } catch(Exception ex) { Warn("Flax diagnostic",ex); }
        }

        /// <summary>Toggle agriculture only; keep saved caps and other production controls untouched.</summary>
        private void ToggleGardenLimits()
        {
            gardenLimits.Value=!gardenLimits.Value;
            Config.Save();
            Logger.LogInfo("F6 FlaxTest: GardenLimits="+gardenLimits.Value+"; SafeFlaxHarvest="+safeFlax.Value);
        }
        internal bool ShouldGuard() { return Active && World()!=null && EnsureCatalog(); }

        private void LoadLimits()
        {
            try {
                if(!File.Exists(configFile)) return;
                foreach(string line in File.ReadAllLines(configFile,Encoding.UTF8)) {
                    if(line.StartsWith("#",StringComparison.Ordinal)) continue;
                    string[] parts=line.Split('\t'); int cap;
                    if(parts.Length==2 && !String.IsNullOrEmpty(parts[0]) && Int32.TryParse(parts[1],out cap) && cap>=0) Limits[parts[0]]=cap;
                }
            } catch(Exception ex) { Warn("Load limits",ex); }
        }
        private void SaveLimits()
        {
            Invalidate();
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(configFile));
                string tmp=configFile+".tmp";
                File.WriteAllLines(tmp,new[]{"# Global Stock Manager - item ID<TAB>limit; omitted = unlimited"}.Concat(Limits.OrderBy(x=>x.Key).Select(x=>x.Key+"\t"+x.Value)).ToArray(),new UTF8Encoding(false));
                if(File.Exists(configFile)) File.Replace(tmp,configFile,configFile+".bak"); else File.Move(tmp,configFile);
                info="Ustawienia zapisane."; Invalidate();
            } catch(Exception ex) { Warn("Save limits",ex); info="Nie udało się zapisać ustawień na dysku. Nadal obowiązują w tej sesji."; }
        }
        private bool KeyPressed()
        {
            if(legacyInput) { try { if(Input.GetKeyDown(hotkey.Value)) return true; } catch { legacyInput=false; } }
            try {
                Type keyboard=System.Type.GetType("UnityEngine.InputSystem.Keyboard, Unity.InputSystem");
                if(keyboard==null) return false;
                object current=R.GetStatic(keyboard,"current");
                string name=hotkey.Value.ToString().ToLowerInvariant()+"Key";
                return R.Bool(R.Get(R.Get(current,name),"wasPressedThisFrame"));
            } catch { return false; }
        }
        // Separate, temporary stock snapshot for the open panel only.
        // Never feed untracked quantities into the production guard or scan on its behalf.
        private Dictionary<string,long> panelStock=new Dictionary<string,long>(StringComparer.Ordinal);
        private object panelStockWorld;
        private bool panelStockValid;
        private float nextPanelStock;
        private const float PanelStockInterval=3f;
        private bool showCatalog;
        private string panelSort="NameAsc";
        private float preferredScale=1.15f, resizeStartScale;
        private Vector2 resizeStartMouse;
        private int resizeControl;
        private void ClearPanelStock()
        {
            if(panelStockValid || panelStock.Count>0) panelDirty=true;
            panelStock.Clear(); panelStockValid=false; panelStockWorld=null; nextPanelStock=0f;
        }
        private bool PanelStockReady { get { return open && stockValid && panelStockValid && ReferenceEquals(panelStockWorld,scannedWorld); } }
        private bool PanelMeasured(string key) { return PanelStockReady || IsMeasured(key); }
        private long PanelAmount(string key)
        {
            if(!PanelStockReady) return IsMeasured(key)?Amount(key):0;
            List<string> members; long n;
            if(Groups.TryGetValue(key,out members)) {
                long total=0;
                foreach(string id in members) if(panelStock.TryGetValue(id,out n)) total+=n;
                return total;
            }
            return panelStock.TryGetValue(key,out n)?n:0;
        }
        private void RefreshPanelStock(bool force)
        {
            if(!open || !stockValid || scannedWorld==null) {ClearPanelStock();return;}
            float now=Time.realtimeSinceStartup;
            if(!force && PanelStockReady && now<nextPanelStock) return;
            var next=new Dictionary<string,long>(StringComparer.Ordinal);
            // Only indexed chest slots, not the item definition catalog or zombie cargo.
            foreach(Inventory inv in chestStock.Keys) {
                Item root=inv.Data;
                if(root==null || root.Inventory==null) continue;
                foreach(Item item in root.Inventory) {
                    if(item==null || item.IsEmpty) continue;
                    Add(next,R.Id(item),item.Count);
                }
            }
            // A quantity sort must also react to changed counts with unchanged membership.
            // Compare only the cached UI snapshot, never re-scan chests for sorting.
            if(!PanelStockReady || next.Count!=panelStock.Count) panelDirty=true;
            else {
                bool sortByAmount=QuantitySort;
                foreach(var e in next) {
                    long previous;
                    if(!panelStock.TryGetValue(e.Key,out previous) || (sortByAmount && previous!=e.Value)) {
                        panelDirty=true; break;
                    }
                }
            }
            panelStock=next; panelStockWorld=scannedWorld; panelStockValid=true;
            nextPanelStock=now+PanelStockInterval;
        }
        private void RefreshPanelData(bool force)
        {
            if(!Scan(force)) {ClearPanelStock();return;}
            try {RefreshPanelStock(force);}
            catch(Exception ex) {ClearPanelStock();Warn("Panel stock",ex);}
        }
        private void ClosePanel()
        {
            open=false; ClearPanelStock();
            if(trackedItems.Count==0) ResetStock();
        }

        // Two-pane F6 UI.
        private readonly List<string> panelItems = new List<string>();
        private string selectedProduct;
        private object panelWorld, panelBalance;
        private bool panelDirty = true;
        private float nextFilterRefresh, panelScale = 1f, styleScale;
        private GUISkin panelSkin;
        private GUIStyle panelTitle, panelHeading, panelText, panelSmall, panelNumber, panelRight, panelSmallRight,
            panelButton, panelInput, panelWrap;
        private static readonly Color UiBackground = new Color(0.055f,0.085f,0.105f,1f);
        private static readonly Color UiSurface = new Color(0.095f,0.135f,0.16f,1f);
        private static readonly Color UiField = new Color(0.055f,0.085f,0.105f,1f);
        private static readonly Color UiLine = new Color(0.19f,0.25f,0.28f,1f);
        private static readonly Color UiText = new Color(0.93f,0.95f,0.95f,1f);
        private static readonly Color UiMuted = new Color(0.65f,0.73f,0.76f,1f);
        private static readonly Color UiGold = new Color(0.89f,0.72f,0.43f,1f);
        private static readonly Color UiGreen = new Color(0.43f,0.83f,0.62f,1f);
        private static readonly Color UiAmber = new Color(1f,0.67f,0.36f,1f);
        private static readonly Color UiSelected = new Color(0.16f,0.24f,0.25f,1f);
        private const int ListRows = 7;
        private static readonly int[] PanelPresets={50,100,300,500,1000,0};

        private void Update()
        {
            try {
                if(KeyPressed()) {
                    if(open) ClosePanel();
                    else {open=true;page=0;panelDirty=true;RefreshPanelData(true);}
                    return;
                }
                if(open) RefreshPanelData(false);
            } catch(Exception ex) {Warn("Update",ex);stockValid=false;ClearPanelStock();}
        }
        private float MaxPanelScale()
        {
            return Math.Max(0.01f,Math.Min((Screen.width-24f)/1024f,(Screen.height-24f)/680f));
        }
        private float FitScale(float requested)
        {
            float max=MaxPanelScale();
            return Mathf.Clamp(requested,Math.Min(0.65f,max),max);
        }
        private void SavePanelScale()
        {
            if(windowScale==null || Math.Abs(windowScale.Value-preferredScale)<0.0001f) return;
            try {windowScale.Value=preferredScale;Config.Save();}
            catch(Exception ex) {Warn("Window size",ex);}
        }
        private void ChangePanelScale(float value,bool save)
        {
            preferredScale=FitScale(value);
            if(save) SavePanelScale();
        }
        private void EndPanelResize()
        {
            if(resizeControl==0) return;
            if(GUIUtility.hotControl==resizeControl) GUIUtility.hotControl=0;
            resizeControl=0; SavePanelScale();
        }
        private void OnGUI()
        {
            if(!open) {EndPanelResize();return;}
            try {
                panelScale=FitScale(preferredScale);
                if(panelScale<0.45f) {EndPanelResize();return;}
                EnsurePanelStyles();
                float w=1024f*panelScale, h=680f*panelScale;
                GUI.Window(0x474B32,new Rect((Screen.width-w)/2f,(Screen.height-h)/2f,w,h),
                    DrawWindow,"",GUIStyle.none);
            } catch(Exception ex) {Warn("GUI",ex);EndPanelResize();ClosePanel();}
        }
        private void HandlePanelResize()
        {
            Rect grip=PanelRect(998,654,26,26);
            int control=GUIUtility.GetControlID(0x474B33,FocusType.Passive,grip);
            Event e=Event.current;
            if(resizeControl!=0 && GUIUtility.hotControl!=resizeControl) EndPanelResize();
            if(e.type==EventType.MouseDown && e.button==0 && grip.Contains(e.mousePosition)) {
                GUIUtility.hotControl=control; resizeControl=control;
                resizeStartMouse=GUIUtility.GUIToScreenPoint(e.mousePosition); resizeStartScale=panelScale;
                e.Use();
            } else if(resizeControl!=0 && GUIUtility.hotControl==resizeControl && e.type==EventType.MouseDrag) {
                Vector2 delta=GUIUtility.GUIToScreenPoint(e.mousePosition)-resizeStartMouse;
                // The window stays centered; the corner moves by half of the full size change.
                float change=2f*(delta.x*1024f+delta.y*680f)/(1024f*1024f+680f*680f);
                ChangePanelScale(resizeStartScale+change,false); e.Use();
            } else if(resizeControl!=0 && e.type==EventType.MouseUp && e.button==0) {
                EndPanelResize(); e.Use();
            }
        }
        private void DrawResizeGrip()
        {
            Color c=resizeControl!=0||PanelRect(998,654,26,26).Contains(Event.current.mousePosition)?UiGold:UiMuted;
            for(int i=0;i<3;i++) for(int j=0;j<=i;j++) Block(1006+6*j,660+6*i,3,3,c);
        }
        private int FontPixels(int size) { return Math.Max(9,Mathf.RoundToInt(size*panelScale)); }
        private GUIStyle TextStyle(int size,bool bold,TextAnchor anchor)
        {
            GUIStyle s=new GUIStyle(GUI.skin.label);
            s.fontSize=FontPixels(size); s.fontStyle=bold?FontStyle.Bold:FontStyle.Normal;
            s.alignment=anchor; s.clipping=TextClipping.Clip; s.wordWrap=false;
            s.padding=new RectOffset(0,0,0,0);
            s.normal.textColor=Color.white;
            return s;
        }
        private void EnsurePanelStyles()
        {
            if(panelTitle!=null && ReferenceEquals(panelSkin,GUI.skin) && Math.Abs(styleScale-panelScale)<0.001f) return;
            panelSkin=GUI.skin; styleScale=panelScale;
            panelTitle=TextStyle(25,true,TextAnchor.MiddleLeft);
            panelHeading=TextStyle(18,true,TextAnchor.MiddleLeft);
            panelText=TextStyle(15,false,TextAnchor.MiddleLeft);
            panelSmall=TextStyle(12,false,TextAnchor.MiddleLeft);
            panelNumber=TextStyle(29,true,TextAnchor.MiddleLeft);
            panelRight=TextStyle(15,true,TextAnchor.MiddleRight);
            panelSmallRight=TextStyle(12,false,TextAnchor.MiddleRight);
            panelButton=TextStyle(14,true,TextAnchor.MiddleCenter);
            panelWrap=TextStyle(13,false,TextAnchor.UpperLeft); panelWrap.wordWrap=true;
            panelInput=new GUIStyle(GUI.skin.textField);
            panelInput.fontSize=FontPixels(16); panelInput.alignment=TextAnchor.MiddleLeft;
            int pad=Math.Max(4,Mathf.RoundToInt(9*panelScale));
            panelInput.padding=new RectOffset(pad,pad,0,0);
            foreach(GUIStyleState state in new[]{panelInput.normal,panelInput.hover,panelInput.active,panelInput.focused,
                panelInput.onNormal,panelInput.onHover,panelInput.onActive,panelInput.onFocused}) {
                state.background=null; state.textColor=UiText;
            }
        }
        private Rect PanelRect(float x,float y,float w,float h)
        { return new Rect(x*panelScale,y*panelScale,w*panelScale,h*panelScale); }
        private static void Fill(Rect r,Color color)
        {
            if(Event.current.type!=EventType.Repaint) return;
            Color previous=GUI.color;
            GUI.color=color; GUI.DrawTexture(r,Texture2D.whiteTexture); GUI.color=previous;
        }
        private void Block(float x,float y,float w,float h,Color color) { Fill(PanelRect(x,y,w,h),color); }
        private void Frame(float x,float y,float w,float h,Color color)
        {
            Block(x,y,w,h,UiLine); Block(x+1,y+1,w-2,h-2,color);
        }
        private void Text(float x,float y,float w,float h,string value,GUIStyle style,Color color)
        {
            Color previous=GUI.contentColor; GUI.contentColor=color;
            GUI.Label(PanelRect(x,y,w,h),value??"",style); GUI.contentColor=previous;
        }
        private bool Button(float x,float y,float w,float h,string value,bool accent=false,bool selected=false)
        {
            Rect r=PanelRect(x,y,w,h);
            Color bg=accent?UiGold:(selected?UiSelected:UiSurface);
            if(GUI.enabled && r.Contains(Event.current.mousePosition)) bg=Color.Lerp(bg,Color.white,0.12f);
            Frame(x,y,w,h,bg);
            if(selected && !accent) Block(x,y,3,h,UiGold);
            bool clicked=GUI.Button(r,GUIContent.none,GUIStyle.none);
            Text(x+4,y,w-8,h,value,panelButton,accent?UiBackground:UiText);
            return clicked;
        }
        private string Field(float x,float y,float w,float h,string value,string control,int maxLength)
        {
            Frame(x,y,w,h,UiField);
            if(GUI.GetNameOfFocusedControl()==control) Block(x+1,y+h-2,w-2,1,UiGold);
            GUI.SetNextControlName(control);
            return GUI.TextField(PanelRect(x+2,y+2,w-4,h-4),value??"",maxLength,panelInput);
        }
        private void Metric(float x,string label,string value,Color color)
        {
            Frame(x,76,320,64,UiSurface);
            Text(x+14,81,292,20,label,panelSmall,UiMuted);
            Text(x+14,100,292,34,value,panelNumber,color);
        }
        private void ResetPanelFilter()
        {
            panelDirty=true; page=0;
        }
        private static bool ValidPanelSort(string value)
        {
            return value=="NameAsc" || value=="NameDesc" || value=="AmountDesc" || value=="AmountAsc";
        }
        private bool QuantitySort { get { return panelSort=="AmountDesc" || panelSort=="AmountAsc"; } }
        private void SetPanelSort(string value)
        {
            if(!ValidPanelSort(value) || panelSort==value) return;
            panelSort=value;
            // Start at the top after an explicit sort choice, so the extreme value is visible.
            selectedProduct=null; ResetPanelFilter();
            try {panelSortSetting.Value=value; Config.Save();}
            catch(Exception ex) {Warn("Panel sort",ex);}
        }
        private void SortPanelItems()
        {
            // Build sort keys once per rebuild, not in every comparison or OnGUI event.
            bool byAmount=QuantitySort;
            bool descending=panelSort=="AmountDesc";
            bool reverseName=panelSort=="NameDesc";
            var amounts=new Dictionary<string,long>(StringComparer.Ordinal);
            if(byAmount)
                foreach(string key in panelItems)
                    if(PanelMeasured(key)) amounts[key]=PanelAmount(key);
            panelItems.Sort(delegate(string first,string second) {
                int c;
                if(byAmount) {
                    long firstCount, secondCount;
                    bool firstKnown=amounts.TryGetValue(first,out firstCount);
                    bool secondKnown=amounts.TryGetValue(second,out secondCount);
                    // Unknown is not zero; keep it at the bottom in both quantity directions.
                    if(firstKnown!=secondKnown) return firstKnown?-1:1;
                    if(firstKnown) {
                        c=descending?secondCount.CompareTo(firstCount):firstCount.CompareTo(secondCount);
                        if(c!=0) return c;
                    }
                }
                // No priority for limited items: the selected order applies to every row.
                // Quantity ties use A-Z; equal names use the ID for a stable order.
                c=reverseName?StringComparer.CurrentCultureIgnoreCase.Compare(Label(second),Label(first)):
                    StringComparer.CurrentCultureIgnoreCase.Compare(Label(first),Label(second));
                return c!=0?c:StringComparer.Ordinal.Compare(first,second);
            });
        }
        private void EnsurePanelItems()
        {
            if(!ReferenceEquals(panelWorld,scannedWorld)||!ReferenceEquals(panelBalance,catalogBalance)) {
                panelWorld=scannedWorld; panelBalance=catalogBalance; selectedProduct=null; ResetPanelFilter();
            }
            float now=Time.realtimeSinceStartup;
            // Membership changes invalidate positive-stock filters. Counts invalidate quantity sorts.
            // If the UI snapshot failed, retry the limited-stock fallback at most every 3 s.
            if(!panelDirty && (!QuantitySort||PanelStockReady||now<nextFilterRefresh)) return;
            panelDirty=false; nextFilterRefresh=now+PanelStockInterval;
            var keys=new HashSet<string>(StringComparer.Ordinal);
            if(onlyLimits) {
                keys.UnionWith(Limits.Keys);
            } else if(showCatalog) {
                keys.UnionWith(Groups.Keys);
                foreach(string k in Definitions.Keys)
                    if(showVariants||!GroupFor.ContainsKey(k)||Limits.ContainsKey(k)) keys.Add(k);
                keys.UnionWith(Limits.Keys);
            } else if(PanelStockReady) {
                // All = only actual, positive chest stock. Group qualities unless explicitly expanded.
                foreach(var e in panelStock) {
                    if(e.Value<=0) continue;
                    string group;
                    if(!showVariants && GroupFor.TryGetValue(e.Key,out group)) {
                        keys.Add(group);
                        if(Limits.ContainsKey(e.Key)) keys.Add(e.Key);
                    } else keys.Add(e.Key);
                }
            }
            string q=search.Trim();
            panelItems.Clear();
            foreach(string k in keys) {
                if((onlyStock || (!onlyLimits&&!showCatalog)) && (!PanelStockReady||PanelAmount(k)<=0)) continue;
                if(q.Length>0 && k.IndexOf(q,StringComparison.OrdinalIgnoreCase)<0 &&
                    Label(k).IndexOf(q,StringComparison.CurrentCultureIgnoreCase)<0) continue;
                panelItems.Add(k);
            }
            SortPanelItems();
            int pages=Math.Max(1,(panelItems.Count+ListRows-1)/ListRows);
            page=Math.Max(0,Math.Min(page,pages-1));
            int selectedIndex=selectedProduct==null?-1:panelItems.IndexOf(selectedProduct);
            if(selectedIndex>=0) page=selectedIndex/ListRows;
            else selectedProduct=panelItems.Count==0?null:panelItems[page*ListRows];
        }
        private void SetPanelTab(bool limits,bool catalog)
        {
            if(onlyLimits==limits && showCatalog==catalog) return;
            onlyLimits=limits; showCatalog=catalog; onlyStock=false; selectedProduct=null;
            ResetPanelFilter();
        }
        private void SelectPanelPage(int requested)
        {
            int pages=Math.Max(1,(panelItems.Count+ListRows-1)/ListRows);
            int next=Math.Max(0,Math.Min(requested,pages-1));
            if(next==page) return;
            page=next;
            selectedProduct=panelItems.Count==0?null:panelItems[page*ListRows];
            GUI.FocusControl("");
        }
        private string EffectiveLimitKey(string key)
        {
            if(Limits.ContainsKey(key)) return key;
            string group=GroupKey(key);
            return group!=null && Limits.ContainsKey(group)?group:null;
        }
        private string StatusFor(string key,out Color color)
        {
            color=UiMuted;
            if(!ready) {color=UiAmber; return "Błąd zgodności";}
            if(!enabled.Value) return "Wyłączone";
            string effective=EffectiveLimitKey(key);
            if(effective==null) return "Bez limitu";
            if(!IsMeasured(effective)) return "Oczekiwanie na dane";
            string group=GroupKey(key);
            bool groupLimited=group!=null && !String.Equals(group,key,StringComparison.Ordinal) && Limits.ContainsKey(group);
            if(groupLimited && !IsMeasured(group)) return "Oczekiwanie na dane";
            if(groupLimited && Amount(group)>=Limits[group]) {color=UiAmber; return "STOP (grupa)";}
            bool stopped=Amount(effective)>=Limits[effective];
            color=stopped?UiAmber:UiGreen;
            return stopped?"Limit osiągnięty":"Poniżej limitu";
        }
        private void DrawWindow(int id)
        {
            Color previousColor=GUI.color, previousContent=GUI.contentColor;
            bool previousEnabled=GUI.enabled;
            try {
                GUI.color=Color.white; GUI.contentColor=Color.white;
                HandlePanelResize();
                Block(0,0,1024,680,UiBackground); Block(0,0,1024,3,UiGold);
                Text(22,12,460,34,"GLOBAL STOCK MANAGER",panelTitle,UiText);
                Text(23,47,460,17,"Limity produkcji zombie  •  v0.1.7  •  "+hotkey.Value,panelSmall,UiMuted);
                if(Button(495,23,198,35,gardenLimits.Value?"Rolnictwo: LIMITY":"Rolnictwo: GRA",false,gardenLimits.Value)) ToggleGardenLimits();
                if(Button(708,23,194,35,enabled.Value?"Limity: WŁĄCZONE":"Limity: WYŁĄCZONE",false,enabled.Value)) {
                    enabled.Value=!enabled.Value; Config.Save();
                }
                if(Button(914,23,88,35,"Zamknij")) { EndPanelResize(); ClosePanel(); return; }
                int reached=0;
                if(stockValid && ready && enabled.Value)
                    foreach(var e in Limits) if(IsMeasured(e.Key)&&Amount(e.Key)>=e.Value) reached++;
                Metric(22,"USTAWIONE LIMITY",Limits.Count.ToString(),UiGold);
                Metric(352,"OSIĄGNIĘTE LIMITY",stockValid&&ready&&enabled.Value?reached.ToString():"—",UiAmber);
                Metric(682,"SKRZYNIE W CACHE",stockValid?chestStock.Count.ToString():"—",UiText);
                if(!ready||!stockValid) {
                    Frame(22,154,980,460,UiSurface);
                    Text(40,175,944,34,!ready?"Mod nie kontroluje produkcji":"Wczytaj zapis gry jednoosobowej",panelHeading,UiAmber);
                    Text(40,218,944,70,!ready?"Sprawdź BepInEx/LogOutput.log. Nie można potwierdzić zgodności moda z grą.":"Po wczytaniu świata wyświetlą się produkty i zapisane limity.",panelWrap,UiMuted);
                    Text(40,290,944,50,info,panelWrap,UiText);
                    if(Button(40,365,160,36,"Odśwież dane")) {RefreshPanelData(true);panelDirty=true;}
                    DrawPanelFooter();
                    return;
                }
                Frame(22,154,400,478,UiSurface);
                Frame(432,154,570,478,UiSurface);
                Text(34,164,376,25,onlyLimits?"Produkty z limitem":showCatalog?"Katalog produktów":"Produkty w skrzyniach",panelHeading,UiText);
                string newSearch=Field(34,195,320,34,search,"gsm_search",100);
                if(newSearch!=search) {search=newSearch;ResetPanelFilter();}
                if(search.Length==0 && GUI.GetNameOfFocusedControl()!="gsm_search")
                    Text(46,195,296,34,"Szukaj nazwy lub ID...",panelText,UiMuted);
                if(Button(360,195,50,34,"X")) {search="";ResetPanelFilter();}
                if(Button(34,236,120,30,"Wszystkie",false,!onlyLimits&&!showCatalog)) SetPanelTab(false,false);
                if(Button(162,236,120,30,"Z limitem",false,onlyLimits)) SetPanelTab(true,false);
                if(Button(290,236,120,30,"Katalog",false,showCatalog)) SetPanelTab(false,true);
                if(Button(34,271,184,25,(showVariants?"[x] ":"[ ] ")+"Osobne jakości")) {
                    showVariants=!showVariants; ResetPanelFilter();
                }
                if(onlyLimits||showCatalog) {
                    if(Button(226,271,184,25,(onlyStock?"[x] ":"[ ] ")+"Tylko w zapasie")) {
                        onlyStock=!onlyStock; ResetPanelFilter();
                    }
                } else Text(230,271,176,25,"[x] Tylko w zapasie",panelSmall,UiMuted);
                if(Button(34,300,90,26,"Ilość ↓",false,panelSort=="AmountDesc")) SetPanelSort("AmountDesc");
                if(Button(129,300,90,26,"Ilość ↑",false,panelSort=="AmountAsc")) SetPanelSort("AmountAsc");
                if(Button(224,300,90,26,"A–Z",false,panelSort=="NameAsc")) SetPanelSort("NameAsc");
                if(Button(319,300,91,26,"Z–A",false,panelSort=="NameDesc")) SetPanelSort("NameDesc");
                EnsurePanelItems();
                int pages=Math.Max(1,(panelItems.Count+ListRows-1)/ListRows);
                if(Event.current.type==EventType.ScrollWheel && PanelRect(34,330,376,259).Contains(Event.current.mousePosition)) {
                    if(Event.current.delta.y!=0) SelectPanelPage(page+(Event.current.delta.y>0?1:-1));
                    Event.current.Use();
                }
                for(int i=0;i<ListRows;i++) {
                    int index=page*ListRows+i;
                    if(index>=panelItems.Count) break;
                    DrawProductButton(panelItems[index],330+i*37);
                }
                if(panelItems.Count==0) Text(42,346,360,52,!PanelStockReady&&(onlyStock||(!onlyLimits&&!showCatalog))?"Oczekiwanie na zawartość skrzyń...":"Brak produktów dla wybranego filtra.",panelWrap,UiMuted);
                if(Button(34,590,44,30,"<")&&page>0) SelectPanelPage(page-1);
                if(Button(366,590,44,30,">")&&page+1<pages) SelectPanelPage(page+1);
                Text(90,590,262,30,(page+1)+" / "+pages+"  •  "+panelItems.Count+" pozycji",panelText,UiMuted);
                DrawProductDetails();
                DrawPanelFooter();
            } finally { GUI.color=previousColor; GUI.contentColor=previousContent; GUI.enabled=previousEnabled; }
        }
        private void DrawPanelFooter()
        {
            Text(23,639,685,18,"W skrzyniach: "+(PanelStockReady?panelStock.Count.ToString():"—")+" ID  •  Limity: "+trackedItems.Count+" ID  •  Bez transportu",panelSmall,UiMuted);
            Text(23,657,685,18,String.IsNullOrEmpty(info)?"Rozmiar: przeciągnij prawy dolny róg lub użyj − / +.":info,panelSmall,UiMuted);
            if(Button(720,641,120,29,"Odśwież")) {RefreshPanelData(true);panelDirty=true;}
            if(Button(847,641,34,29,"-")) ChangePanelScale(panelScale-0.1f,true);
            if(Button(887,641,34,29,"+")) ChangePanelScale(panelScale+0.1f,true);
            if(Button(927,641,66,29,"Reset")) ChangePanelScale(1.15f,true);
            DrawResizeGrip();
        }
        private void DrawProductButton(string key,float y)
        {
            bool selected=String.Equals(key,selectedProduct,StringComparison.Ordinal);
            Rect r=PanelRect(34,y,376,36);
            Color bg=selected?UiSelected:UiField;
            if(r.Contains(Event.current.mousePosition)) bg=Color.Lerp(bg,Color.white,0.08f);
            Block(34,y,376,36,bg);
            if(selected) Block(34,y,3,36,UiGold);
            if(GUI.Button(r,GUIContent.none,GUIStyle.none)) {
                selectedProduct=key; GUI.FocusControl("");
            }
            Color stateColor; string state=StatusFor(key,out stateColor);
            string measured=PanelMeasured(key)?PanelAmount(key).ToString():"—";
            int cap; bool own=Limits.TryGetValue(key,out cap);
            string summary=own?measured+" / "+cap:measured;
            Text(44,y+2,235,20,Label(key),panelText,UiText);
            Text(44,y+21,235,15,key,panelSmall,UiMuted);
            Text(283,y+1,117,20,summary,panelRight,UiText);
            Text(282,y+20,118,15,state,panelSmallRight,stateColor);
        }
        private void DrawProductDetails()
        {
            string key=selectedProduct;
            if(key==null) {
                Text(450,169,534,32,"Wybierz produkt",panelHeading,UiText);
                Text(450,215,534,60,"Znajdź produkt po nazwie lub ID, aby ustawić maksymalny zapas w skrzyniach.",panelWrap,UiMuted);
                return;
            }
            int cap; bool own=Limits.TryGetValue(key,out cap);
            bool measured=PanelMeasured(key);
            long count=measured?PanelAmount(key):0;
            string effective=EffectiveLimitKey(key);
            Color stateColor; string state=StatusFor(key,out stateColor);
            Text(450,163,534,30,Label(key),panelHeading,UiText);
            Text(450,194,534,20,key,panelSmall,UiMuted);
            Text(450,221,534,26,state,panelHeading,stateColor);
            Frame(450,255,262,83,UiField); Frame(722,255,262,83,UiField);
            Text(462,263,238,20,"ZAPAS W SKRZYNIACH",panelSmall,UiMuted);
            Text(462,286,238,44,measured?count.ToString():"—",panelNumber,UiText);
            Text(734,263,238,20,"LIMIT TEJ POZYCJI",panelSmall,UiMuted);
            Text(734,286,238,44,own?cap.ToString():"Bez limitu",panelHeading,UiGold);
            Block(450,351,534,8,UiLine);
            if(own&&measured) {
                float ratio=cap==0?1f:Mathf.Clamp01((float)count/cap);
                if(ratio>0) Block(450,351,534*ratio,8,count>=cap?UiAmber:UiGreen);
            }
            string note;
            if(effective!=null && !String.Equals(effective,key,StringComparison.Ordinal))
                note="Obowiązuje też wspólny limit grupy: "+(PanelMeasured(effective)?PanelAmount(effective).ToString():"—")+" / "+Limits[effective]+".";
            else if(own&&!measured) note="Zapas zostanie przeliczony przy następnej aktualizacji cache.";
            else if(own) note="Pozostało miejsca do limitu: "+Math.Max(0L,(long)cap-count)+" szt.";
            else note="Zapas jest widoczny w F6; produkcja nie ma osobnego limitu.";
            if(own && GroupKey(key)!=null && !String.Equals(GroupKey(key),key,StringComparison.Ordinal) && Limits.ContainsKey(GroupKey(key)))
                note="Obowiązuje również limit grupy jakości: "+(PanelMeasured(GroupKey(key))?PanelAmount(GroupKey(key)).ToString():"—")+" / "+Limits[GroupKey(key)]+".";
            Text(450,366,534,32,note,panelWrap,UiMuted);
            Text(450,401,534,24,"Maksymalny zapas",panelHeading,UiText);
            string draft;
            if(!drafts.TryGetValue(key,out draft)) draft=own?cap.ToString():"";
            string edited=Field(450,430,330,38,draft,"gsm_limit",12);
            if(edited!=draft) {draft=edited; drafts[key]=draft;}
            if(Button(792,430,192,38,"Zapisz limit",true)) {
                int n;
                if(Int32.TryParse(draft,out n)&&n>=-1) CommitPanelLimit(key,n);
                else info="Wpisz liczbę całkowitą od 0 do 2147483647 (lub -1).";
            }
            Text(450,479,534,22,"Szybkie wartości  •  następnie kliknij Zapisz limit",panelSmall,UiMuted);
            for(int i=0;i<PanelPresets.Length;i++) {
                int n=PanelPresets[i];
                if(Button(450+(i%3)*182,504+(i/3)*36,170,31,n==0?"STOP (0)":n.ToString())) {
                    drafts[key]=n.ToString();
                }
            }
            if(Button(450,586,534,32,"Usuń limit tej pozycji")) CommitPanelLimit(key,-1);
        }
        private void CommitPanelLimit(string key,int cap)
        {
            int old; bool had=Limits.TryGetValue(key,out old);
            if(cap<0) {
                if(!had) { drafts.Remove(key); info="Ta pozycja nie ma osobnego limitu."; return; }
                Limits.Remove(key);
            } else {
                if(had&&old==cap) {drafts.Remove(key);info="Limit bez zmian.";return;}
                Limits[key]=cap;
            }
            drafts.Remove(key);
            SaveLimits(); panelDirty=true;
        }
    }

    internal static class Hooks
    {
        public static void AfterStartStatus(object __instance,object __0,ref CraftStatus __result)
        {
            Plugin p=Plugin.Me; if(p==null||__result!=CraftStatus.OK) return;
            try {
                if(!p.ShouldGuard()||R.Bool(R.Get(__0,"IsStarted"))||!p.ZombieWorker(__instance,__0)) return;
                object wgo=R.Get(__instance,"CraftableObject");
                if(p.WouldBlock(p.CraftPotential(__0,wgo),true)) __result=CraftStatus.NotEnoughSpaceInMultiInventory;
            } catch(Exception ex) { p.Warn("Craft start",ex); }
        }
        public static bool BeforePreFinish(object __instance,float __0)
        {
            Plugin p=Plugin.Me; if(p==null) return true;
            try {
                if(!p.ShouldGuard()||!R.Bool(R.Get(__instance,"HasPreFinishUpdate"))||R.Bool(R.Get(__instance,"IsPreFinishHeld"))) return true;
                if(R.Bool(R.Call(__instance,"IsWorkPausedByMove",Type.EmptyTypes))) return true;
                object element=R.Get(__instance,"CurrentCraftElement");
                if(element==null||!p.ZombieWorker(__instance,element)) return true;
                // Only intervene at the exact moment the native code would roll the output.
                float timer=Convert.ToSingle(R.Get(__instance,"finishHeldTimer"));
                if(timer+__0<0.59999f) return true;
                object wgo=R.Get(__instance,"CraftableObject");
                // Do not roll or alter output for recipes without a configured limit.
                if(p.CraftPotential(element,wgo).Count==0) return true;
                if(!R.Bool(R.Get(element,"isFinishOutputUpdated"))) {
                    R.Call(element,"BindCraftable",new[]{R.Type("ICraftable")},wgo);
                    R.Call(element,"UpdateActualOutputBeforeFinish",Type.EmptyTypes);
                }
                // Check the rolled batch using the chest cache (dirty chests refreshed on demand).
                return !p.WouldBlock(p.ExactCraft(element),false);
            } catch(Exception ex) { p.Warn("Craft completion",ex); return true; }
        }
        public static void AfterPlantOrder(object __instance,ref bool __result)
        {
            Plugin p=Plugin.Me; if(p==null||!__result) return;
            try { if(p.GardenLimitsEnabled&&p.ShouldGuard()&&p.WouldBlock(p.Plant(__instance),true)) __result=false; } catch(Exception ex) {p.Warn("Garden planting",ex);}
        }
        public static void AfterGatherOrder(object __instance,ref bool __result)
        {
            Plugin p=Plugin.Me; if(p==null||!__result) return;
            try {
                if(!p.GardenLimitsEnabled||!p.ShouldGuard()) return;
                object field=R.Get(__instance,"TargetWgoData");
                if(p.GatherBlocked(field)) __result=false;
            } catch(Exception ex){p.Warn("Garden order",ex);}
        }
        public static bool BeforeHarvestHit(object __instance,object __0)
        {
            Plugin p=Plugin.Me; if(p==null) return true;
            try {
                if(!p.GardenLimitsEnabled||!p.ShouldGuard()) return true;
                object zombie=R.Get(__instance,"Zombie"), wgo=R.Get(__instance,"WgoData");
                if(zombie==null||wgo==null||Convert.ToString(R.Get(zombie,"ZombieType"))!="Gardener") return true;
                return p.HarvestHitAllowed(wgo);
            } catch(Exception ex){p.Warn("Garden harvest",ex);return true;}
        }
        public static bool BeforeFishingFinish(object __instance)
        {
            Plugin p=Plugin.Me; if(p==null) return true;
            try {
                if(!p.ShouldGuard()) return true;
                string fishId=Convert.ToString(R.Get(__instance,"fisherFishingDefId"));
                if(String.IsNullOrEmpty(fishId)) return true;
                object balance=R.Static("GameBalance","Me");
                foreach(object def in R.Many(R.Get(balance,"zombieFishingDefs"))) if(R.Id(def)==fishId) {
                    string id=Convert.ToString(R.Get(def,"resultItemId"));
                    if(!p.HasLimitFor(id)) return true;
                    var output=new Dictionary<string,long>(); Plugin.Add(output,id,1);
                    return !p.WouldBlock(output,false);
                }
            } catch(Exception ex) {p.Warn("Fishing",ex);}
            return true;
        }
        public static void AfterChestChanged(Inventory __instance,List<Item> __0)
        {
            Plugin p=Plugin.Me; if(p==null) return;
            try { p.ChestChanged(__instance,__0); } catch(Exception ex) { p.Warn("Chest cache event",ex); }
        }
    }

    internal sealed class PatchSpec
    {
        private readonly string type,name,returnType,hook; private readonly bool prefix; private readonly string[] parameters;
        private MethodInfo target,patch;
        internal PatchSpec(string type,string name,string returnType,string hook,bool prefix,params string[] parameters){this.type=type;this.name=name;this.returnType=returnType;this.hook=hook;this.prefix=prefix;this.parameters=parameters;}
        internal void Resolve(){target=R.Method(R.Type(type),name,parameters.Select(R.Type).ToArray()); if(target==null||target.ReturnType!=R.Type(returnType))throw new MissingMethodException(type,name); patch=typeof(Hooks).GetMethod(hook,BindingFlags.Static|BindingFlags.Public);if(patch==null)throw new MissingMethodException(hook);}
        internal void Apply(Harmony h){var hm=new HarmonyMethod(patch);h.Patch(target,prefix?hm:null,prefix?null:hm);}
    }
    internal static class R
    {
        private static readonly Assembly Game=typeof(CraftStatus).Assembly;
        private static readonly Dictionary<string,Type> Types=new Dictionary<string,Type>();
        private static readonly Dictionary<string,MemberInfo> Members=new Dictionary<string,MemberInfo>();
        private static readonly Dictionary<string,MethodInfo> Methods=new Dictionary<string,MethodInfo>();
        private const BindingFlags Flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static|BindingFlags.DeclaredOnly;
        internal static Type Type(string name){if(name=="List<Item>")return typeof(List<Item>);Type t;if(Types.TryGetValue(name,out t))return t;t=Game.GetType(name,false)??System.Type.GetType(name,false);if(t==null)throw new TypeLoadException(name);Types[name]=t;return t;}
        internal static MemberInfo Member(Type t,string name){string key=t.AssemblyQualifiedName+"|"+name;MemberInfo m;if(Members.TryGetValue(key,out m))return m;for(Type c=t;c!=null;c=c.BaseType){m=c.GetProperty(name,Flags);if(m==null)m=c.GetField(name,Flags);if(m!=null)break;}Members[key]=m;return m;}
        internal static MethodInfo Method(Type t,string name,Type[] args){string key=t.AssemblyQualifiedName+"|"+name+"|"+String.Join(",",args.Select(a=>a.AssemblyQualifiedName).ToArray());MethodInfo m;if(Methods.TryGetValue(key,out m))return m;for(Type c=t;c!=null;c=c.BaseType){m=c.GetMethod(name,Flags,null,args,null);if(m!=null)break;}Methods[key]=m;return m;}
        internal static object Get(object obj,string name){if(obj==null)return null;return Read(Member(obj.GetType(),name),obj);}
        internal static object GetStatic(Type t,string name){return Read(Member(t,name),null);}
        internal static object Static(string type,string name){return GetStatic(Type(type),name);}
        private static object Read(MemberInfo m,object obj){var p=m as PropertyInfo;if(p!=null)return p.GetValue(obj,null);var f=m as FieldInfo;return f==null?null:f.GetValue(obj);}
        internal static object Call(object obj,string name,Type[] args,params object[] values){if(obj==null)return null;MethodInfo m=Method(obj.GetType(),name,args);if(m==null)throw new MissingMethodException(obj.GetType().FullName,name);return m.Invoke(obj,values);}
        internal static bool Is(object obj,string type){return obj!=null&&Type(type).IsInstanceOfType(obj);}
        internal static bool Bool(object o){return o is bool&&(bool)o;}
        internal static int Num(object o){return o==null?0:Convert.ToInt32(o);}
        internal static string Id(object o){return Convert.ToString(Get(o,"id"))??"";}
        internal static IEnumerable<object> Many(object o){var e=o as IEnumerable;if(e!=null)foreach(object x in e)if(x!=null)yield return x;}
    }
    internal sealed class ReferenceComparer:IEqualityComparer<object>
    {
        internal static readonly ReferenceComparer Instance=new ReferenceComparer();
        public new bool Equals(object a,object b){return ReferenceEquals(a,b);}
        public int GetHashCode(object a){return RuntimeHelpers.GetHashCode(a);}
    }
}

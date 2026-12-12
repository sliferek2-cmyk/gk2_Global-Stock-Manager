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
    [BepInPlugin("pl.gk2.globalstockmanager", "Global Stock Manager", "0.1.1")]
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
        private ConfigEntry<bool> enabled;
        private ConfigEntry<KeyCode> hotkey;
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
            hotkey = Config.Bind("General", "OpenKey", KeyCode.F6, "Open/close Global Stock Manager.");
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
                Logger.LogInfo("Global Stock Manager 0.1.1: chest-index cache enabled; 8 hook points. F6 opens the panel.");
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
            Stock.Clear(); chestStock.Clear(); dirtyChests.Clear(); trackedItems.Clear();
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
                    Stock.Clear(); chestStock.Clear(); dirtyChests.Clear();
                    nextIndex=now+IndexInterval; nextReconcile=now+ReconcileInterval; stockValid=true; return true;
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
            foreach(var e in combined) {
                if(Amount(e.Key)+(thresholdOnly?1:e.Value)>Limits[e.Key]) return true;
            }
            return false;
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
                string crop=seed.Substring(0,pos);
                string key=GroupKey(crop);
                AddLimited(result,key??crop,1);
                // Some seed names have a quality suffix. The shared crop group is authoritative.
            }
            return result;
        }
        internal bool ZombieWorker(object component,object element)
        {
            object craftable=R.Get(component,"CraftableObject");
            object worker=R.Get(R.Get(element,"ParamsData"),"WorkerForParams")??R.Get(craftable,"CraftableAttachedWorker");
            return R.Is(worker,"ZombieWgoData");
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
        private void Update()
        {
            try {
                if(KeyPressed()) { open=!open; if(open) { page=0; Scan(true); } }
                if(open) Scan(false);
            } catch(Exception ex) { Warn("Update",ex); stockValid=false; }
        }
        private void OnGUI()
        {
            if(!open) return;
            try {
                float w=Math.Min(1000f,Screen.width-32f), h=Math.Min(740f,Screen.height-32f);
                if(w<300 || h<200) return;
                GUI.Window(0x474B32,new Rect((Screen.width-w)/2f,(Screen.height-h)/2f,w,h),DrawWindow,"Global Stock Manager | F6 | v0.1.1");
            } catch(Exception ex) { Warn("GUI",ex); open=false; }
        }
        private void DrawWindow(int id)
        {
            GUILayout.BeginHorizontal();
            bool en=GUILayout.Toggle(enabled.Value," Limity aktywne"); if(en!=enabled.Value) { enabled.Value=en; Config.Save(); }
            GUILayout.FlexibleSpace(); if(GUILayout.Button("Odśwież",GUILayout.Width(90))) Scan(true);
            if(GUILayout.Button("Zamknij",GUILayout.Width(90))) open=false;
            GUILayout.EndHorizontal();
            if(!ready) GUILayout.Label("Błąd zgodności: modyfikacja nie kontroluje produkcji.");
            if(!stockValid) { GUILayout.Label("Wczytaj zapis gry jednoosobowej, aby zobaczyć produkty i zapasy."); GUILayout.Label(info); return; }
            GUILayout.Label("Skrzynie: "+chestStock.Count+" | Liczone ID: "+trackedItems.Count+" | Limity: "+Limits.Count+" | -1 = bez limitu; 0 = STOP");
            GUILayout.Label("Tylko skrzynie i produkty z limitem. Brak zapasu dla pozostałych (—). Nie liczymy transportu, stanowisk ani ekwipunku.");
            GUILayout.BeginHorizontal(); GUILayout.Label("Szukaj:",GUILayout.Width(50));
            string s=GUILayout.TextField(search); if(s!=search) { search=s; page=0; scroll=Vector2.zero; }
            bool l=GUILayout.Toggle(onlyLimits," Tylko limity"); if(l!=onlyLimits) { onlyLimits=l; page=0; }
            bool st=GUILayout.Toggle(onlyStock," Tylko w zapasie"); if(st!=onlyStock) { onlyStock=st; page=0; }
            bool v=GUILayout.Toggle(showVariants," Osobne jakości"); if(v!=showVariants) { showVariants=v; page=0; }
            GUILayout.EndHorizontal();
            var keys=new HashSet<string>(Groups.Keys,StringComparer.Ordinal);
            foreach(string k in Definitions.Keys) if(showVariants||!GroupFor.ContainsKey(k)||Limits.ContainsKey(k)) keys.Add(k);
            foreach(string k in Limits.Keys) keys.Add(k);
            string query=search.Trim();
            var filtered=keys.Where(k=>(!onlyLimits||Limits.ContainsKey(k))&&(!onlyStock||(IsMeasured(k)&&Amount(k)>0))&&(query.Length==0||k.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0||Label(k).IndexOf(query,StringComparison.CurrentCultureIgnoreCase)>=0)).OrderBy(k=>Label(k),StringComparer.CurrentCultureIgnoreCase).ThenBy(k=>k,StringComparer.Ordinal).ToList();
            int pages=Math.Max(1,(filtered.Count+PageSize-1)/PageSize); page=Math.Min(page,pages-1);
            GUILayout.BeginHorizontal(); if(GUILayout.Button("<",GUILayout.Width(40))&&page>0){page--;scroll=Vector2.zero;}
            GUILayout.Label("Strona "+(page+1)+" / "+pages+" ("+filtered.Count+")"); GUILayout.FlexibleSpace();
            if(GUILayout.Button(">",GUILayout.Width(40))&&page+1<pages){page++;scroll=Vector2.zero;} GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal(); GUILayout.Label("Produkt / identyfikator",GUILayout.MinWidth(240)); GUILayout.Label("Zapas",GUILayout.Width(75)); GUILayout.Label("Limit",GUILayout.Width(70)); GUILayout.Label("Stan",GUILayout.Width(100)); GUILayout.Space(124); GUILayout.EndHorizontal();
            scroll=GUILayout.BeginScrollView(scroll);
            foreach(string key in filtered.Skip(page*PageSize).Take(PageSize)) DrawRow(key);
            GUILayout.EndScrollView();
            GUILayout.Label("STOP = osiągnięty limit. Pełna partia może czekać, gdy nie mieści się w limicie.");
            GUILayout.Label(info);
        }
        private void DrawRow(string key)
        {
            int cap; bool has=Limits.TryGetValue(key,out cap); long count=Amount(key);
            string draft; if(!drafts.TryGetValue(key,out draft)) draft=has?cap.ToString():"-1";
            GUILayout.BeginHorizontal(GUI.skin.box);
            GUILayout.BeginVertical(GUILayout.MinWidth(220)); GUILayout.Label(Label(key)); GUILayout.Label(key); GUILayout.EndVertical();
            GUILayout.Label(IsMeasured(key)?count.ToString():"—",GUILayout.Width(75));
            draft=GUILayout.TextField(draft,12,GUILayout.Width(70)); drafts[key]=draft;
            Color old=GUI.contentColor;
            if(!enabled.Value || !has) GUI.contentColor=Color.gray; else if(count>=cap) GUI.contentColor=new Color(1f,0.65f,0.25f); else GUI.contentColor=new Color(0.55f,1f,0.6f);
            GUILayout.Label(!enabled.Value?"WYŁ":!has?"Bez limitu":count>=cap?"STOP":"PRACA",GUILayout.Width(100)); GUI.contentColor=old;
            if(GUILayout.Button("Ustaw",GUILayout.Width(58))) {
                int n; if(Int32.TryParse(draft,out n)&&n>=-1) { if(n==-1) Limits.Remove(key); else Limits[key]=n; drafts.Remove(key); SaveLimits(); } else info="Wpisz liczbę całkowitą >= -1.";
            }
            if(GUILayout.Button("Wyłącz",GUILayout.Width(62))) { Limits.Remove(key); drafts.Remove(key); SaveLimits(); }
            GUILayout.EndHorizontal();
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
            try { if(p.ShouldGuard()&&p.WouldBlock(p.Plant(__instance),true)) __result=false; } catch(Exception ex) {p.Warn("Garden planting",ex);}
        }
        public static void AfterGatherOrder(object __instance,ref bool __result)
        {
            Plugin p=Plugin.Me; if(p==null||!__result) return;
            try { if(p.ShouldGuard()&&p.WouldBlock(p.Harvest(R.Get(__instance,"TargetWgoData"),false),true)) __result=false; } catch(Exception ex){p.Warn("Garden order",ex);}
        }
        public static bool BeforeHarvestHit(object __instance,object __0)
        {
            Plugin p=Plugin.Me; if(p==null) return true;
            try {
                if(!p.ShouldGuard()) return true;
                object zombie=R.Get(__instance,"Zombie"), wgo=R.Get(__instance,"WgoData");
                if(zombie==null||wgo==null||Convert.ToString(R.Get(zombie,"ZombieType"))!="Gardener") return true;
                // Check at every native tool strike (not every frame). Other zombie jobs and manual work untouched.
                return !p.WouldBlock(p.Harvest(wgo,true),false);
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

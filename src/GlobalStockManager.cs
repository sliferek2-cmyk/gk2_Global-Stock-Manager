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
    [BepInPlugin("pl.gk2.globalstockmanager", "Global Stock Manager", "0.1.0")]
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
        private int page, objectsCount, sceneCount;
        private float nextScan, nextCatalog;
        private object scannedWorld, catalogBalance;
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
                    new PatchSpec("CraftComponent", "PreFinishUpdate", "System.Void", "AfterPreFinish", false, "System.Single"),
                    new PatchSpec("PlantOrder", "CanBeTakenBy", "System.Boolean", "AfterPlantOrder", false, "ZombieWgoData"),
                    new PatchSpec("GatherOrder", "CanBeTakenBy", "System.Boolean", "AfterGatherOrder", false, "ZombieWgoData"),
                    new PatchSpec("ZombieHPActivity", "UseTool", "System.Void", "BeforeHarvestHit", true, "Item", "System.Int32"),
                    new PatchSpec("ZombieHPActivity", "UseTool", "System.Void", "AfterHarvestHit", false, "Item", "System.Int32"),
                    new PatchSpec("ZombieWgoData", "FisherFinishFishing", "System.Void", "BeforeFishingFinish", true),
                    new PatchSpec("ZombieWgoData", "FisherFinishFishing", "System.Void", "AfterFishingFinish", false)
                };
                foreach (var t in targets) t.Resolve();
                // Critical fields/properties required by the stock scanner and completion guard.
                string[] checks = { "WorldData.gameSceneDataList", "GameSceneData.wgoDataList", "GameSceneData.droppedItems", "GameSceneData.queuedDrops", "WgoData.inventory", "WgoData.craftInventory", "Item.inventory", "Item.Count", "Inventory.Data", "GameBalance.itemDefs", "GameBalance.starGroupItemsCache", "CraftComponent.finishHeldTimer", "CraftElementBase.PreOutputItems", "CraftElementBase.PreToWgoOnFinishItems", "CraftElementBase.isFinishOutputUpdated", "CraftComponent.HasPreFinishUpdate", "CraftComponent.IsPreFinishHeld", "ZombieHPActivity.WgoData", "ZombieWgoData.fisherFishingDefId" };
                foreach (string check in checks) { int i=check.IndexOf('.'); if (R.Member(R.Type(check.Substring(0,i)),check.Substring(i+1))==null) throw new MissingMemberException(check); }
                foreach (var t in targets) t.Apply(harmony);
                ready = true;
                Logger.LogInfo("Global Stock Manager 0.1.0: 6 hook points installed. F6 opens the panel.");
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
            if(ReferenceEquals(catalogBalance,balance) && Definitions.Count>0 && Time.realtimeSinceStartup<nextCatalog) return true;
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
            catalogBalance=balance; nextCatalog=Time.realtimeSinceStartup+30f;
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
        internal bool Scan(bool force)
        {
            object world=World();
            if(world==null) { stockValid=false; scannedWorld=null; Stock.Clear(); return false; }
            if(!force && stockValid && ReferenceEquals(world,scannedWorld) && Time.realtimeSinceStartup<nextScan) return true;
            if(!EnsureCatalog()) return false;
            var next=new Dictionary<string,long>(StringComparer.Ordinal);
            var seen=new HashSet<object>(ReferenceComparer.Instance);
            var seenWgos=new HashSet<object>(ReferenceComparer.Instance);
            int sc=0, wc=0;
            foreach(object scene in R.Many(R.Get(world,"gameSceneDataList"))) {
                if(scene==null) continue; sc++;
                foreach(object wgo in R.Many(R.Get(scene,"wgoDataList"))) {
                    if(wgo==null || !seenWgos.Add(wgo)) continue; wc++;
                    // A standing crop is not warehouse stock. Its contents are checked at harvest.
                    object def=R.Get(wgo,"Definition");
                    bool garden=IsStandingCrop(wgo,def);
                    if(!garden) {
                        AddInventory(R.Get(wgo,"inventory"),next,seen);
                        AddInventory(R.Get(wgo,"craftInventory"),next,seen);
                    }
                    if(R.Is(wgo,"ZombieWgoData")) {
                        foreach(string f in new[]{"porterInventory","gardenerCargoInventory","fisherCargoInventory"}) AddInventory(R.Get(wgo,f),next,seen);
                        foreach(string f in new[]{"caretakerPortableItem","gardenerPortableItem","conveyorTransporterPortableItem","zombieItem"}) AddItem(R.Get(wgo,f),next,seen,true);
                    }
                }
                foreach(string f in new[]{"droppedItems","queuedDrops"}) foreach(object drop in R.Many(R.Get(scene,f))) AddItem(R.Get(drop,"Item"),next,seen,true);
            }
            object player=R.Static("MainGame","PlayerData");
            AddInventory(R.Get(player,"Inventory"),next,seen);
            AddInventory(R.Get(player,"toolBeltInventory"),next,seen);
            foreach(object item in R.Many(R.Get(player,"OverheadItems"))) AddItem(item,next,seen,true);
            Stock.Clear(); foreach(var e in next) Stock[e.Key]=e.Value;
            objectsCount=wc; sceneCount=sc; stockValid=sc>0; scannedWorld=world; nextScan=Time.realtimeSinceStartup+0.5f;
            return stockValid;
        }
        internal void Invalidate() { nextScan=0; }
        private static void AddInventory(object inv,Dictionary<string,long> target,HashSet<object> seen) { AddItem(R.Get(inv,"Data"),target,seen,false); }
        private static void AddItem(object item,Dictionary<string,long> target,HashSet<object> seen,bool countSelf)
        {
            if(item==null || !seen.Add(item)) return;
            if(countSelf && !R.Bool(R.Get(item,"IsEmpty"))) Add(target,R.Id(item),R.Num(R.Get(item,"Count")));
            foreach(object child in R.Many(R.Get(item,"inventory"))) AddItem(child,target,seen,true);
        }
        internal static void Add(Dictionary<string,long> target,string id,long quantity) {
            if(String.IsNullOrEmpty(id)||quantity<=0) return; long old; target.TryGetValue(id,out old); target[id]=old+quantity;
        }
        // Evaluate limits on exact item IDs and shared quality groups. Potential group output is conservative.
        internal bool WouldBlock(Dictionary<string,long> output,bool fresh,bool thresholdOnly)
        {
            if(!Active || output.Count==0) return false;
            var combined=new Dictionary<string,long>(StringComparer.Ordinal);
            foreach(var e in output) {
                long quantity=thresholdOnly?1:e.Value;
                if(e.Key.StartsWith(GroupPrefix,StringComparison.Ordinal)) {
                    Add(combined,e.Key,quantity);
                    List<string> members;
                    if(Groups.TryGetValue(e.Key,out members)) foreach(string m in members) Add(combined,m,quantity);
                } else {
                    Add(combined,e.Key,quantity);
                    string g=GroupKey(e.Key); if(g!=null) Add(combined,g,quantity);
                }
            }
            if(!combined.Keys.Any(k=>Limits.ContainsKey(k))) return false;
            // Avoid repeated full scans for a currently blocked job; check cached stock first.
            if(!Scan(false)) return false;
            foreach(var e in combined) {
                int cap;
                if(Limits.TryGetValue(e.Key,out cap) && Amount(e.Key)+(thresholdOnly?1:e.Value)>cap) return true;
            }
            if(fresh && Scan(true)) foreach(var e in combined) {
                int cap;
                if(Limits.TryGetValue(e.Key,out cap) && Amount(e.Key)+(thresholdOnly?1:e.Value)>cap) return true;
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
            return result;
        }
        internal Dictionary<string,long> ExactCraft(object element)
        {
            var result=new Dictionary<string,long>(StringComparer.Ordinal);
            bool custom=R.Bool(R.Get(element,"HasCustomCraftOutput"));
            if(custom) foreach(object item in R.Many(R.Get(element,"customCraftOutput"))) Add(result,R.Id(item),R.Num(R.Get(item,"Count")));
            else AddItemCounts(R.Get(element,"PreOutputItems"),result,false);
            AddItemCounts(R.Get(element,"PreToWgoOnFinishItems"),result,false);
            return result;
        }
        private static void AddItemCounts(object list,Dictionary<string,long> target,bool onlyPresence)
        {
            foreach(object item in R.Many(list)) Add(target,Convert.ToString(R.Get(item,"itemId")),onlyPresence?1:R.Num(R.Get(item,"count")));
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
                Add(result,key??crop,1);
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
                GUI.Window(0x474B32,new Rect((Screen.width-w)/2f,(Screen.height-h)/2f,w,h),DrawWindow,"Global Stock Manager | F6 | v0.1.0");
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
            GUILayout.Label("Globalny zapas: "+sceneCount+" scen, "+objectsCount+" obiektów | Aktywne limity: "+Limits.Count+" | -1 = bez limitu; 0 = STOP");
            GUILayout.Label("Zliczane: magazyny, stanowiska, ładunki zombie, ekwipunek gracza, przedmioty na ziemi.");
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
            var filtered=keys.Where(k=>(!onlyLimits||Limits.ContainsKey(k))&&(!onlyStock||Amount(k)>0)&&(query.Length==0||k.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0||Label(k).IndexOf(query,StringComparison.CurrentCultureIgnoreCase)>=0)).OrderBy(k=>Label(k),StringComparer.CurrentCultureIgnoreCase).ThenBy(k=>k,StringComparer.Ordinal).ToList();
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
            GUILayout.Label(count.ToString(),GUILayout.Width(75));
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
                if(p.WouldBlock(p.CraftPotential(__0,wgo),false,true)) __result=CraftStatus.NotEnoughSpaceInMultiInventory;
            } catch(Exception ex) { p.Warn("Craft start",ex); }
        }
        public static bool BeforePreFinish(object __instance,float __0,out bool __state)
        {
            __state=false;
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
                if(!R.Bool(R.Get(element,"isFinishOutputUpdated"))) {
                    R.Call(element,"BindCraftable",new[]{R.Type("ICraftable")},wgo);
                    R.Call(element,"UpdateActualOutputBeforeFinish",Type.EmptyTypes);
                }
                // Fresh global stock before publishing actual, already rolled batch. Never discard output.
                bool allowed=!p.WouldBlock(p.ExactCraft(element),true,false);
                __state=allowed; return allowed;
            } catch(Exception ex) { p.Warn("Craft completion",ex); return true; }
        }
        public static void AfterPreFinish(bool __state) { if(__state && Plugin.Me!=null) Plugin.Me.Invalidate(); }
        public static void AfterPlantOrder(object __instance,ref bool __result)
        {
            Plugin p=Plugin.Me; if(p==null||!__result) return;
            try { if(p.ShouldGuard()&&p.WouldBlock(p.Plant(__instance),false,true)) __result=false; } catch(Exception ex) {p.Warn("Garden planting",ex);}
        }
        public static void AfterGatherOrder(object __instance,ref bool __result)
        {
            Plugin p=Plugin.Me; if(p==null||!__result) return;
            try { if(p.ShouldGuard()&&p.WouldBlock(p.Harvest(R.Get(__instance,"TargetWgoData"),false),false,true)) __result=false; } catch(Exception ex){p.Warn("Garden order",ex);}
        }
        public static bool BeforeHarvestHit(object __instance,object __0,out bool __state)
        {
            __state=false;
            Plugin p=Plugin.Me; if(p==null) return true;
            try {
                if(!p.ShouldGuard()) return true;
                object zombie=R.Get(__instance,"Zombie"), wgo=R.Get(__instance,"WgoData");
                if(zombie==null||wgo==null||Convert.ToString(R.Get(zombie,"ZombieType"))!="Gardener") return true;
                // Check at every native tool strike (not every frame). Other zombie jobs and manual work untouched.
                bool allowed=!p.WouldBlock(p.Harvest(wgo,true),true,false);
                __state=allowed; return allowed;
            } catch(Exception ex){p.Warn("Garden harvest",ex);return true;}
        }
        public static void AfterHarvestHit(bool __state){ if(__state && Plugin.Me!=null) Plugin.Me.Invalidate(); }
        public static bool BeforeFishingFinish(object __instance,out bool __state)
        {
            __state=false;
            Plugin p=Plugin.Me; if(p==null) return true;
            try {
                if(!p.ShouldGuard()) return true;
                string fishId=Convert.ToString(R.Get(__instance,"fisherFishingDefId"));
                if(String.IsNullOrEmpty(fishId)) return true;
                object balance=R.Static("GameBalance","Me");
                foreach(object def in R.Many(R.Get(balance,"zombieFishingDefs"))) if(R.Id(def)==fishId) {
                    var output=new Dictionary<string,long>(); Plugin.Add(output,Convert.ToString(R.Get(def,"resultItemId")),1);
                    bool allowed=!p.WouldBlock(output,true,false);
                    __state=allowed; return allowed;
                }
            } catch(Exception ex) {p.Warn("Fishing",ex);}
            return true;
        }
        public static void AfterFishingFinish(bool __state){if(__state&&Plugin.Me!=null) Plugin.Me.Invalidate();}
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
        internal static Type Type(string name){Type t;if(Types.TryGetValue(name,out t))return t;t=Game.GetType(name,false)??System.Type.GetType(name,false);if(t==null)throw new TypeLoadException(name);Types[name]=t;return t;}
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

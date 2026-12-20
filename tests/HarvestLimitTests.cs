using System;
using System.Collections.Generic;
using GK2.GlobalStockManager;

internal static class HarvestLimitTests
{
    private static int assertions;

    /// <summary>Fail the executable on a policy regression.</summary>
    private static void Check(bool success,string label)
    {
        if(!success)throw new Exception("FAIL: "+label);
        assertions++;Console.WriteLine("OK: "+label);
    }

    /// <summary>Test exact limits, threshold vs full harvest, side outputs, group causes and log throttling.</summary>
    public static void Main()
    {
        var caps=new Dictionary<string,int>{{"flax",100},{"flax_seed",20},{"group:flax",150}};
        var amounts=new Dictionary<string,long>{{"flax",96},{"flax_seed",18},{"group:flax",140}};
        var crop=new Dictionary<string,long>{{"flax",5},{"flax_seed",2},{"group:flax",5}};
        Func<string,long> amount=key=>amounts[key];
        StockBlock reason;
        Check(!HarvestLimitPolicy.Find(crop,true,caps,amount,out reason),"order threshold allows 96/100");
        Check(HarvestLimitPolicy.Find(crop,false,caps,amount,out reason) && reason.Key=="flax" &&
            reason.Current==96 && reason.Incoming==5 && reason.Limit==100,"full harvest reveals 96 + 5 > 100");
        amounts["flax"]=95;
        Check(!HarvestLimitPolicy.Find(crop,false,caps,amount,out reason),"exact batch fits");
        amounts["flax_seed"]=20;
        Check(HarvestLimitPolicy.Find(crop,true,caps,amount,out reason) && reason.Key=="flax_seed","full seed byproduct blocks order even with flax below cap");
        Check(HarvestLimitPolicy.Find(crop,false,caps,amount,out reason) && reason.Key=="flax_seed" && reason.Incoming==2,"seed byproduct identifies exact predicted yield");
        amounts["flax_seed"]=18;amounts["group:flax"]=149;
        Check(HarvestLimitPolicy.Find(crop,false,caps,amount,out reason) && reason.Key=="group:flax","quality group limit is independent of exact item cap");
        amounts["group:flax"]=145;
        Check(!HarvestLimitPolicy.Find(crop,false,caps,amount,out reason),"all three outputs fit");
        amounts["flax"]=Int64.MaxValue;
        Check(HarvestLimitPolicy.Find(crop,false,caps,amount,out reason),"overflow safe");
        var gate=new HarvestLogGate();
        Check(gate.Allow("flax|zbior|flax",10f) && !gate.Allow("flax|zbior|flax",24.9f),"repeat denied diagnostic throttled");
        Check(gate.Allow("flax|zbior|flax_seed",11f) && gate.Allow("flax|zlecenie|flax",11f),"separate causes and stages not hidden");
        Check(gate.Allow("flax|zbior|flax",25f),"periodic reminder after 15s");
        gate.Clear();Check(gate.Allow("flax|zbior|flax",26f),"new world clears throttle");
        TestFlaxCycle();
        Console.WriteLine("PASS: "+assertions+" assertions");
    }

    /// <summary>Exercise the exact production policy for both native flax plot IDs and an entire simulated harvest.</summary>
    private static void TestFlaxCycle()
    {
        Check(GardenPolicy.IsFlaxPlot("garden_flax_ready") && GardenPolicy.IsFlaxPlot("garden_linum_ready") &&
            GardenPolicy.IsFlaxPlot("garden_linum_place") && GardenPolicy.IsFlaxPlot("vineyard_flax_ready"),"native flax aliases and stages");
        Check(!GardenPolicy.IsFlaxPlot(null) && !GardenPolicy.IsFlaxPlot("garden_flax_seed_ready") &&
            !GardenPolicy.IsFlaxPlot("garden_carrot_ready") && !GardenPolicy.IsFlaxPlot("flax"),"never broad-match seed, other crop or item ID as a plot");
        Check(GardenPolicy.StockCrop("linum")=="flax" && GardenPolicy.StockCrop("flax")=="flax" &&
            GardenPolicy.StockCrop("carrot")=="carrot","native planting alias resolves only to the same flax stock");
        Check(GardenPolicy.NativeFlax(true,"garden_linum_ready") && !GardenPolicy.NativeFlax(false,"garden_linum_ready") &&
            !GardenPolicy.NativeFlax(true,"garden_carrot_ready"),"legacy mode and other crops unchanged");
        Check(GardenPolicy.GuardCraft(false,true,false,"garden_linum_ready") &&
            !GardenPolicy.GuardCraft(false,true,true,"garden_carrot_ready") &&
            !GardenPolicy.GuardCraft(true,true,true,"garden_linum_place") &&
            GardenPolicy.GuardCraft(true,false,true,"garden_linum_place") &&
            GardenPolicy.GuardCraft(true,true,true,"garden_carrot_ready"),"agriculture isolation never disables ordinary crafter limits");
        var caps=new Dictionary<string,int>{{"flax",1000},{"flax_seed",934},{"carrot",100}};
        var stock=new Dictionary<string,long>{{"flax",0},{"flax_seed",934},{"carrot",100}};
        Func<string,long> amount=key=>stock[key];
        StockBlock reason;
        var output=GardenPolicy.FlaxOutput();
        Check(output.Count==1 && output["flax"]==1,"safe flax authorizes only the main product");
        Check(!HarvestLimitPolicy.Find(output,true,caps,amount,out reason),"user scenario: 0/1000 flax and capped seed byproduct permits order");
        Check(HarvestLimitPolicy.Find(new Dictionary<string,long>{{"flax",5},{"flax_seed",2}},true,caps,amount,out reason) &&
            reason.Key=="flax_seed","strict legacy mode reproduces byproduct deadlock");
        // Simulate native tool hits and delivery after one order accepted below the cap.
        stock["flax"]=999;
        Check(!HarvestLimitPolicy.Find(output,true,caps,amount,out reason),"999/1000 starts one full natural batch");
        int hits=0;
        for(int i=0;i<5;i++) if(GardenPolicy.NativeFlax(true,"garden_linum_ready")) hits++;
        if(hits==5) { stock["flax"]+=5;stock["flax_seed"]+=2; }
        Check(hits==5 && stock["flax"]==1004 && stock["flax_seed"]==936,"accepted harvest can finish all tool actions and deposit native batch");
        Check(HarvestLimitPolicy.Find(output,true,caps,amount,out reason) && reason.Key=="flax","subsequent order stops above cap");
        stock["flax"]=1000;
        Check(HarvestLimitPolicy.Find(output,true,caps,amount,out reason),"exactly 1000 stops next order");
        stock["flax"]=999;
        Check(!HarvestLimitPolicy.Find(output,true,caps,amount,out reason),"stock consumption resumes gathering");
        caps["flax"]=0;stock["flax"]=0;
        Check(HarvestLimitPolicy.Find(output,true,caps,amount,out reason),"STOP 0 still denies new flax orders");
        Check(HarvestLimitPolicy.Find(new Dictionary<string,long>{{"carrot",1}},true,caps,amount,out reason) && reason.Key=="carrot","unrelated crop still obeys its original cap");
    }
}

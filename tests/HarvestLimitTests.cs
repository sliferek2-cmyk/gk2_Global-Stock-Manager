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
        Console.WriteLine("PASS: "+assertions+" assertions");
    }
}

using System;
using System.Collections.Generic;

namespace GK2.GlobalStockManager
{
    /// <summary>Actual measured blocker, not a second or approximate inventory scan.</summary>
    internal struct StockBlock
    {
        internal string Key;
        internal long Current, Incoming;
        internal int Limit;
    }

    /// <summary>Keep the original strict production cap while exposing the precise failing item or quality group.</summary>
    internal static class HarvestLimitPolicy
    {
        /// <summary>Return the first exceeded cap from the same combined forecast used for the native decision.</summary>
        internal static bool Find(Dictionary<string,long> combined, bool thresholdOnly,
            Dictionary<string,int> caps, Func<string,long> amount, out StockBlock block)
        {
            block = new StockBlock();
            foreach (var e in combined)
            {
                int limit = caps[e.Key];
                long current = amount(e.Key), incoming = thresholdOnly ? 1 : e.Value;
                // Equivalent to current + incoming > limit for native nonnegative quantities, without overflow.
                if (current <= limit && incoming <= (long)limit - current) continue;
                block = new StockBlock { Key=e.Key, Current=current, Incoming=incoming, Limit=limit };
                return true;
            }
            return false;
        }
    }

    /// <summary>Decisions for the native flax cycle, separate from strict crafting and other crops.</summary>
    internal static class GardenPolicy
    {
        /// <summary>Identify the two flax aliases and the exact native plot stages; never match a seed or another crop.</summary>
        internal static bool IsFlaxPlot(string id)
        {
            if(String.IsNullOrEmpty(id)) return false;
            string crop;
            if(id.StartsWith("garden_",StringComparison.Ordinal)) crop=id.Substring(7);
            else if(id.StartsWith("vineyard_",StringComparison.Ordinal)) crop=id.Substring(9);
            else return false;
            if(crop.EndsWith("_place",StringComparison.Ordinal)) crop=crop.Substring(0,crop.Length-6);
            if(crop.EndsWith("_ready",StringComparison.Ordinal)) crop=crop.Substring(0,crop.Length-6);
            return crop=="flax" || crop=="linum";
        }

        /// <summary>Resolve the native linum plot/seed name to the actual stock item shown in F6.</summary>
        internal static string StockCrop(string crop) { return crop=="linum" ? "flax" : crop; }

        /// <summary>Use the actual main product, not random side outputs, to authorize a new flax harvest.</summary>
        internal static Dictionary<string,long> FlaxOutput()
        {
            return new Dictionary<string,long>(StringComparer.Ordinal) { { "flax",1L } };
        }

        /// <summary>When enabled, complete natural flax harvests without skipping individual HP tool strikes.</summary>
        internal static bool NativeFlax(bool safeFlax,string plotId) { return safeFlax && IsFlaxPlot(plotId); }

        /// <summary>Keep ordinary craft protection active even during a gardening isolation test.</summary>
        internal static bool GuardCraft(bool gardenLimits,bool safeFlax,bool gardener,string plotId)
        {
            return !gardener || (gardenLimits && !NativeFlax(safeFlax,plotId));
        }
    }

    /// <summary>Bound diagnostics to the first actual denial and one reminder every 15 seconds per crop/phase/item.</summary>
    internal sealed class HarvestLogGate
    {
        private readonly Dictionary<string,float> next = new Dictionary<string,float>(StringComparer.Ordinal);

        /// <summary>Clear per-session log throttles on a new stock world.</summary>
        internal void Clear() { next.Clear(); }

        /// <summary>Allow a diagnostic only when its key has no recent report.</summary>
        internal bool Allow(string key, float now)
        {
            float due;
            if (next.TryGetValue(key,out due) && now < due) return false;
            if (next.Count >= 256) next.Clear();
            next[key] = now + 15f; return true;
        }
    }
}

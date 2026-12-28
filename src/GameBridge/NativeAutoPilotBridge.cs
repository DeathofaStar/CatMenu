using System;
using CatMenu.Core;
using CatMenu.Diagnostics;
using TugOfWar.Battle;
using TugOfWar.Buildings;

namespace CatMenu.GameBridge
{
    /// <summary>
    /// Safe typed reflection bridge around Procession Engine's built-in AutoplayPolicy, PilotPolicy,
    /// YardPlan, SimPlace, and PeQa utilities discovered in Dump Set 7.
    /// </summary>
    public static class NativeAutoPilotBridge
    {
        public static bool IsNativeAutoplayAvailable => Il2Reflect.FindType("TugOfWar.Core.AutoplayPolicy") != null;
        public static bool IsNativePilotAvailable => Il2Reflect.FindType("TugOfWar.Core.PilotPolicy") != null;
        public static bool IsSimPlaceAvailable => Il2Reflect.FindType("TugOfWar.Battle.SimPlace") != null;

        public static bool ValidateSimPlacement(BattleController bc, BuildingDefinition def, int tileX, int tileY)
        {
            if (bc == null || def == null) return false;
            try
            {
                var simType = Il2Reflect.FindType("TugOfWar.Battle.SimPlace");
                if (simType != null)
                {
                    object res = Il2Reflect.CallStatic("TugOfWar.Battle.SimPlace", "CanPlace", bc, def, tileX, tileY)
                                 ?? Il2Reflect.CallStatic("TugOfWar.Battle.SimPlace", "Fits", bc, def, tileX, tileY);
                    if (res is bool b) return b;
                }
            }
            catch { }

            var yard = BattleBridge.CaptureYardSnapshot();
            return BattleBridge.FitsOnYard(yard, def, tileX, tileY, out _);
        }

        public static BridgeResult<string> QueryNativeYardPlanHint()
        {
            try
            {
                var yp = Il2Reflect.FindType("TugOfWar.UI.YardPlan");
                if (yp == null)
                    return BridgeResult<string>.Fail("YardPlan type not present in loaded assembly.", "ERR_NO_YARDPLAN");
                return BridgeResult<string>.Success(yp.FullName, "YardPlan reflection binding ready.");
            }
            catch (Exception e)
            {
                Plugin.LogWarn("QueryNativeYardPlanHint", e);
                return BridgeResult<string>.Fail(e.Message, "ERR_YARDPLAN");
            }
        }
    }
}

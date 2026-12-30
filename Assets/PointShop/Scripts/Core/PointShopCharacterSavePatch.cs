using Assets.PointShop.Scripts.Core;
using Assets.PointShop.Scripts.Systems;
using HarmonyLib;

namespace Assets.PointShop
{
    [HarmonyPatch(typeof(SaveManager), nameof(SaveManager.WriteCharacter), new System.Type[] { typeof(int) })]
    internal static class PointShopCharacterSavePatch
    {
        [HarmonyPostfix]
        private static void AfterCharacterSaved(int saveId)
        {
            PointSave.Ins.Save();
        }
    }
}

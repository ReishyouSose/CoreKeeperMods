using Assets.BuildingBlueprint.Scripts.UI;
using HarmonyLib;

namespace Assets.BuildingBlueprint.Scripts.Core
{
    // 可配置：存档界面 / 放置模式 / 筛选器打开时，滚轮不切换快捷栏物品
    [HarmonyPatch(typeof(PlayerController), "HandleHotBarSlotNavigation")]
    public static class HotbarScrollBlockPatch
    {
        private static bool Prefix()
        {
            var config = BuildingBlueprint.BlockHotbarScroll;
            if (config == null || !config.Value)
                return true;

            var ui = BlueprintUI.Ins;
            if (ui == null)
                return true;

            if (ui.SavesHandler != null && ui.SavesHandler.gameObject.activeInHierarchy)
                return false;
            if (ui.PlaceHanlder != null && ui.PlaceHanlder.gameObject.activeInHierarchy)
                return false;
            if (ui.SelectHandler != null && ui.SelectHandler.FilterContainer != null &&
                ui.SelectHandler.FilterContainer.activeInHierarchy)
                return false;

            return true;
        }
    }
}

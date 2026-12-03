using Assets.BuildingBlueprint.Scripts.Core;
using System.Collections.Generic;
using UnityEngine;
using static PugDatabase;

namespace Assets.BuildingBlueprint.Scripts.UI
{
    public class UIBuildingName : UIInputBox, IOverrideHoverMaterialVariation
    {
        private UIBuildingInfo info;
        private List<int> variations;
        private void Start()
        {
            info = GetComponentInParent<UIBuildingInfo>();
        }
        public override List<MaterialInfo> GetRequiredMaterials(bool isRepairing, bool isReinforcing)
        {
            // 列表里不分页：只显示到 tooltip 的行数上限
            return info.Info.GetTooltipMaterials(out variations, false);
        }
        public override List<TextAndFormatFields> GetHoverDescription()
        {
            var lines = new List<TextAndFormatFields>
            {
                new()
                {
                   text = "BuildingBlueprint/MaterialTipDesc",
                },
                new()
                {
                    text = info.Info.Description,
                    dontLocalize = true
                }
            };
            // 被行数上限截断的材料种类，纯数字不需要翻译
            int hidden = info.Info.HiddenTooltipCount;
            if (hidden > 0)
                lines.Add(new() { text = $"+{hidden} …", dontLocalize = true });
            return lines;
        }
        public override bool ShowRequiredMaterialsAmountNumberColor() => true;

        public int GetOverrideVariation(int index) => variations[index];
    }
}

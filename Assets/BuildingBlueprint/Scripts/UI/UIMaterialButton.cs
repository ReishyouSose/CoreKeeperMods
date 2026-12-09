using Assets.BuildingBlueprint.Scripts.Core;
using System.Collections.Generic;
using UnityEngine;
using static PugDatabase;

namespace Assets.BuildingBlueprint.Scripts.UI
{
    // 存档详情里的“材料”按钮：选中蓝图后，悬浮这里显示完整材料分页
    public class UIMaterialButton : ButtonUIElement, IOverrideHoverMaterialVariation
    {
        private SaveHandler handler;
        private List<int> variations = new();
        private int askedFrame = -1;

        private BuildingInfo Info => handler != null ? handler.Current : null;
        // 多选时 Current 仍然指向某个“主选中/锚点”条目，
        // 但材料按钮此时应该只显示提示，不能展示这个条目的材料。
        private bool CanShowMaterials => handler != null && handler.IsSingleEntrySelection;

        protected override void Awake()
        {
            base.Awake();
            handler = GetComponentInParent<SaveHandler>();
            if (handler == null)
                handler = BlueprintUI.Ins != null ? BlueprintUI.Ins.SavesHandler : null;
        }

        public override List<MaterialInfo> GetRequiredMaterials(bool isRepairing, bool isReinforcing)
        {
            var info = Info;
            if (info == null || !CanShowMaterials)
                return base.GetRequiredMaterials(isRepairing, isReinforcing);

            askedFrame = Time.frameCount;
            return info.GetTooltipMaterials(out variations, true);
        }
        public override TextAndFormatFields GetHoverTitle()
        {
            var info = Info;
            if (info == null || !CanShowMaterials)
                return base.GetHoverTitle();
            return new()
            {
                text = "BuildingBlueprint/MaterialTip"
            };
        }
        public override List<TextAndFormatFields> GetHoverDescription()
        {
            var info = Info;
            if (info == null || !CanShowMaterials)
                return base.GetHoverDescription();

            string page = info.TooltipPageLabel();
            if (page == null)
                return base.GetHoverDescription();
            return new List<TextAndFormatFields>
            {
                new() { text = page, dontLocalize = true }
            };
        }

        protected override void LateUpdate()
        {
            base.LateUpdate();
            var info = Info;
            if (info == null || !CanShowMaterials || Time.frameCount - askedFrame > 1)
                return;

            float scroll = Input.mouseScrollDelta.y;
            if (scroll == 0f)
                return;
            info.ScrollTooltipPage(scroll > 0f ? -1 : 1);
        }

        public int GetOverrideVariation(int index) =>
            variations != null && index >= 0 && index < variations.Count ? variations[index] : 0;
    }
}

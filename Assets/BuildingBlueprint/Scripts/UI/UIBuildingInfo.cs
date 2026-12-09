using Assets.BuildingBlueprint.Scripts.Core;
using Assets.BuildingBlueprint.Scripts.Enums;
using System.Collections.Generic;
using UnityEngine;
using static PugDatabase;

namespace Assets.BuildingBlueprint.Scripts.UI
{
    public class UIBuildingInfo : ButtonUIElement, IOverrideHoverMaterialVariation
    {
        public UIBuildingName Name;
        public PugText Date;
        public PugText Size;
        public SpriteRenderer FavoriteMark;

        [HideInInspector]
        public BuildingInfo Info;

        private BoxCollider nameCollider;
        private BoxCollider rowCollider;
        private List<int> variations;
        private bool renaming;
        private SaveHandler handler;

        protected override void Awake()
        {
            base.Awake();
            handler = GetComponentInParent<SaveHandler>();
            rowCollider = GetComponent<BoxCollider>();
            if (rowCollider == null)
            {
                // 预制件里行碰撞箱被误删时补一个，否则整个条目无法选中
                rowCollider = gameObject.AddComponent<BoxCollider>();
                rowCollider.size = new Vector3(21.5f, 1f, 1f);
            }
            if (Name != null)
            {
                nameCollider = Name.GetComponent<BoxCollider>();
                if (nameCollider != null)
                    nameCollider.enabled = false;
                // 没按 Rename 前，即使碰撞箱被点到也不进入输入
                Name.AllowInput = () => renaming;
            }
        }

        protected override void LateUpdate()
        {
            base.LateUpdate();
            // 兜底：非重命名时输入框碰撞箱不能盖住条目碰撞箱
            if (rowCollider == null)
                rowCollider = GetComponent<BoxCollider>();
            if (nameCollider == null && Name != null)
                nameCollider = Name.GetComponent<BoxCollider>();

            if (renaming)
            {
                if (rowCollider != null)
                    rowCollider.enabled = false;
                if (nameCollider != null)
                    nameCollider.enabled = true;
            }
            else
            {
                if (nameCollider != null)
                    nameCollider.enabled = false;
                if (rowCollider != null)
                    rowCollider.enabled = true;
            }
        }

        public override void OnLeftClicked(bool mod1, bool mod2)
        {
            if (handler != null && canBeClicked)
            {
                var (ctrl, shift) = SaveHandler.GetSelectionModifiers();
                handler.SelectEntry(this, ctrl, shift);
            }
            // 保留点击音效/通用事件；EntryTemplate 上的旧 SelectEntry 绑定已移除
            base.OnLeftClicked(mod1, mod2);
        }

        public void Bind(BuildingInfo info)
        {
            Info = info;
            if (!renaming && nameCollider != null)
                nameCollider.enabled = false;
            Name.SetInputText(info.Name);
            Date.SetText(info.Date == default ? string.Empty : info.Date.ToString("yy-MM-dd HH:mm"));
            Date.Render(false, true);
            Size.SetText((info.Commands?.Count ?? 0).ToString());
            Size.Render(false, true);
            SetFavorite(info.Favorite);
        }

        public void SetFavorite(bool favorite)
        {
            if (FavoriteMark != null)
                FavoriteMark.enabled = favorite;
        }

        public void SetPropertyVisible(BuildingSortKey key, bool visible)
        {
            switch (key)
            {
                case BuildingSortKey.Date:
                    if (Date != null)
                        Date.gameObject.SetActive(visible);
                    break;
                case BuildingSortKey.Size:
                    if (Size != null)
                        Size.gameObject.SetActive(visible);
                    break;
            }
        }

        public void BeginRename()
        {
            if (Name == null)
                return;
            renaming = true;
            if (rowCollider != null)
                rowCollider.enabled = false;
            if (nameCollider == null)
                nameCollider = Name.GetComponent<BoxCollider>();
            if (nameCollider != null)
                nameCollider.enabled = true;
            Name.AllowInput = () => renaming;
            Name.OnLeftClicked(false, false);
        }

        public void EndRename()
        {
            if (Name == null)
                return;
            renaming = false;
            if (nameCollider != null)
                nameCollider.enabled = false;
            if (rowCollider != null)
                rowCollider.enabled = true;
            Name.AllowInput = () => renaming;
        }

        public override List<MaterialInfo> GetRequiredMaterials(bool isRepairing, bool isReinforcing)
        {
            if (Info == null)
                return new List<MaterialInfo>();
            return Info.GetTooltipMaterials(out variations, false);
        }

        public override List<TextAndFormatFields> GetHoverDescription()
        {
            var lines = new List<TextAndFormatFields>();
            if (Info == null)
                return lines;
            lines.Add(new TextAndFormatFields
            {
                text = "BuildingBlueprint/MaterialTipDesc",
            });
            lines.Add(new TextAndFormatFields
            {
                text = Info.Description,
                dontLocalize = true
            });
            int hidden = Info.HiddenTooltipCount;
            if (hidden > 0)
                lines.Add(new TextAndFormatFields { text = $"+{hidden} …", dontLocalize = true });
            return lines;
        }

        public override bool ShowRequiredMaterialsAmountNumberColor() => true;

        public int GetOverrideVariation(int index) => variations[index];
    }
}

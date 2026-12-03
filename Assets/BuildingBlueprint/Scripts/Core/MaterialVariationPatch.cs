using HarmonyLib;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.Core
{
    // 不碰 IL：原版 UpdateHoverText 会按 variation 0 渲染材料列表，
    // 这里在它渲染完之后，把需要覆盖的变体材料名字和图标改过来。
    [HarmonyPatch(typeof(UIMouse))]
    public static class MaterialVariationPatch
    {
        private static bool loggedError;

        [HarmonyPatch("UpdateHoverText"), HarmonyPostfix]
        private static void MaterialVariationOverride(SlotHoverTooltip hoverContainer, UIelement inventorySlot)
        {
            if (hoverContainer == null || inventorySlot == null)
                return;
            if (inventorySlot is not IOverrideHoverMaterialVariation vari)
                return;

            try
            {
                ApplyVariations(hoverContainer, inventorySlot, vari);
            }
            catch (Exception ex)
            {
                if (!loggedError)
                {
                    loggedError = true;
                    Debug.LogError($"变体材料 tooltip 覆盖失败: {ex}");
                }
            }
        }

        private static void ApplyVariations(SlotHoverTooltip hoverContainer, UIelement inventorySlot, IOverrideHoverMaterialVariation vari)
        {
            var mouse = Manager.ui.mouse;
            bool canRepair = inventorySlot.CanBeRepaired(mouse.mouseMode == UIMouse.MouseMode.Reinforce);
            bool repairing = mouse.mouseMode == UIMouse.MouseMode.Repair && canRepair;
            bool reinforcing = mouse.mouseMode == UIMouse.MouseMode.Reinforce && canRepair;

            List<PugDatabase.MaterialInfo> materials = inventorySlot.GetRequiredMaterials(repairing, reinforcing);
            if (materials == null)
                return;

            var rows = hoverContainer.hoverMaterials;
            if (rows == null)
                return;

            int count = Mathf.Min(rows.Count, materials.Count);
            for (int i = 0; i < count; i++)
            {
                var row = rows[i];
                if (row == null || row.container == null || !row.container.activeSelf)
                    continue;

                int variation = vari.GetOverrideVariation(i);
                if (variation == 0)
                    continue;

                var material = materials[i];
                if (!PugDatabase.HasObject(material.objectID, variation))
                    continue;

                var data = new ObjectDataCD
                {
                    objectID = material.objectID,
                    variation = variation
                };

                var name = PlayerController.GetObjectName(new ContainedObjectsBuffer { objectData = data }, false);
                if (name != null && !string.IsNullOrEmpty(name.text))
                {
                    row.text.localize = !name.dontLocalize;
                    row.text.formatFields = name.formatFields;
                    row.text.Render(name.text, false, false, true);
                }

                Sprite icon = null;
                if (Manager.ui.itemOverridesTable != null)
                    icon = Manager.ui.itemOverridesTable.GetIconOverride(data, true);
                if (icon == null)
                    icon = PugDatabase.GetObjectInfo(material.objectID, variation).smallIcon;
                row.SR.sprite = icon;
                row.SR.color = Color.white;
            }
        }
    }
}

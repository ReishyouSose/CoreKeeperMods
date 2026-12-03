using System.Collections.Generic;
using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.UI
{
    // 挂在按钮的图标 SpriteRenderer 上。
    // 每个图标自己有一组可替换的皮肤图，由 ButtonSkinRoot 统一切换 index。
    [DisallowMultipleComponent]
    [RequireComponent(typeof(SpriteRenderer))]
    public class ButtonIconSkin : MonoBehaviour
    {
        public List<Sprite> Sprites = new();

        private SpriteRenderer sprite;

        private void OnEnable()
        {
            ApplyFromRoot();
        }

        private void OnValidate()
        {
            // 编辑器里往 Sprites 拖图时实时刷新预览
            ApplyFromRoot();
        }

        // 重新按当前 root 的 Index 应用一次。Icon 被 UISingleSlot 重新赋值后也要再调。
        public void ApplyFromRoot()
        {
            var root = GetComponentInParent<ButtonSkinRoot>();
            if (root != null && root.isActiveAndEnabled)
                Apply(root.Index);
        }

        public void Apply(int index)
        {
            if (Sprites == null || Sprites.Count == 0)
                return;
            if (sprite == null)
                sprite = GetComponent<SpriteRenderer>();
            if (sprite == null)
                return;

            int i = Mathf.Clamp(index, 0, Sprites.Count - 1);
            UISkin.SetSprite(sprite, Sprites[i]);
        }
    }
}

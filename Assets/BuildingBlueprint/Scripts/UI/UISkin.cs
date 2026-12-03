using Assets.BuildingBlueprint.Scripts.Enums;
using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.UI
{
    // 挂在带 SpriteRenderer 的 UI 元素上，声明它属于哪种皮肤部件。
    // 只替换 sprite；切分模式、尺寸、平铺等由 prefab 上的 SR 手动配置。
    [DisallowMultipleComponent]
    [RequireComponent(typeof(SpriteRenderer))]
    public class UISkin : MonoBehaviour
    {
        public UISkinType SkinType;

        private SpriteRenderer sprite;

        private void OnEnable()
        {
            // 没有 Root 时（单独打开 prefab）不去找，避免每帧/每次 OnValidate 搜父级
            var root = GetComponentInParent<UISkinRoot>();
            if (root != null && root.isActiveAndEnabled)
                Apply(root);
        }

        public void Apply(UISkinRoot root)
        {
            if (root == null)
                return;
            if (sprite == null)
                sprite = GetComponent<SpriteRenderer>();
            if (sprite == null)
                return;

            var target = root.Get(SkinType);
            if (target == null || target == sprite.sprite)
                return;

            SetSprite(sprite, target);
        }

        // 换 sprite 会把 SR 的绘制参数复位，先存后还原（尺寸/模式由作者手动配置）。
        public static void SetSprite(SpriteRenderer sprite, Sprite target)
        {
            if (sprite == null || target == null || target == sprite.sprite)
                return;

            var drawMode = sprite.drawMode;
            var size = sprite.size;
            var tileMode = sprite.tileMode;
            var adaptiveModeThreshold = sprite.adaptiveModeThreshold;

            sprite.sprite = target;

            sprite.drawMode = drawMode;
            if (drawMode != SpriteDrawMode.Simple)
                sprite.size = size;
            sprite.tileMode = tileMode;
            sprite.adaptiveModeThreshold = adaptiveModeThreshold;
        }
    }
}

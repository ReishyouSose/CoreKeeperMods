using Assets.BuildingBlueprint.Scripts.Enums;
using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.UI
{
    // 挂在任意带 SpriteRenderer 的 UI 元素上：
    // 把它的 SR 强制改到游戏的 GUI 层，并按 UILayerOrder 计算 order。
    // 由 InGameUILayerRoot 自动补挂；也可以手动挂到单个元素上。
    [DisallowMultipleComponent]
    [RequireComponent(typeof(SpriteRenderer))]
    public class InGameUILayer : MonoBehaviour
    {
        // 全部蓝图 UI 的起始 order
        public const int BaseOrder = 30;
        public const string SortingLayerName = "GUI";

        public UILayerOrder Layer = UILayerOrder.WidgetBody;
        // 同一语义层内的微调（正数更靠上）
        public int ExtraOrder;

        private SpriteRenderer sprite;

        private void OnEnable() => Apply();
        private void OnValidate() => Apply();

        public void Apply()
        {
            if (sprite == null)
                sprite = GetComponent<SpriteRenderer>();
            if (sprite == null)
                return;
            sprite.sortingLayerName = SortingLayerName;
            sprite.sortingOrder = BaseOrder + (int)Layer + ExtraOrder;
        }
    }
}

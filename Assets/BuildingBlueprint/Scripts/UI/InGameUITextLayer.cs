using Assets.BuildingBlueprint.Scripts.Enums;
using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.UI
{
    // 给 PugText 用的层级组件。
    // InGameUILayer 原来只处理 SpriteRenderer，文本没被算进去，order 还是 0/1，会被按钮底盖住。
    // 文本统一按“按钮本体”的语义层 WidgetBody，和按钮主图同一层；需要单独调的再改 Layer/ExtraOrder。
    [DisallowMultipleComponent]
    [RequireComponent(typeof(PugText))]
    public class InGameUITextLayer : MonoBehaviour
    {
        public UILayerOrder Layer = UILayerOrder.WidgetBody;
        // 和按钮本体同层，再 +1 保证文字压在按钮主图上面
        public int ExtraOrder = 1;

        private PugText text;

        private void OnEnable() => Apply();
        private void OnValidate() => Apply();

        public void Apply()
        {
            if (text == null)
                text = GetComponent<PugText>();
            if (text == null || text.style == null)
                return;

            int layerId = SortingLayer.NameToID(InGameUILayer.SortingLayerName);
            int order = InGameUILayer.BaseOrder + (int)Layer + ExtraOrder;

            bool changed = text.style.sortingLayer != layerId || text.style.orderInLayer != order;
            if (!changed)
                return;

            // PugText 的 glyph 和动态 TMP 都是按 style.orderInLayer 渲染的。
            // 运行时 SetOrderInLayer 会同时写 style/defaultStyle；编辑模式下 defaultStyle 还没在 Awake 里生成，
            // 只改 style，避免 OnValidate 访问空引用。
            if (Application.isPlaying)
                text.SetOrderInLayer(order);
            else
                text.style.orderInLayer = order;
            text.style.sortingLayer = layerId;

            if (!Application.isPlaying)
                return;

            // 已经渲染过的文本：直接改现有 glyph/TMP，避免等下一次 SetText 才生效。
            for (int i = 0; i < text.glyphs.Count; i++)
            {
                var glyph = text.glyphs[i];
                if (glyph == null)
                    continue;
                glyph.sortingLayerID = layerId;
                glyph.sortingOrder = order;
            }
        }
    }
}

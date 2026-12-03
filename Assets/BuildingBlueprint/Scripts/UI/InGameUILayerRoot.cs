using Assets.BuildingBlueprint.Scripts.Enums;
using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.UI
{
    // 挂在蓝图 UI 最顶层的 prefab 上：
    // 遍历所有子 SpriteRenderer，缺 InGameUILayer 的补一个，并按原来的层级/名字给一个初始语义层。
    // 文本单独补 InGameUITextLayer（统一用 WidgetBody，和按钮本体同层）。
    // 之后每个元素上的 Layer / ExtraOrder 都可以单独调。
    [ExecuteAlways]
    public class InGameUILayerRoot : MonoBehaviour
    {
        [ContextMenu("Rebuild Layers")]
        public void Rebuild()
        {
            var renderers = GetComponentsInChildren<SpriteRenderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                var sr = renderers[i];
                var layer = sr.GetComponent<InGameUILayer>();
                if (layer == null)
                {
                    layer = sr.gameObject.AddComponent<InGameUILayer>();
                    layer.Layer = GuessLayer(sr);
                }
                layer.Apply();
            }
            // 文本特判：文字统一跟按钮本体同层（WidgetBody）。
            // 之前只遍历 SpriteRenderer，文本的 order 还在 0/1，会被按钮底整个盖住。
            var texts = GetComponentsInChildren<PugText>(true);
            for (int i = 0; i < texts.Length; i++)
            {
                var text = texts[i];
                var layer = text.GetComponent<InGameUITextLayer>();
                if (layer == null)
                {
                    layer = text.gameObject.AddComponent<InGameUITextLayer>();
                    layer.Layer = UILayerOrder.WidgetBody;
                }
                layer.Apply();
            }
        }

        private void OnEnable() => Rebuild();
        private void OnValidate() => Rebuild();

        // 只给“新补上的组件”一个初始值，已有组件不会被覆盖。
        // 作者如果手动调过某个元素的 Layer，不会被 Rebuild 重置。
        private static UILayerOrder GuessLayer(SpriteRenderer sr)
        {
            string name = sr.gameObject.name.ToLowerInvariant();
            string layer = sr.sortingLayerName;

            if (name.Contains("tooltip") || name.Contains("tip"))
                return UILayerOrder.Tooltip;
            if (name.Contains("detail") || name.Contains("cut"))
                return UILayerOrder.Overlay;
            if (name.Contains("mark") || name.Contains("preview") || name.Contains("border"))
                return sr.sortingOrder <= 0 ? UILayerOrder.WorldMark : UILayerOrder.WorldSelection;
            if (layer == "Background")
                return UILayerOrder.WorldMark;
            if (name.Contains("hover"))
                return UILayerOrder.WidgetHover;
            if (name.Contains("disable") || name.Contains("invalid"))
                return UILayerOrder.WidgetDisabled;
            if (name.Contains("enable") || name.Contains("selected"))
                return UILayerOrder.WidgetHover;
            if (name.Contains("background") || name.Contains("bg"))
                return UILayerOrder.WidgetBackground;
            if (name.Contains("icon"))
                return UILayerOrder.WidgetIcon;
            return UILayerOrder.WidgetBody;
        }
    }
}

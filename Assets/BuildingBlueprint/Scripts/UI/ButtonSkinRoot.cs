using System.Collections.Generic;
using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.UI
{
    // 挂在蓝图 UI 顶层。Index = 当前按钮皮肤编号，Max = 一共有几套。
    // 切换 Index 时同时刷新子级按钮图标，以及 UISkinRoot 上对应的按钮底/选中/悬停/按下纹理。
    [ExecuteAlways]
    public class ButtonSkinRoot : MonoBehaviour
    {
        public int Index;
        public int Max = 1;
        public List<Sprite> BackGround;
        public List<Sprite> Selecting;
        public List<Sprite> Hovering;
        public List<Sprite> Pressed;

        // 切到下一套（按钮/代码调用）
        public void Next() => SetIndex(Index + 1);

        // 别名：给 UnityEvent 里手动绑定用
        public void Switch() => Next();

        // 切到上一套
        public void Previous() => SetIndex(Index - 1);

        // 指定编号并立即应用
        public void SetIndex(int index)
        {
            Max = Mathf.Max(1, Max);
            Index = ((index % Max) + Max) % Max;
            ApplyAll();
        }

        // 把所有按钮图标和按钮底纹理刷成当前 Index
        public void ApplyAll()
        {
            Max = Mathf.Max(1, Max);
            Index = Mathf.Clamp(Index, 0, Max - 1);

            var icons = GetComponentsInChildren<ButtonIconSkin>(true);
            for (int i = 0; i < icons.Length; i++)
                icons[i].Apply(Index);

            var uiSkinRoot = GetComponent<UISkinRoot>();
            if (uiSkinRoot == null)
                uiSkinRoot = GetComponentInParent<UISkinRoot>();
            if (uiSkinRoot == null)
                uiSkinRoot = GetComponentInChildren<UISkinRoot>(true);
            if (uiSkinRoot == null)
                return;

            if (TryPick(BackGround, Index, out var backGround))
                uiSkinRoot.ButtonBackGround = backGround;
            if (TryPick(Selecting, Index, out var selecting))
                uiSkinRoot.ButtonSelecting = selecting;
            if (TryPick(Hovering, Index, out var hovering))
                uiSkinRoot.ButtonHovering = hovering;
            if (TryPick(Pressed, Index, out var pressed))
                uiSkinRoot.ButtonPressed = pressed;

            // 全局刷新：所有 UISkin 重新从当前 UISkinRoot 取图
            uiSkinRoot.ApplySkin();
        }

        private static bool TryPick(List<Sprite> list, int index, out Sprite sprite)
        {
            if (list == null || list.Count == 0)
            {
                sprite = null;
                return false;
            }
            sprite = list[Mathf.Clamp(index, 0, list.Count - 1)];
            return sprite != null;
        }

        // 从所有 IconSkin/按钮列表长度里取最大值，方便手动填 Max
        [ContextMenu("Recalculate Max")]
        public void RecalculateMax()
        {
            int max = 1;
            max = Mathf.Max(max, BackGround?.Count ?? 0);
            max = Mathf.Max(max, Selecting?.Count ?? 0);
            max = Mathf.Max(max, Hovering?.Count ?? 0);
            max = Mathf.Max(max, Pressed?.Count ?? 0);
            var skins = GetComponentsInChildren<ButtonIconSkin>(true);
            for (int i = 0; i < skins.Length; i++)
            {
                if (skins[i].Sprites != null)
                    max = Mathf.Max(max, skins[i].Sprites.Count);
            }
            Max = max;
            Index = Mathf.Clamp(Index, 0, Max - 1);
            ApplyAll();
        }

        private void OnEnable() => ApplyAll();
        private void OnValidate()
        {
            Max = Mathf.Max(1, Max);
            Index = Mathf.Clamp(Index, 0, Max - 1);
            ApplyAll();
        }
    }
}

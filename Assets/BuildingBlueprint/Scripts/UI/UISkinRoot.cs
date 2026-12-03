using Assets.BuildingBlueprint.Scripts.Enums;
using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.UI
{
    // 挂在蓝图 UI 最顶层的 prefab 上：一套皮肤贴图，按 UISkinType 分发给子元素。
    // 只负责“用哪张图”，SR 的 drawMode / size / tileMode 等由作者在 prefab 上手动设置。
    [ExecuteAlways]
    public class UISkinRoot : MonoBehaviour
    {
        public Sprite BackGround;
        public Sprite ButtonBackGround;
        public Sprite ButtonSelecting;
        public Sprite ButtonHovering;
        public Sprite ButtonPressed;
        public Sprite SliderBackGround;
        public Sprite SliderInner;
        public Sprite EntryBackGround;
        public Sprite EntrySelecting;
        public Sprite EntryHovering;
        public Sprite InputBackGround;
        public Sprite InputSelecting;
        public Sprite InputHovering;

        public Sprite Get(UISkinType type) => type switch
        {
            UISkinType.BackGround => BackGround,
            UISkinType.ButtonBackGround => ButtonBackGround,
            UISkinType.ButtonSelecting => ButtonSelecting,
            UISkinType.ButtonHovering => ButtonHovering,
            UISkinType.ButtonPressed => ButtonPressed,
            UISkinType.SliderBackGround => SliderBackGround,
            UISkinType.SliderInner => SliderInner,
            UISkinType.EntryBackGround => EntryBackGround,
            UISkinType.EntrySelecting => EntrySelecting,
            UISkinType.EntryHovering => EntryHovering,
            UISkinType.InputBackGround => InputBackGround,
            UISkinType.InputSelecting => InputSelecting,
            UISkinType.InputHovering => InputHovering,
            _ => null,
        };

        [ContextMenu("Apply Skin")]
        public void ApplySkin()
        {
            var skins = GetComponentsInChildren<UISkin>(true);
            for (int i = 0; i < skins.Length; i++)
                skins[i].Apply(this);
        }

        private void OnEnable() => ApplySkin();
        private void OnValidate() => ApplySkin();
    }
}

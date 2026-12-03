using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.UI
{
    // 只向 LinearLayoutUIComponent 报告宽高的空组件，不画任何东西。
    // 虚拟列表用它把“被跳过的行”占的高度补回去，滚动条和总滚动范围才和完整列表一致。
    public class ListSpacer : UIComponentMonoBehaviour
    {
        public float Height;
        public float Width;

        public override float GetUIComponentRenderHeight() => Height;
        public override float GetUIComponentRenderWidth() => Width;
    }
}

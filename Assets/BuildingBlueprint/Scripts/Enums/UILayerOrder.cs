namespace Assets.BuildingBlueprint.Scripts.Enums
{
    // InGameUILayer 的语义层。
    // 最终 sortingOrder = InGameUILayer.BaseOrder(30) + (int)Layer + ExtraOrder。
    // 层与层之间留 10 的间隔，方便在同一个语义层里用 ExtraOrder 微调。
    public enum UILayerOrder
    {
        // 世界里的东西（在 UI 面板之下）
        WorldMark = 0,          // 选择框、hover 框、世界标记
        WorldSelection = 10,    // 选区高亮/预览虚影

        // 面板
        PanelShadow = 20,
        PanelBackground = 30,   // 窗口/面板底板
        PanelDeco = 40,         // 面板边框、分隔线

        // 交互部件
        WidgetBackground = 50,  // 按钮/条目的底
        WidgetFrame = 60,       // 部件边框
        WidgetBody = 70,        // 部件本体（主图、文字底）
        WidgetSelected = 80,   // 已选中高亮
        WidgetIcon = 90,        // 图标、状态点
        WidgetHover = 100,       // 鼠标悬停高亮
        WidgetDisabled = 110,   // 禁用/无效状态

        // 覆盖层
        Tooltip = 120,
        Overlay = 130,          // 详情面板、遮罩
        Topmost = 140,
    }
}

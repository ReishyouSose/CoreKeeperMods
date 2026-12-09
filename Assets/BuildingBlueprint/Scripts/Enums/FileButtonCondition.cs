using System;

namespace Assets.BuildingBlueprint.Scripts.Enums
{
    // 文件按钮的启用条件。所有要求的位置都必须存在：
    // enable = (current & allowCondition) == allowCondition
    // 因此“否定条件”也做成正向位，例如 NotFavoritesView / NotSearching。
    [Flags]
    public enum FileButtonCondition
    {
        None = 0,
        CanGoBack = 1 << 0,
        HasSelectedBlueprint = 1 << 1,
        HasSelection = 1 << 2,
        SingleSelection = 1 << 3,
        SingleEntry = 1 << 4,
        HasClipboard = 1 << 5,
        NotFavoritesView = 1 << 6,
        NotSearching = 1 << 7,
    }
}

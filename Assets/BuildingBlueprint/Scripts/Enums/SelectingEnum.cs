namespace Assets.BuildingBlueprint.Scripts.Enums
{
    /// <summary>
    /// 选择操作。UI 已经摊平成同一个 operator 列表：
    /// 检查、点选添加/移除、框选新建/添加/减去/相交/排除。
    /// </summary>
    public enum SelectionOperator
    {
        /// <summary>信息检查模式</summary>
        Check = 0,
        /// <summary>点选添加</summary>
        ClickAdd = 1,
        /// <summary>点选移除</summary>
        ClickRemove = 2,
        /// <summary>框选：另起</summary>
        BoxNew = 3,
        /// <summary>框选：添加</summary>
        BoxAdd = 4,
        /// <summary>框选：减去</summary>
        BoxSubtract = 5,
        /// <summary>框选：相交</summary>
        BoxIntersect = 6,
        /// <summary>框选：排除</summary>
        BoxExclude = 7,
    }

    public static class SelectionOperatorExtensions
    {
        public static bool IsBox(this SelectionOperator op) => op >= SelectionOperator.BoxNew;

        public static bool IsClick(this SelectionOperator op) =>
            op == SelectionOperator.ClickAdd || op == SelectionOperator.ClickRemove;

        public static BoxOperator ToBox(this SelectionOperator op) =>
            (BoxOperator)(op - SelectionOperator.BoxNew);

        public static ClickOperator ToClick(this SelectionOperator op) =>
            op == SelectionOperator.ClickRemove ? ClickOperator.Remove : ClickOperator.Add;
    }
}

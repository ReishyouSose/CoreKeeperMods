namespace Assets.BuildingBlueprint.Scripts.Enums
{
    /// <summary>
    /// 框选运算（由 <see cref="SelectionOperator.BoxNew"/> 起的操作映射而来）
    /// </summary>
    public enum BoxOperator
    {
        New,       // 另起
        Add,       // 添加
        Subtract,  // 减去（旧选区去掉框内部分）
        Intersect, // 选中重叠部分
        Exclude    // 排除重叠：重叠的取消，框内其它部分新增（XOR）
    }
}

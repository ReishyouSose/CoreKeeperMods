namespace Assets.BuildingBlueprint.Scripts.Enums
{
    public enum BuildingSortKey
    {
        Name = 0,
        // 1 原为 Author，预制件里已删除；保留数值避免 Date/Size 的序列化 Key 变化
        Date = 1,
        Size = 2,
    }
}

namespace Assets.BuildingBlueprint.Scripts.Enums
{
    // 实体侧筛选/附加数据项。
    // 注意：只有 WallDecor 影响“抓不抓这个实体”；
    // 其余是保存时的附加数据开关，Crop 例外，它关闭时直接不抓庄稼实体。
    public enum EntityTargetType
    {
        WallDecor = 0,
        Painted = 1,
        Filtered = 2,
        Crop = 3,
        ContainerItems = 4,
        Max,
    }
}

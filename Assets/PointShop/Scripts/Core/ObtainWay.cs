namespace Assets.PointShop.Scripts.Core
{
    public enum ObtainWay
    {
        Explore,
        Chest,
        Enemy,
        Boss,
        Old,
        Wall,
        Animal,
        // 仅作为掉落来源标记；商店中会合并到 Explore，不生成独立条目。
        Fishing,
    }
}
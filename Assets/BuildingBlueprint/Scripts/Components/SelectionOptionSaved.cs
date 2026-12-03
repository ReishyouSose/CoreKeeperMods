namespace Assets.BuildingBlueprint.Scripts.Components
{
    // 玩家身上的筛选器开关存档数据。
    // TypeHash 用名字做 FNV-1a，改字段时改 SelectionOptionCD.SaveVersion，不能改这个 hash。
    public struct SelectionOptionSaved : IModSavedType
    {
        public const ulong SavedTypeHash = 0x645876F29CF41EC4UL;

        public bool EntityEnabled;
        public bool TileEnabled;

        public readonly ulong TypeHash => SavedTypeHash;
    }
}

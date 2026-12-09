using CoreLib.Data.Configuration;

namespace Assets.BuildingBlueprint.Scripts.Core
{
    public class BBConfig
    {
        internal static BBConfig Ins { get; private set; }
        internal static ConfigEntry<bool> DestoryPrivileges;
        internal static ConfigEntry<bool> ClearSelected;
        internal static ConfigEntry<bool> ExitPlaceMode;
        internal static ConfigEntry<bool> HideMaterialWhenEnough;
        internal static ConfigEntry<bool> BlockIfNotEnough;
        internal static ConfigEntry<bool> IconPreview;
        internal static ConfigEntry<bool> BlockHotbarScroll;
        internal static ConfigEntry<float> GhostOpacity;
        internal static ConfigEntry<int> DefaultSkin;
        internal static void Load()
        {
            Ins = new();
        }
        public BBConfig()
        {
            var file = new ConfigFile("BuildingBlueprint/Config.cfg", true);
            DestoryPrivileges = file.Bind("General", nameof(DestoryPrivileges), true, scope: new(ConfigAccessLevel.Admin));
            ClearSelected = file.Bind("OnUIOpen", nameof(ClearSelected), true, scope: new(ConfigAccessLevel.Client));
            ExitPlaceMode = file.Bind("OnUIOpen", nameof(ExitPlaceMode), true, scope: new(ConfigAccessLevel.Client));
            HideMaterialWhenEnough = file.Bind("General", nameof(HideMaterialWhenEnough), false, scope: new(ConfigAccessLevel.Client));
            BlockIfNotEnough = file.Bind("General", nameof(BlockIfNotEnough), false, scope: new(ConfigAccessLevel.Client));
            // 存档界面 / 放置模式 / 筛选器打开时，滚轮不要切换快捷栏
            BlockHotbarScroll = file.Bind("General", nameof(BlockHotbarScroll), true, scope: new(ConfigAccessLevel.Client));
            // 放置预览里的“物件虚影”（实体图标）；蓝框（占格）始终显示
            IconPreview = file.Bind("General", nameof(IconPreview), true, scope: new(ConfigAccessLevel.Client));
            GhostOpacity = file.Bind("General", nameof(GhostOpacity), 0.5f, new(string.Empty, new AcceptableValueRange<float>(0f, 0.9f)), new(ConfigAccessLevel.Client));
            DefaultSkin = file.Bind("General", nameof(DefaultSkin), 0, new(string.Empty, new AcceptableValueList<int>(0, 1)), new(ConfigAccessLevel.Client));
        }
    }
}

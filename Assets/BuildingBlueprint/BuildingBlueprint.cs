using Assets.BuildingBlueprint.Scripts.Enums;
using Assets.BuildingBlueprint.Scripts.Systems;
using Assets.BuildingBlueprint.Scripts.UI;
using CoreLib;
using CoreLib.Data.Configuration;
using CoreLib.Submodule.ControlMapping;
using CoreLib.Submodule.UserInterface;
using PugMod;
using UnityEngine;

namespace Assets.BuildingBlueprint
{
    public class BuildingBlueprint : IMod
    {
        internal const string Key = "BuildingBlueprint_";
        internal const string Menu = Key + "Menu";
        internal const string OpenUI = Key + "OpenUI";
        internal const string Undo = Key + "Undo";
        internal const string Redo = Key + "Redo";
        internal const string Rotate = Key + "Rotate";
        internal const string FlipH = Key + "FlipH";
        internal const string FlipV = Key + "FlipV";
        internal static ConfigEntry<bool> DestoryPrivileges;
        internal static ConfigEntry<bool> ClearSelected;
        internal static ConfigEntry<bool> ExitPlaceMode;
        internal static ConfigEntry<bool> HideMaterialWhenEnough;
        internal static ConfigEntry<bool> BlockIfNotEnough;
        internal static ConfigEntry<bool> IconPreview;
        internal static ConfigEntry<bool> BlockHotbarScroll;
        internal static ConfigEntry<float> GhostOpacity;
        public void EarlyInit()
        {
            CoreLibMod.LoadSubmodule(typeof(UserInterfaceModule));
            CoreLibMod.LoadSubmodule(typeof(ControlMappingModule));
            int category = ControlMappingModule.AddNewCategory(Key[..^1]);
            ControlMappingModule.AddKeyboardBind(OpenUI, Rewired.KeyboardKeyCode.B, categoryId: category);
            ControlMappingModule.AddKeyboardBind(Undo, Rewired.KeyboardKeyCode.Z,
                Rewired.ModifierKey.Control, categoryId: category);
            ControlMappingModule.AddKeyboardBind(Redo, Rewired.KeyboardKeyCode.Y,
                Rewired.ModifierKey.Control, categoryId: category);
            ControlMappingModule.AddKeyboardBind(Rotate, Rewired.KeyboardKeyCode.R, categoryId: category);
            ControlMappingModule.AddKeyboardBind(FlipH, Rewired.KeyboardKeyCode.H, categoryId: category);
            ControlMappingModule.AddKeyboardBind(FlipV, Rewired.KeyboardKeyCode.V, categoryId: category);
            API.Authoring.OnObjectTypeAdded += Authoring_OnObjectTypeAdded;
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
        }

        private void Authoring_OnObjectTypeAdded(Unity.Entities.Entity entity, GameObject authoringData, Unity.Entities.EntityManager entityManager)
        {
            BuildingSelectServer.AddSelectComponent(entity, authoringData, entityManager);
            BuildingSelectServer.MarkPlaceable(entity, authoringData, entityManager);
        }

        public void Init()
        {
            // 提前读蓝图文件，避免第一次打开存档页时卡顿
            SaveHandler.PreloadAll();
        }

        public void ModObjectLoaded(Object obj)
        {
            if (obj is GameObject go)
            {
                UserInterfaceModule.RegisterModUI(go);
            }
        }

        public void Shutdown()
        {
        }

        public void Update()
        {
            var player = Manager.main.player;
            if (!player)
                return;
            if (Manager.input.textInputIsActive)
                return;
            var ui = BlueprintUI.Ins;
            if (ui == null)
                return;
            var rewired = player.inputModule.rewiredPlayer;
            if (rewired.GetButtonDown(OpenUI))
            {
                if (!ui.Root.activeSelf)
                    ui.ShowUI();
                else
                    ui.HideUI();
                return;
            }
            // 选区撤销/重做只在蓝图 UI 打开时生效
            if (!ui.Root.activeSelf)
                return;
            // 放置模式：旋转/翻转（键位走 ControlMapping，可重绑定）
            var place = ui.PlaceHanlder;
            if (place != null && place.gameObject.activeSelf)
            {
                if (rewired.GetButtonDown(Rotate))
                {
                    place.RotateClockwise();
                    return;
                }
                if (rewired.GetButtonDown(FlipH))
                {
                    place.FlipHorizontal();
                    return;
                }
                if (rewired.GetButtonDown(FlipV))
                {
                    place.FlipVertical();
                    return;
                }
            }
            if (rewired.GetButtonDown(Undo))
                ui.Undo();
            else if (rewired.GetButtonDown(Redo))
                ui.Redo();
        }

        // 统一的浮动提示（本地化 key）
        internal static void ShowTip(string term)
        {
            var player = Manager.main.player;
            if (!player)
                return;
            CombatText.SpawnCombatText(term, CombatText.NumberColor.White,
                player.RenderPosition + Vector3.up * 0.7f, false, false, true);
        }
    }
}

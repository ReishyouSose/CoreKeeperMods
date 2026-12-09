using Assets.BuildingBlueprint.Scripts.Core;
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

        public void EarlyInit()
        {
            CoreLibMod.LoadSubmodule(typeof(UserInterfaceModule));
            CoreLibMod.LoadSubmodule(typeof(ControlMappingModule));
            int category = ControlMappingModule.AddNewCategory(Key[..^1]);
            BlueprintKeybinds.Register(category);
            API.Authoring.OnObjectTypeAdded += Authoring_OnObjectTypeAdded;
            BBConfig.Load();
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
            if (rewired.GetButtonDown(BlueprintKeybinds.OpenUI))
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

            // 存档列表的剪切/复制/粘贴快捷键；Ctrl+Shift+C 优先于 Ctrl+C
            var saves = ui.SavesHandler;
            if (saves != null && saves.gameObject.activeInHierarchy)
            {
                if (rewired.GetButtonDown(BlueprintKeybinds.CopyBlueprint))
                {
                    saves.CopyToClipboard();
                    return;
                }
                if (rewired.GetButtonDown(BlueprintKeybinds.Cut))
                {
                    saves.Cut();
                    return;
                }
                if (rewired.GetButtonDown(BlueprintKeybinds.Copy))
                {
                    saves.Copy();
                    return;
                }
                if (rewired.GetButtonDown(BlueprintKeybinds.Paste))
                {
                    saves.Paste();
                    return;
                }
                if (rewired.GetButtonDown(BlueprintKeybinds.Delete))
                {
                    saves.DeleteSelected();
                    return;
                }
                if (rewired.GetButtonDown(BlueprintKeybinds.Favorite))
                {
                    saves.ToggleFavorite();
                    return;
                }
                if (rewired.GetButtonDown(BlueprintKeybinds.NewFolder))
                {
                    saves.NewFolder();
                    return;
                }
                if (rewired.GetButtonDown(BlueprintKeybinds.Rename))
                {
                    saves.RenameCurrent();
                    return;
                }
            }
            // 放置模式：旋转/翻转（键位走 ControlMapping，可重绑定）
            var place = ui.PlaceHanlder;
            if (place != null && place.gameObject.activeSelf)
            {
                if (rewired.GetButtonDown(BlueprintKeybinds.Rotate))
                {
                    place.RotateClockwise();
                    return;
                }
                if (rewired.GetButtonDown(BlueprintKeybinds.FlipH))
                {
                    place.FlipHorizontal();
                    return;
                }
                if (rewired.GetButtonDown(BlueprintKeybinds.FlipV))
                {
                    place.FlipVertical();
                    return;
                }
            }
            if (rewired.GetButtonDown(BlueprintKeybinds.Undo))
                ui.Undo();
            else if (rewired.GetButtonDown(BlueprintKeybinds.Redo))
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

using Assets.BuildingBlueprint.Scripts.Components;
using Assets.BuildingBlueprint.Scripts.Core;
using Assets.BuildingBlueprint.Scripts.Enums;
using Assets.BuildingBlueprint.Scripts.Systems;
using CoreLib.Submodule.UserInterface.Interface;
using Pug.UnityExtensions;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.UI
{
    // 蓝图 UI 外壳：生命周期、面板互斥、保存/摧毁两个动作、输入路由。
    // 选区数据与交互在 BoxSelector，渲染在 MarkRenderer，详情面板在 InfoPanelHandler。
    [RequireComponent(typeof(ButtonSkinRoot))]
    public class BlueprintUI : MonoBehaviour, IModUI
    {
        internal static BlueprintUI Ins { get; private set; }
        public SpriteRenderer HoverMark;
        public Transform Camera;
        public SelectHandler SelectHandler;
        public GameObject LeaderContainer;
        public SaveHandler SavesHandler;
        public GameObject Exit;
        // 放置模式的按钮面板（Exit / Rotation / Pivot），不再包含材料预览
        public GameObject PlacePanel;
        public UIBuildingInfo BuildingTemplate;
        public PlacePreviewHanlder PlaceHanlder;
        // 拆分出来的子组件
        public MarkRenderer Marks;
        public BoxSelector Box;
        public InfoPanelHandler Info;

        private bool open;
        // 保存请求已发出，等服务器生成命令回来
        private bool savePending;
        private float saveRequestTime;
        private const string PopKey = "BuildingBlueprint/NoSelected";
        public GameObject Root => transform.GetChild(0).gameObject;
        // 蓝图界面是否打开（含放置模式）
        public bool IsOpen => open;
        public bool ShowWithPlayerInventory => false;

        public bool ShouldPlayerCraftingShow => false;
        public bool SavePending => savePending;

        private void Awake()
        {
            Ins = this;
            // 子组件互相接线：prefab 上已有的引用都还挂在 BlueprintUI 上，这里转交
            if (Marks)
            {
                Marks.CameraRoot = Camera;
                Marks.HoverMark = HoverMark;
                Marks.Init();
            }
            if (PlaceHanlder)
            {
                // 放置预览和选区共用同一个 MarkPool / MarkContainer
                PlaceHanlder.SetPool(Marks ? Marks.Pool : null);
                PlaceHanlder.Camera = Camera;
                PlaceHanlder.Marks = Marks;
            }
            if (Box)
            {
                Box.Marks = Marks;
                Box.SelectHandler = SelectHandler;
                Box.Init();
            }
            if (Info)
            {
                Info.Box = Box;
                Info.Marks = Marks;
                if (Box)
                    Box.Info = Info;
            }
            HoverMark.gameObject.SetActive(false);
            Exit.SetActive(false);
            BuildingTemplate.gameObject.SetActive(false);
            ShowInfoContainer();
            HideUI();
        }
        private void Start()
        {
            GetComponent<ButtonSkinRoot>().SetIndex(BBConfig.DefaultSkin.Value);
        }
        public void HideUI()
        {
            open = false;
            Root.SetActive(false);
            SavesHandler.ClearCut();
            BlueprintStateChangeClient.SwitchState(BlueprintUIAction.SwitchUIState, 0);
            if (!BuildingSelectClient.IsAlive)
                return;
            BuildingSelectClient.Ins.CancelDrag();
            BuildingSelectClient.SetEnabled(false);
        }

        public void ShowUI()
        {
            open = true;
            Root.SetActive(true);
            BlueprintStateChangeClient.SwitchState(BlueprintUIAction.SwitchUIState, 1);
            BuildingSelectClient.SetEnabled(true);
            // 重新打开时强制重排一次，避免停在远处时的旧布局
            if (Marks)
            {
                Marks.MarkBaseDirty();
                Marks.RebuildNow();
            }

            if (BBConfig.ClearSelected.Value)
                ClearRecord();
            // 不论是否清空都拉一次权威快照：
            // 换世界/换角色后 UI 是常驻的，旧显示/旧修订号只能靠 ResetAll 校正
            Box.RequestDisplaySync();
            if (BBConfig.ExitPlaceMode.Value)
                ExitPlaceMode();
        }

        // 客户端 ECS world 重建（换世界/换角色）：清掉旧世界的显示/乐观状态，再拉权威快照
        internal void OnClientWorldStarted()
        {
            if (Box == null)
                return;
            Box.ResetClientState();
            Box.RequestDisplaySync();
        }

        // ---- 选区（转发到 BoxSelector） ----

        public void BoxOperate(Rect rect, List<SelectedEntity> selected, BoxOperator op) => Box.Box(rect, selected, op);
        public void BoxOperate(Rect rect, List<SelectedTiles> selected, BoxOperator op) => Box.Box(rect, selected, op);
        public void ClickOperate(bool hover, List<SerializeEntities> infos, bool click, ClickOperator op) => Box.Click(hover, infos, click, op);
        public void ClickOperate(bool hover, in SerializeEntities info, ClickOperator op) => Box.Click(hover, info, op);
        public void ClickOperate(bool hover, SelectedTiles info, bool click, ClickOperator op) => Box.Click(hover, info, click, op);
        public void Undo() => Box.Undo();
        public void Redo() => Box.Redo();
        public void ClearSelection(bool single) => Box.ClearSelection(single);
        public void StartSelect() => Box.Begin();
        public void EndSelect() => Box.End();
        public void SwitchPreview(SelectionLayer layer)
        {
            Marks.SwitchPreview(layer);
            // 切目标：详情面板和锁定的蓝标一起收掉（它们只对原目标有意义）
            Info.Hide();
        }
        // 退出检查模式：把锁定的蓝标关掉（详情面板保持原样）
        public void ExitCheckMode() => Marks.HideCheck();
        public void ChangeIncludeState(UISelectedChecker selector) => Info.ChangeIncludeState(selector);

        // ---- 面板互斥（存档列表 / 预览 / 放置 / 详情） ----

        // 选择模式：只有框选/选区 UI 和详情面板可见
        private void SetSelectPanel()
        {
            if (Marks != null)
            {
                Marks.enabled = true;
                Marks.MarkBaseDirty();
            }
            if (SelectHandler != null)
                SelectHandler.gameObject.SetActive(true);
            if (SavesHandler != null)
                SavesHandler.gameObject.SetActive(false);
            if (PlacePanel != null)
                PlacePanel.SetActive(false);
            if (PlaceHanlder != null)
                PlaceHanlder.gameObject.SetActive(false);
            if (Info != null)
                Info.SetVisible(true);
        }

        // 存档模式：只显示文件列表，隐藏框选 UI
        private void SetSavePanel()
        {
            if (Marks != null)
            {
                Marks.ReleaseAll();
                Marks.enabled = false;
            }
            if (SelectHandler != null)
                SelectHandler.gameObject.SetActive(false);
            if (SavesHandler != null)
                SavesHandler.gameObject.SetActive(true);
            if (PlacePanel != null)
                PlacePanel.SetActive(false);
            if (PlaceHanlder != null)
                PlaceHanlder.gameObject.SetActive(false);
            if (Info != null)
                Info.SetVisible(false);
        }

        // 放置模式：只显示预览和放置 UI
        private void SetPlacePanel()
        {
            if (Marks != null)
            {
                Marks.ReleaseAll();
                Marks.enabled = false;
            }
            if (SelectHandler != null)
                SelectHandler.gameObject.SetActive(false);
            if (SavesHandler != null)
                SavesHandler.gameObject.SetActive(false);
            if (PlacePanel != null)
                PlacePanel.SetActive(true);
            if (PlaceHanlder != null)
                PlaceHanlder.gameObject.SetActive(true);
            if (Info != null)
                Info.SetVisible(false);
        }

        public void ShowInfoContainer()
        {
            SetSelectPanel();
        }

        public void SwitchBuildingList()
        {
            if (SavesHandler.gameObject.activeSelf)
            {
                SetSelectPanel();
            }
            else
            {
                SetSavePanel();
                Marks.HideHover();
                SavesHandler.RenderSaves();
            }
        }

        public void SelectBuilding()
        {
            SetPlacePanel();
            var building = SavesHandler.Current;
            // 放置模式：朝向回到原样
            PlaceHanlder.RefreshPreview(building, true);
            // 点“放置”按钮的那次左键还会传到 LateUpdate，用一次短冷却把它挡掉
            BuildingPlaceClient.Ins?.BlockPlace(0.2f);
            BuildingBlueprint.ShowTip("BuildingBlueprint/PlaceHint");
            BlueprintStateChangeClient.SwitchState(BlueprintUIAction.Place, 1);
            BuildingPlaceClient.Ins?.Prepare(building);
            Exit.SetActive(true);
            ClearRecord();
        }

        public void ExitPlaceMode()
        {
            BlueprintStateChangeClient.SwitchState(BlueprintUIAction.Place, 0);
            Exit.SetActive(false);
            // 存档面板打开时，退出放置不要强行拉回选择面板
            if (SavesHandler != null && SavesHandler.gameObject.activeSelf)
            {
                PlacePanel.SetActive(false);
                PlaceHanlder.gameObject.SetActive(false);
                return;
            }
            SetSelectPanel();
        }

        // ---- 动作 ----

        public void Save()
        {
            if (savePending || Box.Optimistic)
                return;
            // 选区可能整块都在镜头外：不要用本地窗口记录判断空，交给服务器裁决
            savePending = true;
            saveRequestTime = Time.unscaledTime;
            BuildingSelectClient.SendSave();
        }

        // 服务器保存结果：commands 为空 / blueprintId==0 表示空选区或失败
        public void OnSaveResult(int blueprintId, int2 size, List<PlaceCommand> commands)
        {
            savePending = false;
            var player = Manager.main.player;
            if (blueprintId == 0 || commands == null || commands.Count == 0)
            {
                if (player)
                    CombatText.SpawnCombatText(PopKey, CombatText.NumberColor.White,
                        player.RenderPosition + Vector3.up * 0.7f, false, false, true);
                return;
            }
            // 统一走面板切换入口：显示存档页的同时关闭选择面板
            SetSavePanel();
            var info = new BuildingInfo
            {
                Commands = commands,
                Size = size,
                ID = blueprintId,
            };
            SavesHandler.Save(info);
            // 保存成功给个反馈（失败在上面已经弹过 PopKey）
            BuildingBlueprint.ShowTip("BuildingBlueprint/Saved");
            // 服务端已在保存时 pin 好命令；本客户端 world 内放置直接复用，重连后会自动重新上传
            BuildingPlaceClient.MarkPinned(info);
            // 服务器已在保存时清空权威选区；这里只清本地投影，不重置修订号
            Box.ClearProjection();
        }

        public void Destory()
        {
            var player = Manager.main.player;
            if (player.guestMode || BBConfig.DestoryPrivileges.Value && player.adminPrivileges <= 0)
            {
                BuildingBlueprint.ShowTip("BuildingBlueprint/DestoryNoPermission");
                return;
            }
            if (Box.Optimistic)
                return;
            // 选区可能整块都在镜头外：交给服务器按权威选区解析。
            // 本地不清除：等服务器确认后发 ResetAll 再清，被拒绝时选区不会白白丢掉。
            BuildingSelectClient.SendDestroy();
        }

        private void ClearRecord()
        {
            Box.ClearSelection(false);
            Info.Hide();
        }

        private void Update()
        {
            // 乐观操作丢失或跨世界残留时自救（不依赖 UI 是否打开）
            if (Box != null)
                Box.TickWatchdog(Time.unscaledTime);
            if (open && (Manager.ui.isAnyInventoryShowing || Manager.menu.menuStackCount > 0))
            {
                HideUI();
                return;
            }
            Marks.SetDisplay(SelectHandler.Option.EntityEnabled, SelectHandler.Option.TileEnabled);
            if (savePending && Time.unscaledTime - saveRequestTime > 5f)
                savePending = false;
            Marks.Refresh();
            // 存档/放置面板打开时选择面板已隐藏，不要再显示选区 hover
            if (!SelectHandler.gameObject.activeSelf)
            {
                Marks.HideHover();
                return;
            }
            if (!SelectHandler.IsClick)
                Marks.HideHover();
            if (!SelectHandler.IsCheck)
                return;
            if (Manager.ui.currentSelectedUIElement)
                return;
            var mouse = EntityMonoBehaviour.ToWorldFromRender(Manager.ui.mouse.GetMouseGameViewPosition()).ToFloat2();
            bool click = Input.GetMouseButtonDown(0);
            // 两个总开关都开时实体和物块各查一次，可以同时 hover / 锁定
            var cell = mouse.RoundToInt2();
            bool hasEntity = Marks.TryGetEntityMark(cell, out var entityHit);
            SerializeEntities entityInfo = default;
            if (hasEntity)
            {
                hasEntity = entityHit.Mark && entityHit.Mark.gameObject.activeInHierarchy
                    && Box.EntityRecord.TryGetValue(entityHit.RecordPos, out entityInfo);
            }
            bool hasTile = Marks.TryGetTileMark(cell, out var tileHit);
            SelectedTiles tileInfo = default;
            if (hasTile)
            {
                hasTile = tileHit.Mark && tileHit.Mark.gameObject.activeInHierarchy
                    && Box.TileRecord.TryGetValue(tileHit.RecordPos, out tileInfo);
            }

            if (hasEntity && hasTile)
            {
                Marks.ShowHover(entityInfo, tileInfo);
                if (click)
                    Info.ShowCell(cell, entityInfo, tileInfo);
            }
            else if (hasEntity)
            {
                Marks.ShowHover(entityInfo);
                if (click)
                    Info.ShowEntities(cell, entityInfo);
            }
            else if (hasTile)
            {
                Marks.ShowHover(tileInfo);
                if (click)
                    Info.ShowTiles(tileInfo);
            }
            else
            {
                Marks.HideHover();
            }
        }
    }
}

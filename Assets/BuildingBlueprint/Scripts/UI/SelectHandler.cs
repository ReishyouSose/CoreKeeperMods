using Assets.BuildingBlueprint.Scripts.Components;
using Assets.BuildingBlueprint.Scripts.Core;
using Assets.BuildingBlueprint.Scripts.Enums;
using Assets.BuildingBlueprint.Scripts.Systems;
using PugTilemap;
using System;
using System.Collections.Generic;
using Unity.Entities;
using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.UI
{
    public class SelectHandler : MonoBehaviour
    {
        public UILinearLayoutContainer TileFilterContainer;
        public UILinearLayoutContainer EntityFilterContainer;
        public GameObject FilterContainer;
        public LinearLayoutUIComponent TileFilterLayout;
        public LinearLayoutUIComponent EntityFilterLayout;
        public UIFilterEntry FilterTemplate;
        public UIFilterEntry EntityFilterTemplate;

        // 选择操作符的选中标记：跟随最近一次选中的操作按钮，筛选器打开时特判到 Filter
        public Transform SelectingMark;
        public Transform FilterButton;

        // 筛选面板的两个总开关，状态直接由 Option.EntityEnabled / Option.TileEnabled 驱动
        public UICanEnableButton EntitySwitch;
        public UICanEnableButton TileSwitch;

        [HideInInspector]
        public HashSet<TileType> ExceptTiles;
        [HideInInspector]
        public SelectionLayer Layer;
        [HideInInspector]
        public SelectionOperator Operator;
        [HideInInspector]
        public HashSet<TileType> TileTarget;

        [HideInInspector]
        public SelectionOptionCD Option;
        public GameObject SelectingOperator;

        public bool IsCheck => Operator == SelectionOperator.Check;
        public bool IsClick => Operator == SelectionOperator.ClickAdd || Operator == SelectionOperator.ClickRemove;

        private void Awake()
        {
            TileTarget = new();
            Layer = SelectionLayer.Entity;
            Operator = SelectionOperator.Check;

            Array array = Enum.GetValues(typeof(TileType));
            ExceptTiles = new();
            foreach (var f in array)
                ExceptTiles.Add((TileType)f);

            FilterTemplate.gameObject.SetActive(false);
            EntityFilterTemplate.gameObject.SetActive(false);
            if (FilterContainer)
                FilterContainer.SetActive(false);
            BuildTileFilters();
            BuildEntityFilters();
        }

        public void OnFilterButtonStateChanged(UICanEnableButton button) => SetFilterContainer(button.Enable);

        private void Start()
        {
            // 列表是 Awake 里临时实例化的，等所有容器 Awake 完再排一次版
            if (TileFilterLayout)
                TileFilterLayout.RenderUIComponent(true);
            if (EntityFilterLayout)
                EntityFilterLayout.RenderUIComponent(true);
        }

        private static Transform ScrollContent(UILinearLayoutContainer container) =>
            container.GetComponent<UIScrollWindow>().scrollingContent.GetChild(0);

        private void BuildTileFilters()
        {
            if (!ScriptableData.TryGetDataBlocks<TileTargetDataBlock>(out var dataBlocks))
                return;

            var content = ScrollContent(TileFilterContainer);
            var datas = TileTargetDataBlock.GetSortedArray(dataBlocks);
            for (int i = 0; i < datas.Length; i++)
            {
                var filter = datas[i].TileType;
                var f = Instantiate(FilterTemplate, content);
                f.gameObject.SetActive(true);
                f.Init(filter, i);
                ExceptTiles.Remove(filter);
            }
        }

        private void BuildEntityFilters()
        {
            var content = ScrollContent(EntityFilterContainer);
            int i = 0;
            foreach (EntityTargetType type in Enum.GetValues(typeof(EntityTargetType)))
            {
                if (type == EntityTargetType.Max)
                    break;
                var f = Instantiate(EntityFilterTemplate, content);
                f.gameObject.SetActive(true);
                f.Init(type, i++);
            }
        }

        public void ChangeSelectionLayer()
        {
            BlueprintStateChangeClient.SwitchState(BlueprintUIAction.Layer, (int)(Layer == SelectionLayer.Tile ? SelectionLayer.Entity : SelectionLayer.Tile));
        }

        public void SetFilterContainer(bool open)
        {
            if (!FilterContainer)
                return;
            FilterContainer.SetActive(open);
            if (open)
            {
                // 打开筛选器时取消正在进行的框选，后续选择输入由客户端跳过
                BlueprintUI.Ins.Box.End();
                TileFilterLayout.RenderUIComponent(true);
                EntityFilterLayout.RenderUIComponent(true);
            }
            UpdateSelectingMark();
        }

        // 选中标记跟 Option.Operator 走；筛选按钮自己的状态由 UICanEnableButton 显示
        private void UpdateSelectingMark()
        {
            if (SelectingMark == null)
                return;
            var target = SelectingOperator != null ? SelectingOperator.transform : null;
            if (target == null)
                return;

            SelectingMark.position = target.position;
        }

        // 摊平后的 operator 按钮：按钮自己声明是哪个操作
        public void ChangeOperator(GameObject button)
        {
            if (!button.TryGetComponent<UIOperator>(out var op))
                return;
            SelectingOperator = button;
            BlueprintStateChangeClient.SwitchState(BlueprintUIAction.Operator, (int)op.Operator);
        }

        // 筛选行：物块/实体共用模板，按 IsEntityTarget 分发
        public void ChangeFilter(UIFilterEntry entry)
        {
            if (entry.IsEntityTarget)
                BlueprintStateChangeClient.SwitchState(BlueprintUIAction.EntityTarget, entry.Index);
            else
                BlueprintStateChangeClient.SwitchState(BlueprintUIAction.TileTarget, entry.Index);
        }

        public void ChangeTileFilter(int mode) =>
            BlueprintStateChangeClient.SwitchState(BlueprintUIAction.TileTarget, mode);

        public void ChangeEntityFilter(int mode) =>
            BlueprintStateChangeClient.SwitchState(BlueprintUIAction.EntityTarget, mode);

        // 筛选面板顶部的实体总开关
        public void ToggleEntityEnabled() =>
            BlueprintStateChangeClient.SwitchState(
                BlueprintUIAction.EntityEnabled, Option.EntityEnabled ? 0 : 1);

        // 筛选面板顶部的物块总开关
        public void ToggleTileEnabled() =>
            BlueprintStateChangeClient.SwitchState(
                BlueprintUIAction.TileEnabled, Option.TileEnabled ? 0 : 1);

        private void Update()
        {
            var oLayer = Option.Layer;
            if (oLayer != Layer)
            {
                Layer = oLayer;
                BlueprintUI.Ins.SwitchPreview(oLayer);
            }

            var op = (SelectionOperator)Option.Operator;
            if (op != Operator)
            {
                Operator = op;
                // 切出检查模式：锁定的蓝标跟着关掉
                if (op != SelectionOperator.Check && BlueprintUI.Ins)
                    BlueprintUI.Ins.ExitCheckMode();
            }
            UpdateSelectingMark();

            if (EntitySwitch != null && EntitySwitch.Enable != Option.EntityEnabled)
                EntitySwitch.SetState(Option.EntityEnabled);
            if (TileSwitch != null && TileSwitch.Enable != Option.TileEnabled)
                TileSwitch.SetState(Option.TileEnabled);
        }

        public void RefreshTileTarget(DynamicBuffer<TileTargetStateBuffer> buffer)
        {
            if (TileFilterLayout == null)
                return;
            foreach (Transform filter in TileFilterLayout.transform)
            {
                var f = filter.GetComponent<UIFilterEntry>();
                if (f == null)
                    continue;
                int index = f.Index;
                if (index < 0 || index >= buffer.Length)
                    continue;
                bool state = buffer[index].State;
                f.Enable.SetActive(state);
                f.Disable.SetActive(!state);
            }
        }

        public void RefreshEntityTarget(DynamicBuffer<EntityTargetStateBuffer> buffer)
        {
            if (EntityFilterLayout == null)
                return;
            foreach (Transform filter in EntityFilterLayout.transform)
            {
                var f = filter.GetComponent<UIFilterEntry>();
                if (f == null)
                    continue;
                int index = f.Index;
                if (index < 0 || index >= buffer.Length)
                    continue;
                bool state = buffer[index].State;
                f.Enable.SetActive(state);
                f.Disable.SetActive(!state);
            }
        }
    }
}

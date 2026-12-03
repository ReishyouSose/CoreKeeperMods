using Assets.BuildingBlueprint.Scripts.Core;
using CoreLib.Submodule.UserInterface.Interface;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.UI
{
    // 详情 / 检查面板：把"某格选了什么"展开成一排槽位或物块开关。
    // 只负责面板内的内容与显隐，不决定选中什么。
    public class InfoPanelHandler : MonoBehaviour
    {
        // ---- Inspector 引用 ----
        public GameObject InfoContainer;
        // 实体和物块共用同一个 checker 容器（UISelectedChecker 模板）
        public LinearLayoutUIComponent ItemLayout;
        public UISelectedChecker ItemSelector;

        // ---- 由 BlueprintUI 在 Awake 里注入 ----
        [HideInInspector] public BoxSelector Box;
        [HideInInspector] public MarkRenderer Marks;

        // 面板里当前展示的物块格（引用 record 内层字典，不拷贝）
        private Dictionary<TileCD, bool> currentTile;
        private int2 currentTileKey;
        // 单格实体检查器：当前格覆盖的所有实体
        private List<SelectedEntity> currentEntities;
        // 实体和物块各用一份 checker 列表，可以同时显示
        // 面板关闭时 GameObject 可能还没 Awake，列表必须提前建好
        private readonly List<UISelectedChecker> entitySelectors = new();
        private readonly List<UISelectedChecker> tileSelectors = new();

        private void Awake()
        {
            if (ItemSelector != null)
                tileSelectors.Add(ItemSelector);
            ItemLayout.gameObject.SetActive(false);
        }

        // 面板整体显隐
        public void SetVisible(bool visible)
        {
            InfoContainer.SetActive(visible);
            if (!visible)
            {
                ClearState();
                if (Marks)
                    Marks.HideCheck();
            }
        }

        // 收起面板并丢掉当前展示的格子引用
        public void Hide()
        {
            ClearState();
            InfoContainer.SetActive(false);
            if (Marks)
                Marks.HideCheck();
        }

        private void ClearState()
        {
            currentTile = null;
            currentEntities = null;
            currentTileKey = default;
            HideSelectors(entitySelectors);
            HideSelectors(tileSelectors);
        }

        private static void HideSelectors(List<UISelectedChecker> selectors)
        {
            if (selectors == null)
                return;
            for (int i = 0; i < selectors.Count; i++)
            {
                if (selectors[i].gameObject.activeSelf)
                    selectors[i].gameObject.SetActive(false);
            }
        }

        // 单格实体检查器：列出这一格覆盖的所有实体（叠放的地毯/箱子/装饰）
        public void ShowEntities(int2 cell, SerializeEntities check)
        {
            InfoContainer.SetActive(true);
            ItemLayout.gameObject.SetActive(true);
            ClearTiles();
            SetEntities(cell, check);
            ItemLayout.RenderUIComponent(true);
        }

        // 同一格实体 + 物块一起显示（两个总开关都开时）
        public void ShowCell(int2 cell, SerializeEntities entity, SelectedTiles tile)
        {
            InfoContainer.SetActive(true);
            ItemLayout.gameObject.SetActive(true);
            SetEntities(cell, entity);
            SetTiles(tile);
            ItemLayout.RenderUIComponent(true);
        }

        // 展开某个物块格的详情
        public void ShowTiles(SelectedTiles info)
        {
            InfoContainer.SetActive(true);
            ItemLayout.gameObject.SetActive(true);
            ClearEntities();
            SetTiles(info);
            ItemLayout.RenderUIComponent(true);
        }

        private void SetEntities(int2 cell, SerializeEntities check)
        {
            if (Marks)
                Marks.ShowCheck(check);
            currentEntities = Box != null ? Box.GetEntitiesAt(cell) : new();
            int i = 0;
            foreach (var entity in currentEntities)
            {
                if (entitySelectors.Count <= i)
                    entitySelectors.Add(Instantiate(ItemSelector, ItemLayout.transform));
                var selector = entitySelectors[i];
                selector.gameObject.SetActive(true);
                selector.SetEntity(entity, i, entity.Include);
                i++;
            }
            HideSelectorsFrom(entitySelectors, i);
        }

        private void SetTiles(SelectedTiles info)
        {
            if (Marks)
                Marks.ShowCheck(info);
            currentTile = info.Tiles;
            currentTileKey = info.Position;
            int i = 0;
            var except = Box.SelectHandler.ExceptTiles;
            foreach (var (tile, state) in currentTile)
            {
                if (tileSelectors.Count <= i)
                    tileSelectors.Add(Instantiate(ItemSelector, ItemLayout.transform));
                var selector = tileSelectors[i];
                selector.gameObject.SetActive(true);
                selector.Set(tile, i, except.Contains(tile.tileType), state);
                i++;
            }
            HideSelectorsFrom(tileSelectors, i);
        }

        private void ClearEntities()
        {
            currentEntities = null;
            HideSelectors(entitySelectors);
            if (Marks)
                Marks.HideCheck(false);
        }

        private void ClearTiles()
        {
            currentTile = null;
            currentTileKey = default;
            HideSelectors(tileSelectors);
            if (Marks)
                Marks.HideCheck(true);
        }

        private static void HideSelectorsFrom(List<UISelectedChecker> selectors, int from)
        {
            for (int j = from; j < selectors.Count; j++)
            {
                if (selectors[j].gameObject.activeSelf)
                    selectors[j].gameObject.SetActive(false);
            }
        }

        // 服务端增量（撤销/重做/清空）改了当前展示的物块/实体后，同步开关显示
        public void RefreshTileState()
        {
            if (Box == null)
                return;
            bool hasEntity = RefreshEntities();
            bool hasTile = RefreshTiles();
            if (!hasEntity && !hasTile)
            {
                Hide();
                return;
            }
            ItemLayout.RenderUIComponent(true);
        }

        private bool RefreshEntities()
        {
            if (currentEntities == null)
                return false;
            // O(面板上的实体数)：直接按身份查显示快照，不再重扫整个选区
            bool any = false;
            foreach (var selector in entitySelectors)
            {
                if (!selector.gameObject.activeSelf)
                    continue;
                if (!Box.TryGetEntity(selector.Entity, out var fresh))
                {
                    selector.gameObject.SetActive(false);
                    continue;
                }
                selector.RefreshEntity(fresh);
                any = true;
            }
            if (!any)
            {
                currentEntities = null;
                if (Marks)
                    Marks.HideCheck(false);
            }
            return any;
        }

        private bool RefreshTiles()
        {
            if (currentTile == null)
                return false;
            if (!Box.TileRecord.TryGetValue(currentTileKey, out var cell) || cell.Tiles == null)
            {
                // 该格已被撤销/取消选中：物块内容和蓝色检查标一起收掉
                currentTile = null;
                HideSelectors(tileSelectors);
                if (Marks)
                    Marks.HideCheck(true);
                return false;
            }
            currentTile = cell.Tiles;
            foreach (var selector in tileSelectors)
            {
                if (!selector.gameObject.activeSelf)
                    continue;
                if (currentTile.TryGetValue(selector.TileCD, out var state))
                    selector.RefreshState(state);
            }
            return true;
        }

        // 面板里点某个物块/实体：切换它是否会被保存
        public void ChangeIncludeState(UISelectedChecker selector)
        {
            if (Box == null)
                return;
            if (selector.IsEntity)
            {
                if (currentEntities == null)
                    return;
                Box.ChangeEntityState(selector.Entity);
                return;
            }
            if (currentTile == null)
                return;
            Box.ChangeTileState(currentTileKey, currentTile, selector);
        }
    }
}

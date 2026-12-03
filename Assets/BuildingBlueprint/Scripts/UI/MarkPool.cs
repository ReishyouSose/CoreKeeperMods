using System.Collections.Generic;
using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.UI
{
    // 蓝图 UI 共用的 mark 池：放置预览和选区显示轮流租用同一批 SpriteRenderer。
    public sealed class MarkPool
    {
        public SpriteRenderer Template { get; }
        public Transform Container { get; }

        private readonly List<SpriteRenderer> free = new();

        public MarkPool(SpriteRenderer template, Transform container)
        {
            Template = template;
            Container = container;
            if (Template != null)
                Template.gameObject.SetActive(false);
        }

        public MarkPoolLease Rent() => new(this);

        internal SpriteRenderer Take()
        {
            if (Template == null || Container == null)
                return null;

            SpriteRenderer slot = null;
            if (free.Count > 0)
            {
                int last = free.Count - 1;
                slot = free[last];
                free.RemoveAt(last);
            }
            if (slot == null)
                slot = Object.Instantiate(Template, Container);

            slot.transform.SetParent(Container, false);
            slot.gameObject.SetActive(true);
            return slot;
        }

        internal void Return(SpriteRenderer slot)
        {
            if (slot == null)
                return;
            slot.gameObject.SetActive(false);
            if (!free.Contains(slot))
                free.Add(slot);
        }

        // 放置模式会整体移动共享容器；退出时复位，选区仍按容器原点绘制。
        public void ResetContainer()
        {
            if (Container != null)
                Container.localPosition = Vector3.zero;
        }
    }

    public sealed class MarkPoolLease
    {
        private readonly MarkPool pool;
        private readonly Dictionary<int, List<SpriteRenderer>> layers = new();

        public MarkPoolLease(MarkPool pool)
        {
            this.pool = pool;
        }

        public SpriteRenderer Get(int layer, int index, int orderOffset)
        {
            if (pool == null)
                return null;
            if (!layers.TryGetValue(layer, out var list))
                layers[layer] = list = new List<SpriteRenderer>();

            while (list.Count <= index)
            {
                var slot = pool.Take();
                if (slot == null)
                    return null;
                list.Add(slot);
            }

            var result = list[index];
            if (!result.gameObject.activeSelf)
                result.gameObject.SetActive(true);
            if (pool.Template != null)
                result.sortingOrder = pool.Template.sortingOrder + orderOffset;
            return result;
        }

        public void DeactivateFrom(int layer, int used)
        {
            if (!layers.TryGetValue(layer, out var list))
                return;
            for (int i = used; i < list.Count; i++)
            {
                if (list[i].gameObject.activeSelf)
                    list[i].gameObject.SetActive(false);
            }
        }

        public void HideAll()
        {
            foreach (var list in layers.Values)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i].gameObject.activeSelf)
                        list[i].gameObject.SetActive(false);
                }
            }
        }

        public void ReleaseAll()
        {
            foreach (var list in layers.Values)
            {
                for (int i = 0; i < list.Count; i++)
                    pool.Return(list[i]);
            }
            layers.Clear();
        }
    }
}

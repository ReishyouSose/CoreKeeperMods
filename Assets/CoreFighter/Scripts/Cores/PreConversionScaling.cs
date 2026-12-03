using System.Collections.Generic;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace Assets.CoreFighter.Scripts.Cores
{
    // 标记：这个 prefab 的血量已经被我们放大过一次（防止事件重复触发时叠乘）。
    public struct EnemyHealthScaledCD : IComponentData { }

    // Drops / EnemyHealth 这两个倍率在运行时都没有接缝，只能在初始化阶段一次性处理：
    // - Drops：转换前改 Manager.mod.LootTable 里的掉落表（转换时会被打成 LootTableBankCD blob）；
    // - EnemyHealth：prefab 转换后改 prefab 实体上的 HealthCD（实例生成时按 prefab 复制）。
    // 所以两者都是"改完要重启 / 重载世界才生效"。
    internal static class PreConversionScaling
    {
        // LootInfo.amount 的取值上限（原版 [MinMax(1, 100)]）。
        private const int MaxLootAmount = 100;

        private static readonly HashSet<LootTableID> enemyTables = new();
        private static readonly HashSet<LootTableID> bossTables = new();
        // 已经处理过的那份掉落表列表，用来防止同一份表被重复放大。
        private static List<LootTable> scaledTables;

        #region Drops
        // ECSManager.BeforeInitialEntityConversion 回调：转换前唯一能改掉落表的地方。
        public static void BeforeConversion()
        {
            var tables = Manager.mod != null ? Manager.mod.LootTable : null;
            if (tables == null || ReferenceEquals(tables, scaledTables))
                return;
            scaledTables = tables;

            // 开关关掉时也要像没改过一样，所以先收集、再决定要不要改
            CollectLootTables();

            if (!FighterConfig.TryGetValue<int>(FighterCategory.Drops, out var multiplier))
                return;
            bool bossOnly = FighterConfig.TryGetValue<bool>(FighterCategory.Drops, out var only, "BossOnly") && only.Value;
            int mult = math.clamp(multiplier.Value, 1, 10);
            if (mult <= 1 && !bossOnly)
                return;

            for (int i = 0; i < tables.Count; i++)
            {
                var table = tables[i];
                if (table == null)
                    continue;
                bool boss = bossTables.Contains(table.id);
                bool enemy = enemyTables.Contains(table.id);
                if (!boss && !enemy)
                    continue;
                if (bossOnly && !boss)
                    continue;
                Scale(table.lootInfos, mult);
                Scale(table.guaranteedLootInfos, mult);
            }
        }

        // 从所有 prefab 上收集"敌人/ Boss 会用到的掉落表 id"。
        private static void CollectLootTables()
        {
            enemyTables.Clear();
            bossTables.Clear();
            var list = PugDatabase.entityMonobehaviours;
            if (list == null)
                return;
            for (int i = 0; i < list.Count; i++)
            {
                var data = list[i];
                if (data?.ObjectInfo?.prefabInfo?.authoringRef.TryGet(out var authoring) != true)
                    continue;
                var prefab = authoring.prefab;
                if (prefab == null || !prefab.TryGetComponent<DropLootAuthoring>(out var drop) || !drop.hasLootTable)
                    continue;
                if (prefab.TryGetComponent<BossAuthoring>(out var boss) && boss.enabled)
                    bossTables.Add(drop.lootTableID);
                else if (IsEnemy(prefab))
                    enemyTables.Add(drop.lootTableID);
            }
        }

        private static void Scale(List<LootInfo> infos, int mult)
        {
            if (infos == null)
                return;
            for (int i = 0; i < infos.Count; i++)
            {
                var loot = infos[i];
                loot.amount.min = math.clamp(loot.amount.min * mult, 1, MaxLootAmount);
                loot.amount.max = math.clamp(loot.amount.max * mult, 1, MaxLootAmount);
                if (loot.amount.max < loot.amount.min)
                    loot.amount.max = loot.amount.min;
            }
        }
        #endregion

        #region EnemyHealth
        // prefab 转换完成后（API.Authoring.OnObjectTypeAdded）放大 HealthCD。
        public static void ApplyEnemyHealth(Entity entity, GameObject authoring, EntityManager entityManager)
        {
            if (authoring == null)
                return;
            if (!FighterConfig.TryGetValue<float>(FighterCategory.EnemyHealth, out var multiplier))
                return;
            // 牲畜（牛/鸡之类的 CattleAuthoring）不算敌人，血量和掉落都不该被放大
            if (IsCattle(authoring))
                return;
            bool boss = authoring.TryGetComponent<BossAuthoring>(out var bossAuthoring) && bossAuthoring.enabled;
            bool enemy = authoring.TryGetComponent<EnemyAuthoring>(out var enemyAuthoring) && enemyAuthoring.enabled;
            if (!enemy && !boss)
                return;
            bool bossOnly = FighterConfig.TryGetValue<bool>(FighterCategory.EnemyHealth, out var only, "BossOnly") && only.Value;
            if (bossOnly && !boss)
                return;
            if (!entityManager.HasComponent<HealthCD>(entity) || entityManager.HasComponent<EnemyHealthScaledCD>(entity))
                return;

            var health = entityManager.GetComponentData<HealthCD>(entity);
            if (health.maxHealth <= 0)
                return;
            int max = math.max(1, (int)math.round(health.maxHealth * multiplier.Value));
            if (max == health.maxHealth)
                return;
            // 按原比例缩放当前血量：prefab 的 startHealth 可能只是 maxHealth 的一部分
            health.health = math.max(1, (int)math.round((double)health.health * max / health.maxHealth));
            health.maxHealth = max;
            entityManager.SetComponentData(entity, health);
            entityManager.AddComponent<EnemyHealthScaledCD>(entity);
        }
        #endregion

        private static bool IsEnemy(GameObject prefab)
            => prefab.TryGetComponent<EnemyAuthoring>(out var enemy) && enemy.enabled && !IsCattle(prefab);

        private static bool IsCattle(GameObject prefab)
            => prefab.TryGetComponent<CattleAuthoring>(out var cattle) && cattle.enabled;
    }
}

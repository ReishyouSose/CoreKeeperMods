using Pug.Properties;
using System.Collections.Generic;
using Unity.Entities;

namespace Assets.BuildingBlueprint.Scripts.Core
{
    // 实体侧筛选的共享判定，客户端预览和服务端权威扫描必须用同一套。
    public static class EntityFilter
    {
        // 当前 variation 是否属于“墙挂形态”。
        // 用 PlaceableObject/canPlaceOnSideOfWall，和原版 DestroyIfNotOnTile 的墙饰判定同源。
        public static bool IsWallDecor(
            EntityManager entityManager,
            BlobAssetReference<PugDatabase.PugDatabaseBank> database,
            Dictionary<(ObjectID, int), bool> cache,
            ObjectID objectID,
            int variation)
        {
            var key = (objectID, variation);
            if (cache.TryGetValue(key, out bool cached))
                return cached;

            bool result = false;
            var prefab = PugDatabase.GetPrimaryPrefabEntity(objectID, database, variation);
            if (prefab != Entity.Null
                && entityManager.Exists(prefab)
                && entityManager.HasComponent<ObjectPropertiesCD>(prefab))
            {
                var props = entityManager.GetComponentData<ObjectPropertiesCD>(prefab);
                result = props.IsValid
                    && props.Has(PropertyID.PlaceableObject.placeableObject)
                    && props.Has(PropertyID.PlaceableObject.canPlaceOnSideOfWall);
            }

            cache[key] = result;
            return result;
        }
    }
}

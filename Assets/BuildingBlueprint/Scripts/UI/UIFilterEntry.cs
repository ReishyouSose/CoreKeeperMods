using Assets.BuildingBlueprint.Scripts.Enums;
using I2.Loc;
using PugTilemap;
using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.UI
{
    // 物块/实体筛选列表共用的一行。
    // 文本要到实例化、设置好目标类型之后再写，不能拿模板上缓存的旧文本去拼。
    public class UIFilterEntry : ButtonUIElement
    {
        public GameObject Enable;
        public GameObject Disable;

        [HideInInspector]
        public TileType TileType;
        [HideInInspector]
        public int Index;
        [HideInInspector]
        public bool IsEntityTarget;
        [HideInInspector]
        public EntityTargetType EntityTarget;

        protected override void Awake()
        {
            Enable.SetActive(false);
            Disable.SetActive(true);
            base.Awake();
        }

        // 物块筛选行
        public void Init(TileType type, int index)
        {
            IsEntityTarget = false;
            TileType = type;
            Index = index;
            text.SetText(BuildingBlueprint.Key + "TileType/" + type);
            Enable.SetActive(false);
            Disable.SetActive(true);
        }

        // 实体筛选/附加数据行
        public void Init(EntityTargetType type, int index)
        {
            IsEntityTarget = true;
            EntityTarget = type;
            Index = index;
            text.SetText(BuildingBlueprint.Key + "EntityTarget/" + type);
            string desc = text.GetText() + "Desc";
            if (LocalizationManager.TryGetTranslation(desc, out _))
            {
                showHoverDesc = true;
                optionalHoverDesc = desc;
            }
            Enable.SetActive(false);
            Disable.SetActive(true);
        }
    }
}

using Assets.BuildingBlueprint.Scripts.Enums;
using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.UI
{

    public class UIBuildingProperty : MonoBehaviour
    {
        public BuildingSortKey Key;
        public SpriteRenderer Line;
        public bool CanDisable;
        public PugText Text;
        public SortState State { get; private set; }
        public SpriteRenderer Enable;
        public SpriteRenderer Disable;
        public SpriteRenderer Ascending;
        public SpriteRenderer Descending;

        // 状态循环：Enable -> Asc -> Desc -> Disable -> Enable
        public static SortState NextState(SortState state, bool canDisable)
        {
            switch (state)
            {
                case SortState.Enabled:
                    return SortState.Ascending;
                case SortState.Ascending:
                    return SortState.Descending;
                case SortState.Descending:
                    return canDisable ? SortState.Disabled : SortState.Enabled;
                case SortState.Disabled:
                default:
                    return SortState.Enabled;
            }
        }

        public void SetState(SortState state)
        {
            var max = CanDisable ? SortState.Disabled : SortState.Enabled;
            if ((int)state > (int)max)
                state = max;
            State = state;
            Ascending.gameObject.SetActive(state == SortState.Ascending);
            Descending.gameObject.SetActive(state == SortState.Descending);
            Enable.gameObject.SetActive(state == SortState.Enabled);
            Disable.gameObject.SetActive(state == SortState.Disabled);
        }

        // 由 SaveHandler 统一决定当前唯一排序维度
        public void SwitchState()
        {
            var handler = GetComponentInParent<SaveHandler>();
            if (handler != null)
                handler.SwitchSort(this);
            else
                SetState(NextState(State, CanDisable));
        }

        private void Awake()
        {
            SetState(CanDisable ? SortState.Enabled : SortState.Ascending);
        }
    }
}

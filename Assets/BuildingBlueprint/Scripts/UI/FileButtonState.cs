using Assets.BuildingBlueprint.Scripts.Enums;
using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.UI
{
    // 挂在文件按钮上，由 SaveHandler 统一广播当前状态并刷新启用/置灰。
    [RequireComponent(typeof(UICanEnableButton))]
    public sealed class FileButtonState : MonoBehaviour
    {
        public FileButtonCondition AllowCondition;

        private UICanEnableButton button;

        public void Refresh(FileButtonCondition current)
        {
            if (button == null)
                button = GetComponent<UICanEnableButton>();
            if (button == null)
                return;

            bool enable = (current & AllowCondition) == AllowCondition;
            if (button.Enable != enable)
                button.SetState(enable);
        }

        private void OnValidate()
        {
            if (AllowCondition == FileButtonCondition.None)
                Debug.LogWarning($"[BuildingBlueprint] {name}: FileButtonState.AllowCondition 未设置，按钮会始终启用", this);
        }
    }
}

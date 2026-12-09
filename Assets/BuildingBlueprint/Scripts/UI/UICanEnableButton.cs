using UnityEngine;
using UnityEngine.Events;

namespace Assets.BuildingBlueprint.Scripts.UI
{
    public class UICanEnableButton : ButtonUIElement
    {
        public SpriteRenderer EnableSR;
        public SpriteRenderer DisableSR;
        public bool Enable;
        public UnityEvent<UICanEnableButton> OnStateChange;
        public bool DisableAutoSwitch;
        // 只用于“可用/不可用”型按钮：关闭时连点击一起屏蔽。
        // 筛选/搜索这类按钮的 Enable 表示选中状态，关闭时仍要能点击，所以保持 false。
        public bool RequireEnabledToClick;

        protected override void Awake()
        {
            base.Awake();
            ApplyEnableVisual();
        }
        public override void OnLeftClicked(bool mod1, bool mod2)
        {
            if (!canBeClicked)
                return;
            if (RequireEnabledToClick && !Enable)
                return;
            if (!DisableAutoSwitch)
                SwitchState();
            base.OnLeftClicked(mod1, mod2);
        }

        public void SwitchState()
        {
            Enable = !Enable;
            ApplyEnableVisual();
            OnStateChange?.Invoke(this);
        }
        public void SetState(bool enable)
        {
            Enable = enable;
            ApplyEnableVisual();
            OnStateChange?.Invoke(this);
        }

        private void ApplyEnableVisual()
        {
            if (EnableSR != null)
                EnableSR.gameObject.SetActive(Enable);
            if (DisableSR != null)
                DisableSR.gameObject.SetActive(!Enable);
        }
    }
}

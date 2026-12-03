using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.UI
{
    // 多个按钮共享同一个 SelectedMark：
    // 操作按钮按“当前选中的 operator”定位，而不是按鼠标 hover / UI focus。
    // 没有 UIOperator 的旧用法仍然按 currentSelectedUIElement 工作。
    public class UISelectingState : MonoBehaviour
    {
        public SpriteRenderer sr;

        private bool selected;
        private UIOperator op;
        private SelectHandler handler;

        private void Awake()
        {
            op = GetComponent<UIOperator>();
            handler = GetComponentInParent<SelectHandler>();
        }

        private void Start()
        {
            // 初始没有选中项时先收掉，避免标记停在模板位置
            if (sr != null && !IsNowSelected() && !AnyLogicalSelected())
                sr.enabled = false;
        }

        private void LateUpdate()
        {
            if (sr == null)
                return;
            bool now = IsNowSelected();
            if (now)
            {
                var p = sr.transform.position;
                var selfPos = transform.position;
                sr.transform.position = new Vector3(selfPos.x, selfPos.y, p.z);
                sr.enabled = true;
            }
            else if (selected && !AnyLogicalSelected())
            {
                // 选中项换到别的共享标记按钮时不要在这里关，
                // 否则同一帧里先后执行的顺序会让新按钮的标记被旧按钮关掉。
                sr.enabled = false;
            }
            selected = now;
        }

        private void OnDisable()
        {
            if (selected && sr != null && !AnyLogicalSelected())
                sr.enabled = false;
            selected = false;
        }

        private bool IsNowSelected()
        {
            if (op != null && handler != null)
                return (int)op.Operator == handler.Option.Operator;
            return Manager.ui.currentSelectedUIElement == GetComponent<UIelement>();
        }

        private bool AnyLogicalSelected()
        {
            if (op != null && handler != null)
            {
                var operators = handler.GetComponentsInChildren<UIOperator>(true);
                for (int i = 0; i < operators.Length; i++)
                {
                    if (operators[i] != null && (int)operators[i].Operator == handler.Option.Operator)
                        return true;
                }
                return false;
            }
            return IsSelectingState(Manager.ui.currentSelectedUIElement);
        }

        private static bool IsSelectingState(UIelement element) =>
            element != null && element.GetComponent<UISelectingState>() != null;
    }
}

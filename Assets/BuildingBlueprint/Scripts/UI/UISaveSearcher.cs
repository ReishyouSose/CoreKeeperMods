using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.UI
{
    public class UISaveSearcher : TextInputField
    {

        public GameObject Buttons;
        public GameObject Bar;
        public UICanEnableButton Building;
        public UICanEnableButton Directory;
        public UICanEnableButton Folder;
        public UICanEnableButton Extra;
        public BoxCollider Collider;

        public bool SearchBuilding => Building.Enable;
        public bool SearchFolder => Folder.Enable;
        public bool SearchExtra => Extra.Enable;
        public bool SearchDirectory => Directory.Enable;

        // 搜索 hint 的本地化文本是“在 {0} 中查找”，这里把当前目录名传进去。
        public void SetSearchScope(string scope)
        {
            if (hintText == null)
                return;
            hintText.formatFields = new[] { scope ?? string.Empty };
            // 输入框为空时才显示 hint；有内容时让 TextInputField 自己保持隐藏
            if (pugText != null && !string.IsNullOrEmpty(pugText.GetText()))
                return;
            hintText.Render(hintString, false, true);
        }
        public void SwitchAdvance(UICanEnableButton button)
        {
            var open = button.Enable;
            Bar.SetActive(!open);
            Buttons.SetActive(open);
            Collider.enabled = !open;
        }
    }
}

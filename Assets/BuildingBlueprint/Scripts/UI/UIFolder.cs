using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.UI
{
    public class UIFolder : ButtonUIElement
    {
        [HideInInspector]
        public string Header;

        public UIInputBox Input;
        public PugText Size;

        private BoxCollider inputCollider;
        private BoxCollider rowCollider;
        private bool renaming;
        private SaveHandler handler;

        protected override void Awake()
        {
            base.Awake();
            handler = GetComponentInParent<SaveHandler>();
            rowCollider = GetComponent<BoxCollider>();
            if (rowCollider == null)
            {
                // 预制件里行碰撞箱被误删时补一个，否则整个文件夹条目无法选中
                rowCollider = gameObject.AddComponent<BoxCollider>();
                rowCollider.size = new Vector3(21.5f, 1f, 1f);
            }
            if (Input != null)
            {
                inputCollider = Input.GetComponent<BoxCollider>();
                if (inputCollider != null)
                    inputCollider.enabled = false;
                // 没按 Rename 前，即使碰撞箱被点到也不进入输入
                Input.AllowInput = () => renaming;
            }
        }

        protected override void LateUpdate()
        {
            base.LateUpdate();
            // 兜底：非重命名时输入框碰撞箱不能盖住条目碰撞箱
            if (rowCollider == null)
                rowCollider = GetComponent<BoxCollider>();
            if (inputCollider == null && Input != null)
                inputCollider = Input.GetComponent<BoxCollider>();

            if (renaming)
            {
                if (rowCollider != null)
                    rowCollider.enabled = false;
                if (inputCollider != null)
                    inputCollider.enabled = true;
            }
            else
            {
                if (inputCollider != null)
                    inputCollider.enabled = false;
                if (rowCollider != null)
                    rowCollider.enabled = true;
            }
        }

        public override void OnLeftClicked(bool mod1, bool mod2)
        {
            if (handler != null && canBeClicked)
            {
                var (ctrl, shift) = SaveHandler.GetSelectionModifiers();
                handler.SelectFolder(this, ctrl, shift);
            }
            // 保留点击音效/通用事件；FolderTemplate 上的旧 SelectFolder 绑定已移除
            base.OnLeftClicked(mod1, mod2);
        }

        public void Bind(string header, int size)
        {
            Header = header;
            if (!renaming && inputCollider != null)
                inputCollider.enabled = false;
            int slash = header != null ? header.LastIndexOf('/') : -1;
            var name = slash >= 0 ? header[(slash + 1)..] : header;
            Input.SetInputText(name ?? string.Empty);
            // 克隆行如果引用丢了/串到模板上，兜底找本行自己的 Size 文本
            if (Size == null || !Size.transform.IsChildOf(transform))
            {
                var sizeTransform = transform.Find("Size");
                if (sizeTransform != null)
                    Size = sizeTransform.GetComponent<PugText>();
            }
            if (Size != null)
            {
                Size.SetText(size.ToString());
                Size.Render(false, true);
            }
        }

        public void BeginRename()
        {
            if (Input == null)
                return;
            renaming = true;
            if (rowCollider != null)
                rowCollider.enabled = false;
            if (inputCollider == null)
                inputCollider = Input.GetComponent<BoxCollider>();
            if (inputCollider != null)
                inputCollider.enabled = true;
            Input.AllowInput = () => renaming;
            Input.OnLeftClicked(false, false);
        }

        public void EndRename()
        {
            if (Input == null)
                return;
            renaming = false;
            if (inputCollider != null)
                inputCollider.enabled = false;
            if (rowCollider != null)
                rowCollider.enabled = true;
            Input.AllowInput = () => renaming;
        }
    }
}

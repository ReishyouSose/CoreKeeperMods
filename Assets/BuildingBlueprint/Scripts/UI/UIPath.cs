using System.Collections.Generic;
using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.UI
{
    public class UIPath : ButtonUIElement
    {
        private float maxWidth;
        private string fullPath;
        private bool initialized;

        protected override void Awake()
        {
            base.Awake();
            Initialize();
        }

        private void Initialize()
        {
            if (initialized)
                return;
            initialized = true;
            if (text == null)
                return;
            maxWidth = text.maxWidth;
            text.maxWidth = 0f;
        }

        public void SetPath(string displayPath, string fullDisplayPath)
        {
            Initialize();
            fullPath = fullDisplayPath;
            if (text != null)
                text.Render(displayPath, false, true);
        }

        public bool Fits(string path)
        {
            Initialize();
            if (text == null || maxWidth <= 0f)
                return true;
            text.Render(path, false, true);
            return text.dimensions.width <= maxWidth;
        }
        public override TextAndFormatFields GetHoverTitle()
        {
            return null;//暂时重写来禁用，没有官方api来获取绝对路径，PugMod 的 IConfigFilesystem 也没有暴露绝对路径，暂时不实现复制。
            //return base.GetHoverTitle();
        }
        public override List<TextAndFormatFields> GetHoverDescription()
        {
            if (string.IsNullOrEmpty(fullPath))
                return base.GetHoverDescription();
            return new()
            {
                new()
                {
                    text = fullPath,
                    dontLocalize = true,
                    color = Color.white,
                }
            };
        }

        public void CopyFullPath()
        {
            // PugMod 的 IConfigFilesystem 没有暴露绝对路径，暂时不实现复制。
        }
    }
}

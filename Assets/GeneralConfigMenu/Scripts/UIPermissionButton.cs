using System.Collections;
using UnityEngine;

namespace Assets.GeneralConfigMenu.Scripts
{
    public class UIPermissionButton : ButtonUIElement
    {
        public SpriteRenderer SR;
        private readonly static WaitForSeconds _waitForSeconds0_1 = new(0.1f);
        private Color origin;
        private void Start()
        {
            origin = SR.color;
        }
        public void ShowUnEditableWarning()
        {
            StartCoroutine(UnEditableWarning());
        }
        private IEnumerator UnEditableWarning()
        {
            for (int i = 0; i < 3; i++)
            {
                SR.color = Color.red;
                yield return _waitForSeconds0_1;
                SR.color = origin;
                yield return _waitForSeconds0_1;
            }
        }
    }
}

using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.UI
{
    public class UISimpleLayer : MonoBehaviour
    {
        // Gap 的正负表示排列方向，Max 表示对应方向上的最大绝对偏移。
        // 例如 Gap=(-1.25,-1.25)、Max=(-7.5, 0)：从左往右反向排，每 7 个换行，向下换行。
        public Vector2 Gap;
        public Vector2 Max;
        public void Layer()
        {
            float gx = Gap.x, gy = Gap.y;
            if (gx == 0 && gy == 0)
                return;
            float mx = Mathf.Abs(Max.x);
            float my = Mathf.Abs(Max.y);
            float x = 0, y = 0;
            foreach (Transform t in transform)
            {
                if (!t.GetComponent<UIelement>())
                    continue;
                var p = t.transform.localPosition;
                p.x = x;
                p.y = y;
                t.transform.localPosition = p;
                x += gx;
                if (mx > 0f && Mathf.Abs(x) >= mx)
                {
                    x = 0;
                    y += gy;
                }
                if (my > 0f && Mathf.Abs(y) >= my)
                    y = 0;
            }
        }
        private void OnValidate()
        {
            Layer();
        }
        private void OnEnable()
        {
            Layer();
        }
    }
}

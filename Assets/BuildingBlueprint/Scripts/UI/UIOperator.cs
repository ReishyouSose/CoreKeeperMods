using Assets.BuildingBlueprint.Scripts.Enums;
using I2.Loc;
using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.UI
{
    // 挂在选择操作按钮上。UI 已摊平，按钮只声明自己是哪个 operator。
    [RequireComponent(typeof(ButtonUIElement))]
    public class UIOperator : MonoBehaviour
    {
        public SelectionOperator Operator;

        private void Awake()
        {
            var button = GetComponent<ButtonUIElement>();
            button.showHoverTitle = true;
            var term = Term(Operator);
            button.optionalTitle = new()
            {
                mTerm = term
            };
            term += "Desc";
            button.showHoverDesc = LocalizationManager.TryGetTranslation(term, out _);
            if (button.showHoverDesc)
            {
                button.optionalHoverDesc = new()
                {
                    mTerm = term
                };
            }
        }

        public static string Term(SelectionOperator op) =>
            BuildingBlueprint.Key + "SelectOperator/" + op;
    }
}

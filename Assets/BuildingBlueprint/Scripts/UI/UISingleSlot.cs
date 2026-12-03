using Pug.UnityExtensions;

namespace Assets.BuildingBlueprint.Scripts.UI
{
    public class UISingleSlot : SlotUIBase
    {
        public ContainedObjectsBuffer Contained
        {
            get => contained;
            set
            {
                SetContainer(value);
                SetIcon(PugDatabase.GetObjectInfo(value.objectID, value.variation));
            }
        }
        private ContainedObjectsBuffer contained;

        protected override ContainedObjectsBuffer GetSlotObject() => contained;
        public void SetContainer(ContainedObjectsBuffer newOne) => contained = newOne;
        public void SetIcon(ObjectInfo info)
        {
            icon.sprite = info.icon;
            icon.transform.localPosition = info.iconOffset;

            // 如果这个 slot 的 icon 配了 IconSkin，重新套一次当前皮肤，
            // 否则这里刚赋的原始 item icon 会把皮肤覆盖掉。
            if (iconSkin == null)
                iconSkin = icon.GetComponent<ButtonIconSkin>();
            if (iconSkin != null)
                iconSkin.ApplyFromRoot();
        }

        private ButtonIconSkin iconSkin;
    }
}

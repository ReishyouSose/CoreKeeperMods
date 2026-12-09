using CoreLib.Submodule.ControlMapping;
using Rewired;

namespace Assets.BuildingBlueprint.Scripts.Core
{
    // 蓝图 UI 的快捷键动作名与注册。
    public static class BlueprintKeybinds
    {
        private const string Prefix = "BuildingBlueprint_";

        public const string OpenUI = Prefix + "OpenUI";
        public const string Undo = Prefix + "Undo";
        public const string Redo = Prefix + "Redo";
        public const string Rotate = Prefix + "Rotate";
        public const string FlipH = Prefix + "FlipH";
        public const string FlipV = Prefix + "FlipV";
        public const string Cut = Prefix + "Cut";
        public const string Copy = Prefix + "Copy";
        public const string Paste = Prefix + "Paste";
        public const string CopyBlueprint = Prefix + "CopyBlueprint";
        public const string Delete = Prefix + "Delete";
        public const string Favorite = Prefix + "Favorite";
        public const string NewFolder = Prefix + "NewFolder";
        public const string Rename = Prefix + "Rename";

        public static void Register(int categoryId)
        {
            ControlMappingModule.AddKeyboardBind(OpenUI, KeyboardKeyCode.B, categoryId: categoryId);
            ControlMappingModule.AddKeyboardBind(Undo, KeyboardKeyCode.Z,
                ModifierKey.Control, categoryId: categoryId);
            ControlMappingModule.AddKeyboardBind(Redo, KeyboardKeyCode.Y,
                ModifierKey.Control, categoryId: categoryId);
            ControlMappingModule.AddKeyboardBind(Rotate, KeyboardKeyCode.R, categoryId: categoryId);
            ControlMappingModule.AddKeyboardBind(FlipH, KeyboardKeyCode.H, categoryId: categoryId);
            ControlMappingModule.AddKeyboardBind(FlipV, KeyboardKeyCode.V, categoryId: categoryId);
            ControlMappingModule.AddKeyboardBind(Cut, KeyboardKeyCode.X,
                ModifierKey.Control, categoryId: categoryId);
            ControlMappingModule.AddKeyboardBind(Copy, KeyboardKeyCode.C,
                ModifierKey.Control, categoryId: categoryId);
            ControlMappingModule.AddKeyboardBind(Paste, KeyboardKeyCode.V,
                ModifierKey.Control, categoryId: categoryId);
            ControlMappingModule.AddKeyboardBind(CopyBlueprint, KeyboardKeyCode.C,
                ModifierKey.Control, ModifierKey.Shift, categoryId: categoryId);
            ControlMappingModule.AddKeyboardBind(Delete, KeyboardKeyCode.D,
                ModifierKey.Control, categoryId: categoryId);
            ControlMappingModule.AddKeyboardBind(Favorite, KeyboardKeyCode.F,
                ModifierKey.Control, categoryId: categoryId);
            ControlMappingModule.AddKeyboardBind(NewFolder, KeyboardKeyCode.N,
                ModifierKey.Control, categoryId: categoryId);
            ControlMappingModule.AddKeyboardBind(Rename, KeyboardKeyCode.R,
                ModifierKey.Control, categoryId: categoryId);
        }
    }
}

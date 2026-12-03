using Unity.Mathematics;

namespace Assets.BuildingBlueprint.Scripts.Core
{
    // 选区里"一个格子"的公共行为。entity / tile 两种记录都实现它，
    // UI 侧就能用 where T : struct, ISelectionEntry&lt;T&gt; 写一份逻辑（struct + 泛型约束不会装箱）。
    public interface ISelectionEntry<T> where T : struct, ISelectionEntry<T>
    {
        int2 Position { get; }
        // 用哪种贴图（entity / tile）。
        bool IsTile { get; }
        // 这一格要画几个 mark。
        int MarkCount { get; }
        bool IsEmpty { get; }

        // 第 index 个 mark 的显示偏移与尺寸（实体也按单元格拆成 1×1）。
        void GetMark(int index, out float2 offset, out int2 size);
        // 单选 hover 指示器（光标所在的那一格）。
        void GetHoverMark(out float2 offset, out int2 size);

        // 深拷贝，避免和 record / box 共享内层集合。
        T Copy();
        // Add 运算：把自己和 other 合并。
        void MergeFrom(in T other);
        // Subtract 运算：从自己里去掉 other。
        void RemoveAll(in T other);
        // Intersect 运算：只保留与 other 重合的部分（tile 是 key 层过滤，内容不变）。
        void KeepOnly(in T other);
    }
}

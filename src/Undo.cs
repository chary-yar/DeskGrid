using System.Collections.Generic;
using System.Windows;

namespace DeskGrid
{
    public enum UndoKind
    {
        Reorder,
        MoveItem,
        RemoveItem,
        MoveFence,
        ResizeFence,
        DeleteFence,
        ApplyLayout
    }

    /// <summary>一次可撤销操作的快照。撤销栈仅保存在内存中，退出后由孤儿文件清理兜底。</summary>
    public class UndoAction
    {
        public UndoKind Kind;
        public string FenceId;
        public string ItemId;
        public int OldIndex;
        public int NewIndex;
        public string SourceFenceId;
        public string TargetFenceId;
        public ItemConfig Item;
        public Rect OldRect;
        public Rect NewRect;
        public FenceConfig DeletedFence;
        public int DeletedIndex;
        public List<FenceLayout> PrevSlots;
        public string Description;
    }
}
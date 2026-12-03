using Assets.BuildingBlueprint.Scripts.Enums;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.NetCode;

namespace Assets.BuildingBlueprint.Scripts.Components
{
    // 客户端 -> 服务端：所有“选择操作”共用一个 RPC，字段按 Op 复用（和 PlaceCommand 一样）。
    // 注意：玩家的选择状态切换（Open/Layer/Operator/TileTarget/Place）仍然走 BlueprintStateChangeRpc，
    // 不在这里；这里是真正改变选区内容的操作。
    //
    // 字段复用表：
    //   Commit      : A=Start, B=End, Layer, Operator
    //   Undo        : Flag=Redo
    //   Clear       : Layer, Flag=All
    //   Tile        : A=Pos, Num1=Tileset | TileType<<16
    //   Click       : A=Cell, Layer, Operator
    //   Save/Destroy/DisplaySync : 无附加
    //   EntityState : A=Position, Direction, Include, Num1=ObjectID, Variation, Num2=GhostID, Num3=GhostSpawnTick
    public enum SelectOperate : byte
    {
        Commit,
        Undo,
        Clear,
        Tile,
        Click,
        Save,
        Destroy,
        EntityState,
        DisplaySync,
    }

    public struct SelectOperateRPC : IRpcCommand
    {
        // ---- Flags 位布局（一个 uint 拆成多个小字段）----
        // 每个 XxxShift = 这个字段的“起始位”；XxxMask = 它占几位（0x3=2位，0xF=4位，0xFFFF=16位）。
        // 读： (Flags >> XxxShift) & XxxMask
        // 写： ((uint)value & XxxMask) << XxxShift
        //
        //   bit 31        30 29                                    14 13 12 11 10 9  8  7  6 5  4  3    0
        //        [ 空闲 2 位 ][        Variation (16 位)              ][DirY][DirX][I][F][O(3)][L][Op(4)]
        //                       ↑位14                                               ↑10↑9 ↑8 ↑7  ↑5  ↑0
        //
        //   Op=操作类型  L=Layer  O=Operator(3 位，含 Exclude)  F=Flag(Redo/All)  I=Include  DirX/DirY=方向符号
        private const int OpShift = 0;
        private const uint OpMask = 0xF;              // 4 位：0..15（当前 9 个操作）
        private const int LayerShift = 4;
        private const uint LayerMask = 0x1;           // 1 位：Entity=0 / Tile=1
        private const int OperatorShift = 5;
        private const uint OperatorMask = 0x7;        // 3 位：SelectionOperator 0..7
        private const int FlagShift = 8;
        private const uint FlagMask = 0x1;            // 1 位：Undo=Redo / Clear=All
        private const int IncludeShift = 9;
        private const uint IncludeMask = 0x1;         // 1 位：EntityState 的 Include
        private const int DirXShift = 10;
        private const int DirYShift = 12;
        private const uint DirMask = 0x3;             // 每轴 2 位：0=0, 1=+1, 2=-1（无符号放不下 -1，用 2 代替）
        private const int VariationShift = 14;
        private const uint VariationMask = 0xFFFF;    // 16 位：0..65535

        public Entity Player;
        public int ID;
        public uint Flags;
        // Commit.Start / Click.Cell / Tile.Pos / EntityState.Position
        public int2 A;
        // Commit.End
        public int2 B;
        // Tile: 低 16 位 = Tileset，高 16 位 = TileType；EntityState: 整个 = ObjectID
        public uint Num1;
        // EntityState: GhostID
        public uint Num2;
        // EntityState: GhostSpawnTick
        public uint Num3;

        public readonly SelectOperate Op => (SelectOperate)((Flags >> OpShift) & OpMask);
        public readonly SelectionLayer Layer =>
            ((Flags >> LayerShift) & LayerMask) != 0 ? SelectionLayer.Tile : SelectionLayer.Entity;
        public readonly int Operator => (int)((Flags >> OperatorShift) & OperatorMask);
        public readonly bool Flag => ((Flags >> FlagShift) & FlagMask) != 0;
        public readonly bool Include => ((Flags >> IncludeShift) & IncludeMask) != 0;
        public readonly int2 Direction => new(
            DecodeSign((int)((Flags >> DirXShift) & DirMask)),
            DecodeSign((int)((Flags >> DirYShift) & DirMask)));
        public readonly int Variation => (int)((Flags >> VariationShift) & VariationMask);
        public readonly int Tileset => (int)(Num1 & 0xFFFFu);
        public readonly int TileType => (int)((Num1 >> 16) & 0xFFFFu);
        public readonly int ObjectID => (int)Num1;
        public readonly int GhostID => (int)Num2;
        public readonly uint GhostSpawnTick => Num3;

        public readonly override string ToString() =>
            $"Op={Op} ID={ID} Layer={Layer} Operator={Operator} Flag={Flag} " +
            $"A={A} B={B} Dir={Direction} Include={Include} " +
            $"ObjectID={ObjectID} Variation={Variation} Ghost={GhostID}@{GhostSpawnTick}";

        // ---- 工厂（调用方只填自己 op 需要的字段）----

        public static SelectOperateRPC Commit(Entity player, int id, SelectionLayer layer, int op,
            int2 start, int2 end) => new()
        {
            Player = player,
            ID = id,
            Flags = Pack(SelectOperate.Commit, layer, op, false, false, default, 0),
            A = start,
            B = end,
        };

        public static SelectOperateRPC UndoOp(Entity player, int id, bool redo) => new()
        {
            Player = player,
            ID = id,
            Flags = Pack(SelectOperate.Undo, default, 0, redo, false, default, 0),
        };

        public static SelectOperateRPC ClearOp(Entity player, int id, SelectionLayer layer, bool all) => new()
        {
            Player = player,
            ID = id,
            Flags = Pack(SelectOperate.Clear, layer, 0, all, false, default, 0),
        };

        public static SelectOperateRPC TileOp(Entity player, int id, int2 pos, int tileset, int tileType) => new()
        {
            Player = player,
            ID = id,
            Flags = Pack(SelectOperate.Tile, default, 0, false, false, default, 0),
            A = pos,
            Num1 = Pack16(tileset, tileType),
        };

        public static SelectOperateRPC Click(Entity player, int id, SelectionLayer layer, int op, int2 cell) => new()
        {
            Player = player,
            ID = id,
            Flags = Pack(SelectOperate.Click, layer, op, false, false, default, 0),
            A = cell,
        };

        public static SelectOperateRPC SaveOp(Entity player, int id) => Simple(SelectOperate.Save, player, id);
        public static SelectOperateRPC DestroyOp(Entity player, int id) => Simple(SelectOperate.Destroy, player, id);
        public static SelectOperateRPC DisplaySyncOp(Entity player, int id) => Simple(SelectOperate.DisplaySync, player, id);

        public static SelectOperateRPC EntityStateOp(Entity player, int id, int2 position, int2 direction,
            int objectID, int variation, int ghostID, uint ghostSpawnTick, bool include) => new()
        {
            Player = player,
            ID = id,
            Flags = Pack(SelectOperate.EntityState, default, 0, false, include, direction, variation),
            A = position,
            Num1 = (uint)objectID,
            Num2 = (uint)ghostID,
            Num3 = ghostSpawnTick,
        };

        private static SelectOperateRPC Simple(SelectOperate op, Entity player, int id) => new()
        {
            Player = player,
            ID = id,
            Flags = Pack(op, default, 0, false, false, default, 0),
        };

        private static uint Pack(SelectOperate op, SelectionLayer layer, int opValue,
            bool flag, bool include, int2 direction, int variation) =>
            ((uint)op & OpMask) << OpShift
            | (((uint)layer) & LayerMask) << LayerShift
            | (((uint)opValue) & OperatorMask) << OperatorShift
            | (flag ? 1u : 0u) << FlagShift
            | (include ? 1u : 0u) << IncludeShift
            | EncodeSign(direction.x) << DirXShift
            | EncodeSign(direction.y) << DirYShift
            | (((uint)variation) & VariationMask) << VariationShift;

        // 低 16 位放 low，高 16 位放 high
        private static uint Pack16(int low, int high) =>
            ((uint)low & 0xFFFFu) | (((uint)high & 0xFFFFu) << 16);

        // 方向只有 -1/0/+1，用 2 位表示：0→0，1→+1，2→-1（0 和正数好写，-1 用 2 代）
        private static uint EncodeSign(int value) => value > 0 ? 1u : (value < 0 ? 2u : 0u);
        private static int DecodeSign(int value) => value == 1 ? 1 : (value == 2 ? -1 : 0);
    }

    // 服务端 -> 客户端：显示增量（只含 mark/面板需要的字段，1KB/块）
    public struct SelectionDisplayChunkRPC : IRpcCommand
    {
        public const int MaxPayloadBytes = 1024;

        // 每个玩家的显示快照修订号；客户端用它判断增量连续性
        public int Revision;
        public int Index;
        public int Chunks;
        public int TotalBytes;
        public FixedString4096Bytes Data;
    }

    // 服务端 -> 客户端：保存结果（命令按 1024B/块回传，同时已经 pin 到放置缓存）
    public struct SelectionSaveChunkRPC : IRpcCommand
    {
        public int ID;
        // 服务器 pin 的蓝图 ID（负数；0 表示空选区/失败）
        public int BlueprintID;
        public int Index;
        public int Chunks;
        // 命令总数（不是本包条数）
        public int Total;
        // 保存包围盒
        public int2 Size;
        public FixedString4096Bytes Data;
    }
}

using System;
using System.Collections.Generic;
using PugTilemap;
using Unity.Mathematics;

namespace Assets.BuildingBlueprint.Scripts.Core
{
    // 显示增量的字节流编解码：只含 mark / 检查面板需要的基础字段。
    // 命令组、容器、颜色等 ex 数据不在这里传输。
    public static class SelectionDisplayCodec
    {
        private const byte OpResetAll = 1;
        private const byte OpResetEntities = 2;
        private const byte OpResetTiles = 3;
        private const byte OpEntityAdd = 4;
        private const byte OpEntityRemove = 5;
        private const byte OpTileAdd = 6;
        private const byte OpTileRemove = 7;

        public static byte[] Encode(SelectionDisplayDelta data)
        {
            var bytes = new List<byte>(256);
            Encode(data, bytes);
            return bytes.ToArray();
        }

        // 复用调用方的 List，避免每次操作都分配
        public static void Encode(SelectionDisplayDelta data, List<byte> bytes)
        {
            bytes.Clear();
            if (data.ResetAll)
                bytes.Add(OpResetAll);
            if (data.ResetEntities)
                bytes.Add(OpResetEntities);
            if (data.ResetTiles)
                bytes.Add(OpResetTiles);
            foreach (var entity in data.AddedEntities)
                WriteEntityAdd(bytes, entity);
            foreach (var entity in data.RemovedEntities)
                WriteEntityRemove(bytes, entity);
            foreach (var cell in data.AddedTiles)
                WriteTileAdd(bytes, cell);
            foreach (var pos in data.RemovedTiles)
            {
                bytes.Add(OpTileRemove);
                WriteInt2(bytes, pos);
            }
        }

        public static SelectionDisplayDelta Decode(byte[] bytes)
        {
            var data = new SelectionDisplayDelta();
            int offset = 0;
            while (offset < bytes.Length)
            {
                byte op = bytes[offset++];
                switch (op)
                {
                    case OpResetAll: data.ResetAll = true; break;
                    case OpResetEntities: data.ResetEntities = true; break;
                    case OpResetTiles: data.ResetTiles = true; break;
                    case OpEntityAdd: data.AddedEntities.Add(ReadEntityAdd(bytes, ref offset)); break;
                    case OpEntityRemove: data.RemovedEntities.Add(ReadEntityRemove(bytes, ref offset)); break;
                    case OpTileAdd: data.AddedTiles.Add(ReadTileAdd(bytes, ref offset)); break;
                    case OpTileRemove: data.RemovedTiles.Add(ReadInt2(bytes, ref offset)); break;
                    default: throw new InvalidOperationException($"unknown display delta op {op}");
                }
            }
            return data;
        }

        private static void WriteEntityAdd(List<byte> bytes, SelectedEntity entity)
        {
            bytes.Add(OpEntityAdd);
            WriteInt(bytes, (int)entity.ObjectID);
            WriteInt(bytes, entity.Variation);
            WriteByte(bytes, (byte)math.clamp(entity.X, 0, 255));
            WriteByte(bytes, (byte)math.clamp(entity.Y, 0, 255));
            WriteInt2(bytes, entity.Position);
            WriteByte(bytes, DirectionToByte(entity.Direction));
            WriteInt(bytes, entity.GhostID);
            WriteUInt(bytes, entity.GhostSpawnTick);
            WriteByte(bytes, (byte)(entity.Include ? 1 : 0));
        }

        private static void WriteEntityRemove(List<byte> bytes, SelectedEntity entity)
        {
            bytes.Add(OpEntityRemove);
            WriteInt(bytes, (int)entity.ObjectID);
            WriteInt(bytes, entity.Variation);
            WriteInt2(bytes, entity.Position);
            WriteByte(bytes, DirectionToByte(entity.Direction));
            WriteInt(bytes, entity.GhostID);
            WriteUInt(bytes, entity.GhostSpawnTick);
        }

        private static void WriteTileAdd(List<byte> bytes, SelectedTiles cell)
        {
            bytes.Add(OpTileAdd);
            WriteInt2(bytes, cell.Position);
            int count = cell.Tiles?.Count ?? 0;
            WriteUShort(bytes, (ushort)math.min(count, ushort.MaxValue));
            if (cell.Tiles == null)
                return;
            foreach (var (tile, state) in cell.Tiles)
            {
                WriteInt(bytes, tile.tileset);
                WriteInt(bytes, (int)tile.tileType);
                WriteByte(bytes, state ? (byte)1 : (byte)0);
            }
        }

        private static SelectedEntity ReadEntityAdd(byte[] bytes, ref int offset)
        {
            var entity = new SelectedEntity();
            entity.ObjectID = (ObjectID)ReadInt(bytes, ref offset);
            entity.Variation = ReadInt(bytes, ref offset);
            entity.X = bytes[offset++];
            entity.Y = bytes[offset++];
            entity.Position = ReadInt2(bytes, ref offset);
            entity.Direction = ByteToDirection(bytes[offset++]);
            entity.GhostID = ReadInt(bytes, ref offset);
            entity.GhostSpawnTick = ReadUInt(bytes, ref offset);
            entity.Include = bytes[offset++] != 0;
            return entity;
        }

        private static SelectedEntity ReadEntityRemove(byte[] bytes, ref int offset)
        {
            return new SelectedEntity
            {
                ObjectID = (ObjectID)ReadInt(bytes, ref offset),
                Variation = ReadInt(bytes, ref offset),
                Position = ReadInt2(bytes, ref offset),
                Direction = ByteToDirection(bytes[offset++]),
                GhostID = ReadInt(bytes, ref offset),
                GhostSpawnTick = ReadUInt(bytes, ref offset),
            };
        }

        private static SelectedTiles ReadTileAdd(byte[] bytes, ref int offset)
        {
            var pos = ReadInt2(bytes, ref offset);
            int count = ReadUShort(bytes, ref offset);
            var cell = new SelectedTiles { Position = pos, Tiles = new() };
            for (int i = 0; i < count; i++)
            {
                var tile = new TileCD
                {
                    tileset = ReadInt(bytes, ref offset),
                    tileType = (TileType)ReadInt(bytes, ref offset),
                };
                cell.Tiles[tile] = bytes[offset++] != 0;
            }
            return cell;
        }

        private static void WriteByte(List<byte> bytes, byte value) => bytes.Add(value);

        private static void WriteInt(List<byte> bytes, int value)
        {
            bytes.Add((byte)value);
            bytes.Add((byte)(value >> 8));
            bytes.Add((byte)(value >> 16));
            bytes.Add((byte)(value >> 24));
        }

        private static void WriteUInt(List<byte> bytes, uint value)
        {
            bytes.Add((byte)value);
            bytes.Add((byte)(value >> 8));
            bytes.Add((byte)(value >> 16));
            bytes.Add((byte)(value >> 24));
        }

        private static void WriteInt2(List<byte> bytes, int2 value)
        {
            WriteInt(bytes, value.x);
            WriteInt(bytes, value.y);
        }

        private static void WriteUShort(List<byte> bytes, ushort value)
        {
            bytes.Add((byte)value);
            bytes.Add((byte)(value >> 8));
        }

        private static int ReadInt(byte[] bytes, ref int offset)
        {
            int value = bytes[offset]
                | (bytes[offset + 1] << 8)
                | (bytes[offset + 2] << 16)
                | (bytes[offset + 3] << 24);
            offset += 4;
            return value;
        }

        private static uint ReadUInt(byte[] bytes, ref int offset) => (uint)ReadInt(bytes, ref offset);

        private static int2 ReadInt2(byte[] bytes, ref int offset) =>
            new(ReadInt(bytes, ref offset), ReadInt(bytes, ref offset));

        private static ushort ReadUShort(byte[] bytes, ref int offset)
        {
            ushort value = (ushort)(bytes[offset] | (bytes[offset + 1] << 8));
            offset += 2;
            return value;
        }

        private static byte DirectionToByte(int2 direction)
        {
            if (direction.x > 0) return 1;
            if (direction.x < 0) return 2;
            if (direction.y > 0) return 3;
            if (direction.y < 0) return 4;
            return 0;
        }

        private static int2 ByteToDirection(byte value) => value switch
        {
            1 => new int2(1, 0),
            2 => new int2(-1, 0),
            3 => new int2(0, 1),
            4 => new int2(0, -1),
            _ => default,
        };
    }
}

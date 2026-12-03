using Assets.BuildingBlueprint.Scripts.Core;
using Assets.BuildingBlueprint.Scripts.Enums;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;

namespace Assets.BuildingBlueprint.Scripts.Components
{
    [Serializable]
    public struct PlaceCommand
    {
        public PlaceOperator Op;
        public int Num1;
        public int Num2;
        public int Num3;
        public int Num4;

        // 一条命令在网络上的字节数。
        public readonly static int EncodedSize = UnsafeUtility.SizeOf<PlaceCommand>();
        private readonly static int intSize = sizeof(int);

        // 把命令按小端追加到载荷末尾，正好 EncodedSize 字节。
        public readonly void WriteTo(ref FixedString4096Bytes payload)
        {
            int start = payload.Length;
            int size = EncodedSize;
            WriteInt(ref payload, (int)Op);
            WriteInt(ref payload, Num1);
            WriteInt(ref payload, Num2);
            WriteInt(ref payload, Num3);
            WriteInt(ref payload, Num4);
            // 以后结构体加了字段也不会让分块错位，新字段只是不参与传输
            while (payload.Length < start + size)
                payload.Add(0);
        }

        // 从载荷的 offset 处读回一条命令。
        public static PlaceCommand ReadFrom(in FixedString4096Bytes payload, int offset)
        {
            return new PlaceCommand
            {
                Op = (PlaceOperator)ReadInt(in payload, offset),
                Num1 = ReadInt(in payload, offset + intSize),
                Num2 = ReadInt(in payload, offset + intSize * 2),
                Num3 = ReadInt(in payload, offset + intSize * 3),
                Num4 = ReadInt(in payload, offset + intSize * 4),
            };
        }

        private static void WriteInt(ref FixedString4096Bytes payload, int value)
        {
            payload.Add((byte)value);
            payload.Add((byte)(value >> 8));
            payload.Add((byte)(value >> 16));
            payload.Add((byte)(value >> 24));
        }

        private static int ReadInt(in FixedString4096Bytes payload, int offset)
        {
            return payload[offset]
                | (payload[offset + 1] << 8)
                | (payload[offset + 2] << 16)
                | (payload[offset + 3] << 24);
        }

        public class Converter : JsonConverter<PlaceCommand>
        {
            public override void WriteJson(JsonWriter writer, PlaceCommand value, JsonSerializer serializer)
            {
                var (n1, n2, n3, n4) = IPlaceCommand.GetNames(value.Op);
                writer.WriteStartObject();
                writer.WritePropertyName("op");
                writer.WriteValue(value.Op.ToString());
                if (!string.IsNullOrEmpty(n1))
                { writer.WritePropertyName(n1); writer.WriteValue(value.Num1); }
                if (!string.IsNullOrEmpty(n2))
                { writer.WritePropertyName(n2); writer.WriteValue(value.Num2); }
                if (!string.IsNullOrEmpty(n3))
                { writer.WritePropertyName(n3); writer.WriteValue(value.Num3); }
                if (!string.IsNullOrEmpty(n4))
                { writer.WritePropertyName(n4); writer.WriteValue(value.Num4); }
                writer.WriteEndObject();
            }

            public override PlaceCommand ReadJson(JsonReader reader, Type objectType, PlaceCommand existingValue,
                bool hasExistingValue, JsonSerializer serializer)
            {
                var jo = JObject.Load(reader);
                var opToken = jo["op"] ?? throw new JsonSerializationException("PlaceCommand missing 'op' field");
                // 旧版本/被删掉的 op（比如测试期的 Crop）不应该让整份存档读取失败，标记成 None 由上层过滤
                if (!Enum.TryParse<PlaceOperator>((string)opToken, true, out var op))
                    op = PlaceOperator.None;
                var (n1, n2, n3, n4) = IPlaceCommand.GetNames(op);
                var rpc = new PlaceCommand { Op = op };
                if (n1 != null && jo.TryGetValue(n1, out var v1))
                    rpc.Num1 = (int)v1;
                if (n2 != null && jo.TryGetValue(n2, out var v2))
                    rpc.Num2 = (int)v2;
                if (n3 != null && jo.TryGetValue(n3, out var v3))
                    rpc.Num3 = (int)v3;
                if (n4 != null && jo.TryGetValue(n4, out var v4))
                    rpc.Num4 = (int)v4;
                return rpc;
            }
        }
        public readonly T ReadAs<T>() where T : IPlaceCommand => IPlaceCommand.ReadCommand<T>(this);
        public readonly override string ToString()
        {
            return $"Op: {Op} Num1: {Num1} Num2: {Num2} Num3: {Num3} Num4: {Num4}";
        }
    }
}

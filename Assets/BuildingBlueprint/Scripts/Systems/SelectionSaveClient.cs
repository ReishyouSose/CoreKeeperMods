using Assets.BuildingBlueprint.Scripts.Components;
using Assets.BuildingBlueprint.Scripts.UI;
using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.NetCode;

namespace Assets.BuildingBlueprint.Scripts.Systems
{
    // 接收保存结果：服务器按“操作时快照”的选区生成命令，分块回传。
    // 客户端只负责组包、解码、写 JSON；放置缓存已经在服务器 pin 好。
    [UpdateInGroup(typeof(SimulationSystemGroup))]
    [WorldSystemFilter(WorldSystemFilterFlags.ClientSimulation)]
    public partial class SelectionSaveClient : PugSimulationSystemBase
    {
        private const int MaxCommands = 250_000;

        private EntityQuery query;
        private readonly List<PlaceCommand> commands = new();
        private bool[] received = Array.Empty<bool>();
        private int id;
        private int chunks;
        private int total;
        private int receivedCount;
        private int blueprintID;
        private int2 size;

        protected override void OnCreate()
        {
            query = GetEntityQuery(typeof(SelectionSaveChunkRPC), typeof(ReceiveRpcCommandRequest));
            base.OnCreate();
        }

        protected override void OnUpdate()
        {
            var ui = BlueprintUI.Ins;
            using var rpcs = query.ToEntityArray(Allocator.Temp);
            if (rpcs.Length > 0)
            {
                foreach (var entity in rpcs)
                {
                    var rpc = EntityManager.GetComponentData<SelectionSaveChunkRPC>(entity);
                    if (ui != null)
                        Handle(ui, rpc);
                }
                EntityManager.DestroyEntity(rpcs);
            }
            base.OnUpdate();
        }

        private void Handle(BlueprintUI ui, in SelectionSaveChunkRPC rpc)
        {
            int chunkSize = PlaceCommandChunkRPC.ChunkSize;
            int commandSize = PlaceCommand.EncodedSize;
            if (rpc.Total < 0 || rpc.Total > MaxCommands)
            {
                Fail(ui);
                return;
            }
            int expectedChunks = math.max(1, (rpc.Total + chunkSize - 1) / chunkSize);
            if (rpc.Chunks != expectedChunks || rpc.Index < 0 || rpc.Index >= rpc.Chunks)
            {
                Fail(ui);
                return;
            }
            int start = rpc.Index * chunkSize;
            int count = math.min(chunkSize, rpc.Total - start);
            if (rpc.Data.Length != count * commandSize)
            {
                Fail(ui);
                return;
            }
            if (id != rpc.ID || chunks != rpc.Chunks || total != rpc.Total || blueprintID != rpc.BlueprintID)
            {
                Reset();
                id = rpc.ID;
                chunks = rpc.Chunks;
                total = rpc.Total;
                blueprintID = rpc.BlueprintID;
                size = rpc.Size;
                commands.Clear();
                for (int i = 0; i < total; i++)
                    commands.Add(default);
                received = new bool[chunks];
            }
            if (received[rpc.Index])
                return;
            for (int i = 0; i < count; i++)
                commands[start + i] = PlaceCommand.ReadFrom(in rpc.Data, i * commandSize);
            received[rpc.Index] = true;
            if (++receivedCount < chunks)
                return;

            var result = new List<PlaceCommand>(commands);
            int resultID = blueprintID;
            int2 resultSize = size;
            Reset();
            ui.OnSaveResult(resultID, resultSize, result);
        }

        private void Fail(BlueprintUI ui)
        {
            Reset();
            ui.OnSaveResult(0, default, null);
        }

        private void Reset()
        {
            id = 0;
            chunks = 0;
            total = 0;
            receivedCount = 0;
            blueprintID = 0;
            size = default;
            commands.Clear();
            received = Array.Empty<bool>();
        }
    }
}

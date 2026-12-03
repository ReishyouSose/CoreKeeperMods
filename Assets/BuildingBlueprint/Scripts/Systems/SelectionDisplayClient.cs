using Assets.BuildingBlueprint.Scripts.Components;
using Assets.BuildingBlueprint.Scripts.Core;
using Assets.BuildingBlueprint.Scripts.UI;
using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.NetCode;
using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.Systems
{
    // 接收服务端的“显示增量”并交给 BoxSelector 收敛。
    // 只同步显示字段（位置/尺寸/物块 state），不参与存档。
    [UpdateInGroup(typeof(SimulationSystemGroup))]
    [WorldSystemFilter(WorldSystemFilterFlags.ClientSimulation)]
    public partial class SelectionDisplayClient : PugSimulationSystemBase
    {
        private const int MaxBytes = 64 * 1024 * 1024;

        private EntityQuery query;
        private readonly Dictionary<int, Assembly> assemblies = new();
        private readonly SortedDictionary<int, SelectionDisplayDelta> completed = new();
        private bool syncRequested;

        private sealed class Assembly
        {
            public byte[] Buffer;
            public bool[] Received;
            public int Chunks;
            public int Count;
        }

        protected override void OnCreate()
        {
            query = GetEntityQuery(typeof(SelectionDisplayChunkRPC), typeof(ReceiveRpcCommandRequest));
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
                    var rpc = EntityManager.GetComponentData<SelectionDisplayChunkRPC>(entity);
                    if (ui != null)
                        Handle(rpc);
                }
                EntityManager.DestroyEntity(rpcs);
            }
            if (ui != null && ui.Box != null)
                ApplyCompleted(ui.Box);
            base.OnUpdate();
        }

        private void Handle(in SelectionDisplayChunkRPC rpc)
        {
            if (rpc.TotalBytes < 0 || rpc.TotalBytes > MaxBytes)
            {
                Debug.LogError($"[BuildingBlueprint] display delta too large: {rpc.TotalBytes} (rev={rpc.Revision})");
                RequestSync();
                return;
            }
            int expectedChunks = math.max(1, (rpc.TotalBytes + SelectionDisplayChunkRPC.MaxPayloadBytes - 1)
                / SelectionDisplayChunkRPC.MaxPayloadBytes);
            if (rpc.Chunks != expectedChunks || rpc.Index < 0 || rpc.Index >= rpc.Chunks)
            {
                Debug.LogWarning($"[BuildingBlueprint] invalid display chunk header rev={rpc.Revision} chunks={rpc.Chunks}/{expectedChunks} index={rpc.Index}");
                RequestSync();
                return;
            }
            int start = rpc.Index * SelectionDisplayChunkRPC.MaxPayloadBytes;
            int expectedBytes = math.min(SelectionDisplayChunkRPC.MaxPayloadBytes, rpc.TotalBytes - start);
            if (rpc.Data.Length != expectedBytes)
            {
                Debug.LogWarning($"[BuildingBlueprint] invalid display chunk rev={rpc.Revision} index={rpc.Index} bytes={rpc.Data.Length}/{expectedBytes}");
                RequestSync();
                return;
            }
            if (!assemblies.TryGetValue(rpc.Revision, out var assembly))
            {
                assembly = new Assembly
                {
                    Buffer = rpc.TotalBytes > 0 ? new byte[rpc.TotalBytes] : Array.Empty<byte>(),
                    Received = new bool[rpc.Chunks],
                    Chunks = rpc.Chunks,
                };
                assemblies[rpc.Revision] = assembly;
            }
            if (assembly.Chunks != rpc.Chunks || assembly.Buffer.Length != rpc.TotalBytes)
            {
                RequestSync();
                return;
            }
            if (assembly.Received[rpc.Index])
                return;
            for (int i = 0; i < rpc.Data.Length; i++)
                assembly.Buffer[start + i] = rpc.Data[i];
            assembly.Received[rpc.Index] = true;
            if (++assembly.Count < assembly.Chunks)
                return;
            assemblies.Remove(rpc.Revision);
            try
            {
                completed[rpc.Revision] = SelectionDisplayCodec.Decode(assembly.Buffer);
            }
            catch (Exception ex)
            {
                Debug.LogError($"[BuildingBlueprint] display delta decode failed rev={rpc.Revision}: {ex}");
                RequestSync();
            }
        }

        private void ApplyCompleted(BoxSelector box)
        {
            bool progress = true;
            while (progress)
            {
                progress = false;
                foreach (var revision in completed.Keys.ToList())
                {
                    var data = completed[revision];
                    if (data.ResetAll)
                    {
                        completed.Remove(revision);
                        box.ApplyDisplayDelta(data, revision);
                        foreach (var key in completed.Keys.Where(k => k <= revision).ToList())
                            completed.Remove(key);
                        syncRequested = false;
                        progress = true;
                        break;
                    }
                    if (revision == box.ReliableRevision + 1)
                    {
                        completed.Remove(revision);
                        box.ApplyDisplayDelta(data, revision);
                        progress = true;
                        break;
                    }
                }
            }

            if (completed.Count == 0)
            {
                syncRequested = false;
                return;
            }
            // 有更高修订号但缺了下一个：请求一次完整显示快照
            int first = completed.Keys.First();
            if (first > box.ReliableRevision + 1)
                RequestSync();
        }

        private void RequestSync()
        {
            if (syncRequested)
                return;
            syncRequested = true;
            completed.Clear();
            assemblies.Clear();
            BuildingSelectClient.SendDisplaySync();
        }
    }
}

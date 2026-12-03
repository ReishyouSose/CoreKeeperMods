using CoreLib.Data.Configuration;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Unity.Collections;
using Unity.Entities;
using Unity.NetCode;

namespace Assets.GeneralConfigMenu.Scripts.ConfigSync
{
    [UpdateInGroup(typeof(SimulationSystemGroup))]
    [WorldSystemFilter(WorldSystemFilterFlags.ServerSimulation | WorldSystemFilterFlags.ClientSimulation)]
    public partial class ConfigSyncSystem : PugSimulationSystemBase
    {
        private int sendTimes;
        private List<(Entity, List<(int, string)>)> send;
        private List<ConfigEntryBase> configs;
        private NativeQueue<Entity> syncAll;
        private ComponentLookup<ConfigSyncRpc> syncLookup;
        private ComponentLookup<ConfigChunkRpc> chunkLookup;
        private ComponentLookup<ReceiveRpcCommandRequest> receiveLookup;
        private ComponentLookup<PlayerGhost> playerLookup;
        private ComponentLookup<ConnectionAdminLevelCD> adminLookup;
        private EntityArchetype syncArchetype;
        private EntityArchetype chunkArchetype;
        private EntityQuery query;
        private Dictionary<(int syncID, Entity connect), ConfigSyncCollector> collectors;
        private Dictionary<(int, Entity), List<ConfigChunkRpc>> pendingChunks;
        protected override void OnCreate()
        {
            send = new();
            configs = OrderedSyncEntries();
            foreach (var entry in configs)
                entry.ConfigFile.SaveOnConfigSet = false;
            if (isServer)
            {
                playerLookup = SystemAPI.GetComponentLookup<PlayerGhost>();
                adminLookup = SystemAPI.GetComponentLookup<ConnectionAdminLevelCD>();
                RequireForUpdate<WorldInfoCD>();
            }
            syncAll = new(Allocator.Persistent);
            syncArchetype = EntityManager.CreateArchetype(typeof(ConfigSyncRpc), typeof(SendRpcCommandRequest));
            chunkArchetype = EntityManager.CreateArchetype(typeof(ConfigChunkRpc), typeof(SendRpcCommandRequest));
            query = SystemAPI.QueryBuilder().WithAll<ReceiveRpcCommandRequest>()
                .WithAny<ConfigSyncRpc, ConfigChunkRpc>().Build();
            syncLookup = SystemAPI.GetComponentLookup<ConfigSyncRpc>();
            chunkLookup = SystemAPI.GetComponentLookup<ConfigChunkRpc>();
            receiveLookup = SystemAPI.GetComponentLookup<ReceiveRpcCommandRequest>();
            collectors = new();
            pendingChunks = new();
            base.OnCreate();
        }
        protected override void OnDestroy()
        {
            syncAll.Dispose();
            base.OnDestroy();
        }
        protected override void OnUpdate()
        {
            EntityCommandBuffer ecb = CreateCommandBuffer();
            bool isServer = this.isServer;
            var send = this.send;
            var syncAll = this.syncAll;
            var syncLookup = this.syncLookup;
            var chunkLookup = this.chunkLookup;
            var receiveLookup = this.receiveLookup;
            var collectors = this.collectors;
            var pendingChunks = this.pendingChunks;

            using var entities = query.ToEntityArray(Allocator.Temp);
            foreach (var entity in entities)
            {
                var source = receiveLookup[entity].SourceConnection;
                if (syncLookup.TryGetComponent(entity, out ConfigSyncRpc sync))
                {
                    collectors[(sync.SyncID, source)] = new ConfigSyncCollector(sync);
                }
                else if (chunkLookup.TryGetComponent(entity, out ConfigChunkRpc chunk))
                {
                    var key = (chunk.SyncID, source);
                    if (!pendingChunks.TryGetValue(key, out var list))
                        list = pendingChunks[key] = new();
                    list.Add(chunk);
                }
                ecb.DestroyEntity(entity);
            }

            if (isServer)
            {
                Entities.ForEach((Entity rpcEntity, in ReceiveRpcCommandRequest receive) =>
                {
                    syncAll.Enqueue(receive.SourceConnection);
                    ecb.DestroyEntity(rpcEntity);
                })
                    .WithBurst()
                    .WithAll<SyncAllConfigRpc>()
                    .Schedule();
            }

            // 包可能比头先到（不同类型的 RPC 由不同系统序列化），先挂起，等 collector 建好再解包
            var chunkKeys = pendingChunks.Keys.ToArray();
            foreach (var key in chunkKeys)
            {
                if (!collectors.TryGetValue(key, out var collector))
                    continue;
                var chunks = pendingChunks[key];
                for (int i = chunks.Count - 1; i >= 0; i--)
                {
                    collector.CollectChunk(chunks[i]);
                    chunks.RemoveAt(i);
                }
            }

            var collectorKeys = collectors.Keys.ToArray();
            foreach (var key in collectorKeys)
            {
                var collector = collectors[key];
                if (!collector.Completed)
                    continue;
                // 收齐后必须取出来：以前只有"数量对不上"才移除，
                // 结果整批会每帧重复投递 —— 客户端保存图标绿→透明无限循环，
                // 服务端还会每帧重复应用、重复写盘、重复广播。
                collectors.Remove(key);
                pendingChunks.Remove(key);
                // 数量对不上（丢包/重复 id）时仍然投递已收到的部分，行为和以前一致
                //if (collector.Changes.Count != collector.ConfigCount)
                //    Debug.LogWarning($"[ConfigSync] batch {collector.SyncID}: entries {collector.Changes.Count}/{collector.ConfigCount} mismatch");
                if (isServer)
                    ApplyIncoming(ecb, key.connect, collector);
                else
                    DeliverToMenu(collector);
            }

            var player = isServer || !Manager.main.player ? Entity.Null : Manager.main.player.entity;
            while (send.Count > 0)
            {
                foreach (var (target, modifies) in send)
                {
                    int syncID = isServer ? 0 : ++sendTimes;
                    var changes = new Dictionary<int, byte[]>(modifies.Count);
                    foreach (var (id, value) in modifies)
                        changes[id] = Encoding.UTF8.GetBytes(value);
                    SendSnapshot(ecb, syncID, isServer ? target : Entity.Null, player, changes);
                }
                send.Clear();
            }

            while (syncAll.TryDequeue(out var connect))
            {
                if (isServer)
                {
                    SendValues(ecb, connect);
                }
                else
                {
                    var e = ecb.CreateEntity();
                    ecb.AddComponent<SyncAllConfigRpc>(e);
                    ecb.AddComponent<SendRpcCommandRequest>(e);
                }
            }
            base.OnUpdate();
        }
        private void ApplyIncoming(EntityCommandBuffer ecb, Entity connection, ConfigSyncCollector collector)
        {
            adminLookup.Update(this);
            playerLookup.Update(this);
            int privileges = 0;
            if (adminLookup.TryGetComponent(connection, out var admin))
                privileges = admin.adminPrivileges;
            if (privileges <= 0 && playerLookup.TryGetComponent(collector.Player, out var ghost))
                privileges = ghost.adminPrivileges;
            bool guest = SystemAPI.TryGetSingleton(out WorldInfoCD worldInfo) && worldInfo.guestMode;
            bool adminOnly = GeneralConfigMenuMod.config.AdminOnly.Value;
            bool accepted = false;
            // 整批只在这里校验一次权限，然后把（可能被拒绝后回退的）实际值广播给所有客户端
            var applied = new Dictionary<int, byte[]>(collector.Changes.Count);
            foreach (var (id, bytes) in collector.Changes)
            {
                if ((uint)id >= (uint)configs.Count || configs[id] == null)
                {
                    //Debug.Log("Rejected unknown config id " + id);
                    continue;
                }
                var config = configs[id];
                string name = config.GetFullName();
                string requested = Encoding.UTF8.GetString(bytes);
                bool allowed = privileges > 0
                    || (!guest && !adminOnly && config.Scope.accessLevel == ConfigAccessLevel.Server);
                if (allowed)
                {
                    config.SetSerializedValue(requested);
                    accepted = true;
                    //Debug.Log($"Accepted {name} = {config.GetSerializedValue()}");
                }
                else
                    //Debug.Log($"Rejected {name}, privileges {privileges}, guest {guest}, adminOnly {adminOnly}");
                    applied[id] = Encoding.UTF8.GetBytes(config.GetSerializedValue());
            }
            SendSnapshot(ecb, collector.SyncID, Entity.Null, collector.Player, applied, echo: true);
            if (!accepted)
                return;
            // 只要当前进程是服务端（不管是专用服务器还是直接开服）就应该落盘，
            // 否则 host 改过的设置项重启后会回到文件里的旧值。
            var saved = new HashSet<ConfigFile>();
            foreach (var id in applied.Keys)
            {
                var file = configs[id].ConfigFile;
                if (!saved.Add(file))
                    continue;
                file.Save();
                //Debug.Log("Saved " + file.ConfigFilePath);
            }
        }

        private void DeliverToMenu(ConfigSyncCollector collector)
        {
            var menu = ModConfigMenu.Instance;
            if (menu != null)
            {
                if (collector.SyncID == 0)
                    // 服务器的全量同步快照（进服/重连时 RequestSyncAll 的回复）：
                    // 没有等待中的保存，也要播一次绿色告诉玩家已收到
                    menu.SetWaitState(false, true);
                else if (collector.SyncID == sendTimes)
                    // 自己那次保存的回执
                    menu.SetWaitState(false);
            }
            foreach (var (id, bytes) in collector.Changes)
            {
                string value = Encoding.UTF8.GetString(bytes);
                if ((uint)id >= (uint)configs.Count)
                    continue;
                // 服务端快照就是权威值，host 也要写回：mod 读的是 config.Value，不是 UI 上的显示值
                configs[id].SetSerializedValue(value);
                if (menu != null)
                    menu.Receive.Add((id, value));
            }
        }

        private void SendSnapshot(EntityCommandBuffer ecb, int syncID, Entity target, Entity player, Dictionary<int, byte[]> changes, bool echo = false)
        {
            // 拼成一条逻辑字节流再按包切分：记录允许跨包，单条值的上限只受 Length(ushort) 限制
            int capacity = ConfigChunkRpc.PayloadCapacity;
            var chunks = new List<FixedString4096Bytes>();
            var current = default(FixedString4096Bytes);
            var header = new byte[ConfigChunkRpc.RecordHeaderSize];
            int packed = 0;
            foreach (var (id, bytes) in changes)
            {
                if (bytes.Length > ushort.MaxValue)
                {
                    //Debug.LogWarning($"[ConfigSync] config {id} value too long ({bytes.Length} bytes), skipped");
                    continue;
                }
                header[0] = (byte)id;
                header[1] = (byte)(id >> 8);
                header[2] = (byte)bytes.Length;
                header[3] = (byte)(bytes.Length >> 8);
                ConfigChunkRpc.AppendBytes(ref chunks, ref current, capacity, header, 0, header.Length);
                ConfigChunkRpc.AppendBytes(ref chunks, ref current, capacity, bytes, 0, bytes.Length);
                packed++;
            }
            if (current.Length > 0)
                chunks.Add(current);

            // echo 用来给发起方收尾（清掉保存提示），所以即使一条都没发也要发头
            if (packed == 0 && !echo)
                return;
            var sync = ecb.CreateEntity(syncArchetype);
            ecb.SetComponent(sync, new ConfigSyncRpc(syncID, packed, chunks.Count, player));
            ecb.SetComponent(sync, new SendRpcCommandRequest { TargetConnection = target });
            for (int i = 0; i < chunks.Count; i++)
            {
                var chunk = ecb.CreateEntity(chunkArchetype);
                ecb.SetComponent(chunk, new ConfigChunkRpc
                {
                    SyncID = (ushort)syncID,
                    ChunkIndex = (ushort)i,
                    Payload = chunks[i],
                });
                ecb.SetComponent(chunk, new SendRpcCommandRequest { TargetConnection = target });
            }
        }

        public ConfigEntryBase GetEntryByID(int id)
        {
            if ((uint)id >= (uint)configs.Count)
                return null;
            return configs[id];
        }
        public void RequestSyncAll() => syncAll.Enqueue(Entity.Null);
        public List<(int, string)> SendConfigChange()
        {
            List<(int, string)> modifies = new();
            send.Add((Entity.Null, modifies));
            return modifies;
        }

        public static List<ConfigEntryBase> OrderedSyncEntries()
        {
            var entries = new List<ConfigEntryBase>();
            foreach (var configFile in ConfigFile.AllConfigFilesReadOnly)
            {
                if (configFile.ConfigFilePath.StartsWith("CoreLib"))
                    continue;
                foreach (var entry in configFile.Entries.Values)
                {
                    if (entry.Scope.ShouldSync)
                        entries.Add(entry);
                }
            }
            entries.Sort(CompareSyncEntry);
            return entries;
        }

        private static int CompareSyncEntry(ConfigEntryBase a, ConfigEntryBase b)
        {
            int path = string.CompareOrdinal(a.ConfigFile.ConfigFilePath, b.ConfigFile.ConfigFilePath);
            if (path != 0)
                return path;
            int section = string.CompareOrdinal(a.Definition.Section, b.Definition.Section);
            if (section != 0)
                return section;
            return string.CompareOrdinal(a.Definition.Key, b.Definition.Key);
        }

        private void SendValues(EntityCommandBuffer ecb, Entity connect)
        {
            var changes = new Dictionary<int, byte[]>(configs.Count);
            for (int i = 0; i < configs.Count; i++)
                changes[i] = Encoding.UTF8.GetBytes(configs[i].GetSerializedValue());
            SendSnapshot(ecb, 0, connect, Entity.Null, changes);
        }
    }
}

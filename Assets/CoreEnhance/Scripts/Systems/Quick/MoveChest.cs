using Assets.CoreEnhance.Scripts.Cores;
using Assets.CoreEnhance.Scripts.Helpers;
using Interaction;
using Inventory;
using Outlines.Systems;
using PlayerEquipment;
using Pug.UnityExtensions;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.NetCode;
using Unity.Transforms;
using UnityEngine;

namespace Assets.CoreEnhance.Scripts.Systems.Quick
{
    public struct MoveChestContentRPC : IRpcCommand
    {
        public Entity MoveFrom;
        public Entity MoveTo;
    }
    public struct HoverChestCD : IComponentData
    {
        // 当前描边状态：0 无 / 1 悬停（青）/ 2 选中（金）/ 3 移动完成（红）。
        public byte shown;
        public float lockTime;
    }

    [UpdateAfter(typeof(VisualOutlineDisplaySystem))]
    [UpdateInGroup(typeof(PresentationSystemGroup))]
    [WorldSystemFilter(WorldSystemFilterFlags.ClientSimulation, WorldSystemFilterFlags.Default)]
    public partial class MoveChestClient : PugSimulationSystemBase
    {
        private const byte OutlineNone = 0;
        private const byte OutlineHovered = 1;
        private const byte OutlineSelected = 2;
        private const byte OutlineTransfer = 3;

        private NativeList<Entity> selected;
        private EntityArchetype moveArchetype;
        private ComponentLookup<DirectionCD> directionLookup;
        private ComponentLookup<IsClosestLocalInteractableCD> closestLookup;
        private float timer;
        protected override void OnCreate()
        {
            NeedDatabase();
            directionLookup = SystemAPI.GetComponentLookup<DirectionCD>();
            closestLookup = SystemAPI.GetComponentLookup<IsClosestLocalInteractableCD>();
            selected = new NativeList<Entity>(1, Allocator.Persistent)
            {
                Entity.Null
            };
            moveArchetype = EntityManager.CreateArchetype(typeof(SendRpcCommandRequest), typeof(MoveChestContentRPC));
            base.OnCreate();
        }
        protected override void OnUpdate()
        {
            var player = Manager.main.player;
            if (player == null)
            {
                base.OnUpdate();
                return;
            }
            var ecb = CreateCommandBuffer();
            bool enabled = EnhanceConfig.IsEnable(EnhanceCategory.MoveChestContent);
            bool press = enabled && player.inputModule.rewiredPlayer.GetButton(ModKeyBind.MoveChest);
            var selected = this.selected;
            if (press)
                timer = 1.6f;
            if (timer <= 0)
            {
                base.OnUpdate();
                return;
            }
            var delta = World.Time.DeltaTime;
            timer -= delta;
            var mouse = MiscHelper.MouseWorld.ToFloat2();
            bool click = Input.GetMouseButtonDown(0);
            var moveArchetype = this.moveArchetype;
            var directionLookup = this.directionLookup;
            var closestLookup = this.closestLookup;
            if (selected[0] != Entity.Null && !EntityManager.Exists(selected[0]))
                selected[0] = Entity.Null;
            Entities.ForEach((Entity entity, ref HoverChestCD hover, in ObjectDataCD objData,
                in LocalTransform trans, in InteractableCD interactable, in InteractableObjectReferenceCD interact) =>
            {
                // 移动完成后的红色反馈：和按键无关，1 秒后自然结束
                if (hover.lockTime > 0)
                {
                    hover.lockTime -= delta;
                    SetOutline(interact, ref hover.shown, OutlineTransfer, closestLookup, entity);
                    return;
                }
                // 没按住移动键 → 一律还原（青色和金色都必须清掉）
                if (!press)
                {
                    SetOutline(interact, ref hover.shown, OutlineNone, closestLookup, entity);
                    return;
                }
                directionLookup.TryGetComponent(entity, out var direction);
                var rect = GraphicEntityHelper.GetInteractableRect(trans, interactable, Direction.FromVector(direction.direction).id);
                bool over = rect.Contains(mouse);
                // 选中金 > 悬停青 > 不显示：按住但没悬停时，未被选中的箱子也必须还原
                if (selected[0] == entity)
                    SetOutline(interact, ref hover.shown, OutlineSelected, closestLookup, entity);
                else if (over)
                    SetOutline(interact, ref hover.shown, OutlineHovered, closestLookup, entity);
                else
                    SetOutline(interact, ref hover.shown, OutlineNone, closestLookup, entity);
                if (!over || !click)
                    return;
                var first = selected[0];
                if (first == Entity.Null)
                    selected[0] = entity;
                else if (first == entity)
                    selected[0] = Entity.Null;
                else
                {
                    var send = ecb.CreateEntity(moveArchetype);
                    ecb.SetComponent(send, new MoveChestContentRPC() { MoveFrom = first, MoveTo = entity });
                    hover.lockTime = 1f;
                    selected[0] = Entity.Null;
                    SetOutline(interact, ref hover.shown, OutlineTransfer, closestLookup, entity);
                }
            })
                .WithName("ChooseChest")
                .WithoutBurst()
                .Schedule();
            base.OnUpdate();
        }
        // 只在状态真的变化时才去改描边，避免每帧对基地里每个箱子都写一遍 Unity 组件。
        private static void SetOutline(InteractableObjectReferenceCD interact, ref byte shown, byte want,
            ComponentLookup<IsClosestLocalInteractableCD> closestLookup, Entity entity)
        {
            if (shown == want)
                return;
            shown = want;
            if (want == OutlineNone)
            {
                // 交还描边：原版如果正把它当"最近可交互"高亮（白框），就保留，只撤掉我们的颜色
                bool vanilla = closestLookup.HasComponent(entity) && closestLookup.IsComponentEnabled(entity);
                GraphicEntityHelper.ReleaseOutline(interact, vanilla);
                return;
            }
            GraphicEntityHelper.UpdateOutline(interact, want switch
            {
                OutlineHovered => Color.cyan,
                OutlineSelected => Color.yellow,
                OutlineTransfer => Color.red,
                _ => Color.clear,
            });
        }

        internal static void AddHoveredChest(Entity e, GameObject authoringData, EntityManager manager)
        {
            if (authoringData.HasComponent<LocalInteractableAuthoring>() && authoringData.HasComponent<InventoryAuthoring>()
                && authoringData.HasComponent<MineableAuthoring>() && authoringData.HasComponent<DamageReductionAuthoring>()
                && authoringData.HasComponent<DescriptionAuthoring>())
            {
                manager.AddComponent<HoverChestCD>(e);
            }
        }
    }

    // 光标判定 + 公共小工具。纯几何，只在客户端用。
    internal static class MoveChestHover
    {
        // 粗筛半径平方（4 格），先排除远处的箱子再算精确矩形。
        private const float QuickDistanceSq = 16f;

        // 光标世界坐标（和放置预览同源，已经是游戏坐标）。
        public static float2 Cursor()
            => EntityMonoBehaviour.ToWorldFromRender(Manager.ui.mouse.GetMouseGameViewPosition()).ToFloat2();

        // 光标是否落在这个可交互物的矩形里。
        // 这里复制了 GraphicEntityHelper.GetInteractableRect 的几何算法，但只用 float 边界，
        // 不碰 UnityEngine.Rect，所以这个判定能进 Burst 作业。
        public static bool Contains(in LocalTransform transform, in InteractableCD interactable, in DirectionCD direction, float2 cursor)
        {
            if (math.distancesq(cursor, transform.Position.xz) > QuickDistanceSq)
                return false;

            ref var data = ref interactable.interactableData.Value;
            var id = Direction.FromVector(direction.direction).id;
            ref var points = ref interactable.interactablePointOffsetsData.Value.GetInteractablePointsInDirection(id);
            float3 basePoint = transform.Position + data.directionOffset.GetDataInDirection(id, data.directionOffset.forward).ToFloat3();

            // 和原函数一致：非交互半径模式下固定 0.5 格
            const float radius = 0.5f;
            float minX, maxX, minZ, maxZ;
            if (points.Length == 0)
            {
                // 没有交互点：基准点 ± 半径
                minX = basePoint.x - radius;
                maxX = basePoint.x + radius;
                minZ = basePoint.z - radius;
                maxZ = basePoint.z + radius;
            }
            else
            {
                // 有交互点：所有交互点的 2D 包围盒 + 半径边距
                minX = float.MaxValue;
                maxX = float.MinValue;
                minZ = float.MaxValue;
                maxZ = float.MinValue;
                for (int i = 0; i < points.Length; i++)
                {
                    float3 worldPoint = basePoint + points[i].point;
                    minX = math.min(minX, worldPoint.x);
                    maxX = math.max(maxX, worldPoint.x);
                    minZ = math.min(minZ, worldPoint.z);
                    maxZ = math.max(maxZ, worldPoint.z);
                }
                minX -= radius;
                maxX += radius;
                minZ -= radius;
                maxZ += radius;
            }
            // Rect.Contains 的语义：min 闭区间、max 开区间
            return cursor.x >= minX && cursor.x < maxX && cursor.y >= minZ && cursor.y < maxZ;
        }
    }

    // 客户端：按住移动键 + 左键按下 + 光标在箱子上 → 拦掉这次交互。
    // 服务端不用参与：interactBlockedUntilRelease 是原版 SendClientInputSystem 生成
    // Interact_HeldDown 时的门，客户端把它置上，服务端根本收不到这次点击。
    // 每帧现算，没有任何需要复位的状态，所以丢包/切场景都不会卡死。
    [UpdateInGroup(typeof(EquipmentUpdateSystemGroup))]
    [UpdateBefore(typeof(EquipmentUpdateSystem))]
    [WorldSystemFilter(WorldSystemFilterFlags.ClientSimulation)]
    public partial class MoveChestBlockInputClient : PugSimulationSystemBase
    {
        // 命中结果队列：作业里直接判定后入队，主线程只取"有没有命中"
        private NativeQueue<Entity> hovered;
        protected override void OnCreate()
        {
            hovered = new(Allocator.Persistent);
            base.OnCreate();
        }
        protected override void OnDestroy()
        {
            if (hovered.IsCreated)
                hovered.Dispose();
            base.OnDestroy();
        }
        protected override void OnUpdate()
        {
            if (!EnhanceConfig.IsEnable(EnhanceCategory.MoveChestContent))
                return;
            var player = Manager.main.player;
            if (player == null)
                return;
            // 键没按 / 鼠标没按下 → 完全不动输入
            if (!player.inputModule.rewiredPlayer.GetButton(ModKeyBind.MoveChest))
                return;
            if (!Input.GetMouseButton(0))
                return;

            var cursor = MoveChestHover.Cursor();
            var queue = hovered;
            queue.Clear();
            Entities.ForEach((Entity entity, in LocalTransform trans, in InteractableCD interactable, in DirectionCD dir) =>
            {
                if (MoveChestHover.Contains(trans, interactable, dir, cursor))
                    queue.Enqueue(entity);
            })
                .WithAll<HoverChestCD>()
                .WithBurst()
                .Schedule();
            // 拦截必须和这一帧的输入同帧生效，所以这里要等作业跑完
            Dependency.Complete();
            if (queue.Count == 0)
                return;

            var lookup = SystemAPI.GetComponentLookup<ClientInput>();
            var e = player.entity;
            if (!lookup.TryGetComponent(e, out var input))
                return;
            input.SetButtonState(CommandInputButtonStateNames.Interact_HeldDown, false);
            input.SetButtonState(CommandInputButtonStateNames.Interact_Pressed, false);
            input.SetButtonState(CommandInputButtonStateNames.SecondInteract_HeldDown, false);
            input.SetButtonState(CommandInputButtonStateNames.SecondInteract_Pressed, false);
            lookup[e] = input;
            // 同时走原版"拦到松开为止"的机制：SendClientInputSystem 会用这个标志
            // 把 Interact_HeldDown 直接写成 false 再发给服务器，客户端 PlayerController
            // 和服务器看到的就是同一份输入，不会再出现"客户端先把东西用出去、服务器再回滚"
            var historyLookup = SystemAPI.GetComponentLookup<ClientInputHistoryCD>();
            if (historyLookup.TryGetComponent(e, out var history))
            {
                history.interactBlockedUntilRelease = true;
                history.secondInteractBlockedUntilRelease = true;
                historyLookup[e] = history;
            }
        }
    }

    // 服务端只负责"两个箱子都选好了"那一次搬运；拦截完全在客户端做。
    // 不用原版 InventoryUtility.MoveAllToOrDrop：它在这套箱子上会把整堆都判定为"放不下"，
    // 结果全部掉到地上，所以这里保留按容量自己搬的实现。
    [UpdateInGroup(typeof(InventorySystemGroup))]
    [WorldSystemFilter(WorldSystemFilterFlags.ServerSimulation, WorldSystemFilterFlags.Default)]
    public partial class MoveChestServer : PugSimulationSystemBase
    {
        private BufferLookup<ContainedObjectsBuffer> containerLookup;
        private BufferLookup<InventoryBuffer> invLookup;
        private ComponentLookup<LocalTransform> transLookup;
        private const int MaxStack = 9999;

        // 用于记录槽位容量信息的结构
        private struct SlotCapacity
        {
            public int slotIndex;
            public ObjectID objectID;
            public int variation;
            public int remainingCapacity;
        }
        protected override void OnCreate()
        {
            NeedDatabase();
            containerLookup = SystemAPI.GetBufferLookup<ContainedObjectsBuffer>();
            invLookup = SystemAPI.GetBufferLookup<InventoryBuffer>();
            transLookup = SystemAPI.GetComponentLookup<LocalTransform>();
            base.OnCreate();
        }
        protected override void OnUpdate()
        {
            if (!EnhanceConfig.IsEnable(EnhanceCategory.MoveChestContent))
                return;
            var ecb = CreateCommandBuffer();
            var containerLookup = this.containerLookup;
            var invLookup = this.invLookup;
            var transLookup = this.transLookup;
            var database = this.database;

            Entities.ForEach((Entity e, in MoveChestContentRPC rpc) =>
            {
                ecb.DestroyEntity(e);

                var source = rpc.MoveFrom;
                var target = rpc.MoveTo;

                // 选中之后源/目标箱子可能已经被拆掉或卸载，先全部确认存在再取 transform
                if (source == Entity.Null || target == Entity.Null || source == target)
                    return;
                if (!invLookup.HasBuffer(source) || !invLookup.HasBuffer(target) ||
                    !containerLookup.HasBuffer(source) || !containerLookup.HasBuffer(target) ||
                    !transLookup.TryGetComponent(source, out var sourceTrans))
                    return;
                float3 sourcePosition = sourceTrans.Position;

                var sourceInv = invLookup[source];
                var targetInv = invLookup[target];
                var sourceContainer = containerLookup[source];
                var targetContainer = containerLookup[target];

                // 阶段1: 收集目标容器中未满的堆叠槽位
                var slotCapacities = new NativeList<SlotCapacity>(targetContainer.Length, Allocator.Temp);
                int emptySlotCount = 0;

                foreach (var inv in targetInv)
                {
                    for (int i = inv.startIndex; i < inv.startIndex + inv.size; i++)
                    {
                        var item = targetContainer[i];
                        if (item.objectID == ObjectID.None)
                        {
                            emptySlotCount++;
                        }
                        else
                        {
                            if (PugDatabase.GetEntityObjectInfo(item.objectID, database, item.variation).isStackable && item.amount < MaxStack)
                            {
                                slotCapacities.Add(new SlotCapacity
                                {
                                    slotIndex = i,
                                    objectID = item.objectID,
                                    variation = item.variation,
                                    remainingCapacity = MaxStack - item.amount
                                });
                            }
                        }
                    }
                }

                // 阶段2: 遍历源容器，转移物品
                foreach (var inv in sourceInv)
                {
                    for (int i = inv.startIndex; i < inv.startIndex + inv.size; i++)
                    {
                        var sourceItem = sourceContainer[i];
                        if (sourceItem.objectID == ObjectID.None)
                            continue;

                        int remainingAmount = sourceItem.amount;

                        if (PugDatabase.GetEntityObjectInfo(sourceItem.objectID, database, 0).isStackable)
                        {
                            // 先尝试放入匹配的未满槽位
                            for (int capIdx = 0; capIdx < slotCapacities.Length && remainingAmount > 0; capIdx++)
                            {
                                var capacity = slotCapacities[capIdx];
                                if (capacity.objectID == sourceItem.objectID && capacity.variation == sourceItem.variation)
                                {
                                    int moveAmount = math.min(remainingAmount, capacity.remainingCapacity);

                                    // 创建要转移的物品
                                    var movedItem = sourceItem;
                                    movedItem.objectData.amount = moveAmount;

                                    // 添加到目标容器
                                    EntityUtility.DropNewEntity(ecb, movedItem, sourcePosition, database, target, true);

                                    remainingAmount -= moveAmount;

                                    // 更新容量信息
                                    if (moveAmount == capacity.remainingCapacity)
                                    {
                                        slotCapacities.RemoveAt(capIdx);
                                        capIdx--; // 调整索引
                                    }
                                    else
                                    {
                                        capacity.remainingCapacity -= moveAmount;
                                        slotCapacities[capIdx] = capacity;
                                    }
                                }
                            }

                            // 剩余物品放入空槽位
                            while (remainingAmount > 0 && emptySlotCount > 0)
                            {
                                int moveAmount = math.min(remainingAmount, MaxStack);

                                var movedItem = sourceItem;
                                movedItem.objectData.amount = moveAmount;

                                EntityUtility.DropNewEntity(ecb, movedItem, sourcePosition, database, target, true);

                                remainingAmount -= moveAmount;
                                emptySlotCount--;

                                // 如果没填满一个完整的堆叠，记录剩余容量供后续使用
                                if (remainingAmount == 0 && moveAmount < MaxStack)
                                {
                                    slotCapacities.Add(new SlotCapacity
                                    {
                                        slotIndex = -1, // 新槽位，索引不重要
                                        objectID = sourceItem.objectID,
                                        variation = sourceItem.variation,
                                        remainingCapacity = MaxStack - moveAmount
                                    });
                                }
                            }

                            // 更新源槽位
                            if (remainingAmount <= 0)
                            {
                                sourceContainer[i] = default;
                            }
                            else if (remainingAmount < sourceItem.amount)
                            {
                                sourceItem.objectData.amount = remainingAmount;
                                sourceContainer[i] = sourceItem;
                            }
                        }
                        else // 非堆叠物品
                        {
                            if (emptySlotCount > 0)
                            {
                                // 直接转移整个物品
                                EntityUtility.DropNewEntity(ecb, sourceItem, sourcePosition, database, target, true);
                                sourceContainer[i] = default;
                                emptySlotCount--;
                            }
                        }
                    }
                }

                slotCapacities.Dispose();
            })
                .WithName("MoveChestContent")
                .WithBurst()
                .Schedule();

            base.OnUpdate();
        }
    }
}

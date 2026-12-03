# BuildingBlueprint 工作流与审查指南

> 代码基线：工作区未提交改动（HEAD = `2ca0a653 第一版重构`）
> 模块路径：`ModSDK/Assets/BuildingBlueprint`
> 影子编译：`C:\Users\Windows11\AppData\Local\Temp\opencode\bbcheck`（0 错误；不跑 NetCode 源生成 / Burst）
> 参考压力样本：`%USERPROFILE%\AppData\LocalLow\Pugstorm\Core Keeper\Steam\<id>\mods\BuildingBlueprint\Default\26-10-11 21_54_00.json`
> 样本规模：173 × 48 格，3,798 个实体 / 3,691 组，15,673 格物块

---

## 0. TL;DR

蓝图 = **客户端做 UI 与选择记录 + 服务端做世界查询与放置执行**。

- 客户端只有镜头附近的 ghost（实体 ±21×14 格）和 64×48 的物块小地图，**跨屏选择必须由服务端查询**。
- 选择记录是**自包含快照**：位置/尺寸/朝向/颜色/过滤/容器/ghostId 全部随记录走，不依赖实体是否还在客户端。
- 松手时：客户端先用自己能查到的数据**乐观写入 record**（立即可见、可查表），同时发一次结算请求；服务端用 ±300 格的数据算完整集合，分块回传；客户端**先回滚本地乐观提交，再按完整集合重放一次 op**，只记一条历史。
- 网络约束：RPC 不用 `FixedList`，统一 `FixedString` 字节流；单包 ≤1024B；接收端按位图**收齐再执行**。

---

## 1. 模块地图

| 文件 | 端 | 职责 |
|---|---|---|
| `BuildingBlueprint.cs` | 入口 | IMod；配置项、按键、`OnObjectTypeAdded` 注册 `PlaceableCD` / `SelectionOptionCD` |
| `UI/BlueprintUI.cs` | 客户端 | UI 外壳：开关、面板互斥、Save/Destory、Update 里做 hover/check 路由 |
| `UI/SelectHandler.cs` | 客户端 | 层/模式/操作/物块筛选 UI；观察 ghost 同步的 `SelectionOptionCD` |
| `UI/MarkRenderer.cs` | 客户端 | mark 池与分层（base/overlay/ghost/check/hover）、查表、镜头跟随 |
| `UI/BoxSelector.cs` | 客户端 | 框选/单选、record、乐观提交与回滚、撤销重做 |
| `UI/InfoPanelHandler.cs` | 客户端 | 详情/检查面板（实体槽位、物块开关） |
| `UI/PlacePreviewHanlder.cs` | 客户端 | 放置预览、9 个锚点、点击放置 |
| `UI/UIBuildingPreviewWindow.cs` | 客户端 | 存档缩略图（从 Commands 还原） |
| `UI/SaveHandler.cs` | 客户端 | 蓝图库：文件夹、搜索、改名、删除、复制粘贴、导入导出 |
| `Systems/BuildingSelectClient.cs` | 客户端 | 读输入 → 本地预览 / 松手结算请求 / 单击选择 |
| `Systems/BoxResultClient.cs` | 客户端 | 收服务端结算分块 → 位图收齐 → 解析 → `ApplySettled` |
| `Systems/BuildingSelectServer.cs` | 服务端 | 松手结算：扫世界 → 紧凑编码 → 分块回传 |
| `Systems/BlueprintStateChangeSystem.cs` | 双端 | UI 状态 RPC（Layer/Mode/Op/TileTarget/Open/Place） |
| `Systems/BlockInputSystem.cs` | 双端 | `Open` 时清 `Interact_HeldDown` / `SecondInteract_HeldDown` |
| `Systems/BuildingPlaceClient.cs` | 客户端 | 命令列表 → 分块上传；Place/Destroy RPC；材料统计辅助 |
| `Systems/BuildingPlaceServer.cs` | 服务端 | 收齐命令 → 校验/扣材料 → 放置/销毁 |
| `Components/*` | — | ghost 组件、RPC、命令 |
| `Core/*` | — | 记录、命令、编解码、历史、工具 |

### 1.1 选择相关的数据源边界

| 数据 | 客户端 | 服务端 |
|---|---|---|
| 实体 ghost | 镜头 ±(15+6) × (8+6) 格 | 加载半径 ±300 格 |
| 物块 | 镜头周围 64×48 小地图 | 加载半径 ±300 格 |
| 放置/销毁执行 | 只发命令 | 真正执行 + 权限 + 扣材料 |

> 客户端 ghost 范围来自 `SetGhostRelevancySetSystem`（屏幕 30×16 + 6 格，滞回 +2）；
> 服务端加载半径来自 `PlayerAuthoringConverter` 的 `KeepAreaLoadedCD`（300/250/200）；
> 客户端物块小地图来自 `CreateClientSubMapSystem`（64×48）。

---

## 2. 数据模型

### 2.1 选择记录（客户端权威副本）

```csharp
SerializeEntities { HashSet<SelectedEntity> Entities; int2 Position; }   // 按实体自身坐标分组
SelectedTiles    { Dictionary<TileCD,bool> Tiles; int2 Position; }      // State = 是否保存
SelectedEntity {
    ObjectID, X, Y, Variation, int2 Position, int2 Direction,
    PaintableColor Color,
    FilterType FilterType, ObjectID FilterObject, int FilterVariation,
    List<ContainerSlot> Containers,       // index / objectID / variation
    int GhostID, uint GhostSpawnTick
}
```

要点：

- 身份相等只看 `(ObjectID, Position, Variation, Direction)`，`HashSet` 可跨多次框选去重。
- `SelectedEntity` **没有 `Entity` 引用**；存档、放置、销毁都只读记录本身。
- `ISelectionEntry<T>`：`Copy / MergeFrom / RemoveAll / KeepOnly` 支撑 New/Add/Subtract/Intersect。
- `SerializeEntities.MarkCount/GetMark` 负责把多格实体铺成 1×1 mark；点击选择按实体自身坐标分组，不再用鼠标格当 key。

### 2.2 放置命令（存档 / 网络格式）

`PlaceCommand { Op, Num1..4 }`（20B/条）：

| Op | 字段 |
|---|---|
| `Tile` | tileset / tileType / x / y |
| `Entity` | ObjectID / variation / x / y |
| `Size` | X / Y |
| `Direction` | dirX / dirY |
| `Paint` | color |
| `ObjFilter` | filterType / filterObject / filterVariation |
| `Container` | index / objectID / variation |

一批命令 = 一份可放置蓝图；`BuildingInfo.Commands` 持久化，旧版 `EntityInfos/TileInfos` 由 `BuildingInfo.Converter` 兼容读取并转成 Commands。

### 2.3 网络消息

| 消息 | 方向 | 内容 |
|---|---|---|
| `BlueprintStateChangeRpc` | C→S | UI 状态（Layer/Mode/Op/TileTarget/Open/Place） |
| `BoxSettleRPC` | C→S | Player / ID / Layer / Start / End（float2 世界坐标） |
| `BoxResultChunkRPC` | S→C | ID / Index / Chunks / TotalBytes + `FixedString4096Bytes`（≤1024B/包） |
| `PlaceCommandChunkRPC` | C→S | ID / Index / Chunks / Total + 固定 20B 命令（≤1024B/包） |
| `PlaceCommandRPC` | C→S | Place(id, origin) / DestroyEntity(ghostId, tick) / DestroyTile |

硬约束：

1. **RPC 不用 `FixedList`**（NetCode 源生成器会静默丢元素），统一 `FixedString` 字节流。
2. 单包 ≤ **1024B**（MTU 余量）。
3. 接收端按位图**收齐再执行**（collect-all-then-execute）。
4. `BoxResultChunkRPC.TotalBytes = -1` 表示结算失败（框太大/超限）。

### 2.4 历史

每条历史就是一条 `SelectionChange`（只存在于服务端）：

- `Layer`：这一步属于哪个目标层。Undo/Redo 后服务端把 `SelectionOptionCD.Layer` 切回该层，客户端 UI 与显示层（base/ghost）自动跟随，不会出现“撤销了但当前层看不到变化”。
- 内容：`ResetEntities/ResetTiles` + `Added/RemovedEntities`（带完整命令组）+ `Added/RemovedTiles`。
- 容量 `PlayerSelection.MaxHistory = 32`；空变化不入历史；新操作清空 Redo。
- 保存 / 清空选择时历史一起清，Ctrl+Z 不能复活已保存的选区。
- 客户端不保存历史，只保留当前选区的命令组。

---

## 3. 端到端流程

```
                 ┌────────────── 客户端 ──────────────┐        ┌──────────── 服务端 ────────────┐
按键 B ─────────►│ BlueprintUI.ShowUI/HideUI           │        │                                │
                 │ SelectHandler（层/模式/操作/筛选）   │──RPC──►│ BlueprintStateChangeServer     │
                 │ BuildingSelectClient                │◄─ghost─│ SelectionOptionCD / TileState  │
                 │   ├ 拖动：本地预览                  │        │                                │
                 │   ├ 松手：乐观写 record             │──RPC──►│ BuildingSelectServer           │
                 │   │        + BoxSettleRPC           │        │   扫 PlaceableCD / tileAccessor│
                 │   └ BoxResultClient ◄───────────────│◄─RPC───│   BoxResultChunkRPC（1024B）   │
                 │        收齐 → 回滚 → 重放 → 历史    │        │                                │
                 │ BlueprintUI.Save / Destory          │──RPC──►│ BuildingPlaceServer            │
                 └─────────────────────────────────────┘        └────────────────────────────────┘
```

### 3.1 开关 UI / 输入拦截 / 面板互斥

- 按键 `B`（`BuildingBlueprint_OpenUI`）→ `ShowUI/HideUI`。
- `ShowUI`：`Root` 显示、`SwitchUIState(1)`、启用 `BuildingSelectClient`、按配置清选区 / 退出放置模式。
- `HideUI`：关面板、**取消未完成的结算（回滚乐观提交）**、`SwitchUIState(0)`。
- 背包/菜单打开时 `BlueprintUI.Update` 自动 `HideUI`。
- `BlockInputSystem`：`SelectionOptionCD.Open` 为真时清 `Interact_HeldDown` / `SecondInteract_HeldDown`（只挡交互，不挡移动）。

### 3.2 目标层 / 模式 / 操作 / 物块筛选

```
UI 按钮 → SelectHandler.ChangeXxx → BlueprintStateChangeClient.SwitchState(action, value)
        → RPC → BlueprintStateChangeServer 写 SelectionOptionCD / TileTargetStateBuffer
        → ghost 同步回客户端 → SelectHandler.Update / BuildingSelectClient 观察
```

- 当前层唯一权威：`SelectHandler.Layer`（来自 `SelectionOptionCD.Layer`）。
- `BlueprintUI.Update` 每帧 `Marks.SetDisplayTile(Layer == Tile)`；**写 record / 查 record / 画哪层**都用它。
- 切层触发 `SwitchPreview`：`Marks.SwitchPreview` + `Info.Hide()`（关详情与蓝 check）。
- 切出 Check 模式时 `ExitCheckMode()` 收掉蓝标。

> 服务端必须知道当前选择状态（block/box 逻辑和原版攻击/交互语义都依赖它），因此 UI 状态继续放在服务端同步，不做本地化。RTT 成本可接受。

### 3.3 框选（核心）

#### 拖动中（服务端流式预览）

- 按下 Interact：服务端在 int2 鼠标格子变化时增量更新 `SelectedEntityBuffer` / `SelectedTileBuffer`（整个框，跨屏）；客户端 `ui.StartSelect()` → `Box.Begin()`（显示边框）。
- 鼠标移动：客户端**只**读玩家身上的这两个 ghost buffer，`ui.BoxOperate` → `Box.Box()` 更新 overlay：
  - 蓝 = 将加入；红 = 将删除；
  - Intersect：overlay 只画记录里在框内的格，base 全红。
  - **客户端只做“可视范围”裁剪**（渲染性能），不做任何选择语义判定：buffer 里选中的内容就是最终选择，镜头外的候选不进 overlay。
- 框的起止点、提交 RPC 用 `RoundToInt2`（服务端选择依据）；预览边框仍按浮点鼠标绘制，只影响观感，不参与判定。
- 服务端按“实体 footprint 与框**相交**（含边界）即选中”判定，物块按格包含，语义一致。
- 预览 buffer 比输入晚一个 tick：客户端除了鼠标格子变化，还会在 buffer 长度变化时补一次 overlay 刷新（鼠标停住也能看到最后一段）。
- 服务端只在**鼠标格子变化**时更新，不每帧执行；物块只扫框变化的边条（`DiffRect`：旧-新 = 删，新-旧 = 加），实体扫描复用旧的候选对比。

#### 松手（乐观显示 + 服务端权威运算）

1. 客户端直接用服务端预览 buffer 的内容（整个框）。
2. `Box.CommitLocal(layer, op, entities, tiles)`：先把**显示 record** 按 op 更新（New/Add/Subtract/Intersect 都做），清 overlay、`RebuildNow()` → **立即变绿、可查表**；此时命令组还不全（ex 数据只有服务端有）。
3. 生成请求 ID，`Box.SetPending(id)`，发送 `BoxCommitRPC { Player, ID, Layer, Operator, Start, End }`（int2）。
4. 服务端 `HandleCommit`：
   - 校验 connection / Open / 非 Place / 框边长 ≤512；
   - 用提交矩形重扫一次预览（保证框内容完整），构建完整实体（颜色/过滤/容器/ghost）和物块；
   - 把 op 应用到服务端选择（`SelectionOps.ApplyOp`），记录 `SelectionChange` 历史；
   - 重建服务端命令缓存（`SelectionOps.BuildCommands`），按连接/ID 交给 `BuildingPlaceServer`；
   - `Version++`，编码增量 `SelectionDeltaChunkRPC`（1024B/块）发回客户端。
5. 客户端 `SelectionDeltaClient` 按位图收齐 → 解码 → `Box.ApplyDelta`：
   - 校验 `BaseVersion == DisplayVersion`；不匹配就发 `SelectionResyncRPC` 请求全量；
   - 应用 reset / 增删（实体新增带命令组，删除只带身份；物块格整格增删）；
   - 更新 `DisplayVersion/CacheId`，清掉匹配的 pending；
   - `RebuildNow()`。
6. 增量语义：
   - `New` = Reset 该层 + 新增；
   - `Add / Subtract / Intersect` 只发增删；
   - Undo/Redo 发反向增量；
   - 只有 `New/Reset` 和版本不匹配重同步才会出现“完整列表”（按层）。

任何在途的选择变化（提交 / 点击 / 物块 / 撤销 / 清空 / 重同步）都会记一个请求 ID（`Box.PendingChangeID`），等对应增量回来才清。在途期间 `Save / Destory / ChangeTileState / Undo / Redo / Clear` 直接忽略，避免用旧命令组存档。服务端对 no-op 请求（例如撤销历史为空）也回一条同版本的**空增量**，保证 pending 一定会被清掉（否则 10s 超时后走重同步兜底）。

### 3.4 单选 / 检查 / 详情

**Click 模式**

- hover 仍用客户端本地 `PlaceableCD` / `tileAccessor` 查询（只做显示）。
- 点击 → `ClickSelectRPC`（cell/layer/op）→ 服务端查这个格子上的实体/物块并应用 Add/Remove，回传增量。
- 客户端不在本地改 record，等增量落地。

**Check 模式（`BlueprintUI.Update`）**

- `Marks.TryGetMark(mouseCell)` **只查当前显示层**（`markAtMain`）。
- hover 蓝色池；点击 → `Info.ShowEntity/ShowTiles` + `Marks.ShowCheck`。
- 蓝 check 是独立层（多格实体按 `MarkCount` 铺满）。
- 切目标 / 退出检查 → `Info.Hide()` / `ExitCheckMode()` 收掉蓝标和详情。

**详情面板**

- 实体槽位 / 物块开关；物块开关走 `Box.ChangeTileState`：本地原地切换 + `TileStateRPC`，服务端回增量确认。
- 结算未完成时开关被忽略。

### 3.5 切换目标 / 幽灵层

- 切层：`Marks.SwitchPreview` 只改显示层，不动 record。
- 非当前层 record 用半透明幽灵层绘制：
  - `sortingOrder = base - 1`；alpha = `GhostOpacity`（0 关闭）；
  - **幽灵层只画不查**。

### 3.6 撤销 / 重做 / 清空

- `Undo/Redo`：服务端保存 delta 历史，客户端只发 `SelectionUndoRPC`，服务端应用并回传反向增量。
  - 历史里的 `SelectionChange.Layer` 记录该步所在层；撤销/重做后服务端写回 `SelectionOptionCD.Layer`，客户端 UI 和显示层自动切过去。
- `ClearSelection(single)`：本地乐观清显示 + `SelectionClearRPC`，服务端重置对应层并回传 Reset 增量。
- `ClearAll`：硬重置（新世界等），不通知服务端。
- 每次 op 在服务端只记一条 `SelectionChange`。

### 3.7 保存

1. `Box.BuildSave` 用客户端累计的命令组 + `TileRecord` 拼出 `Commands`，算 `origin / Size`。
2. `SavesHandler.Save(info)` 写 JSON（`ID` 是 `[JsonIgnore]`，不落盘）。
3. `BuildingPlaceClient.SendCache(info)`：命令按 1024B 上传到服务端，服务端按 `(connection, ID)` 缓存；`info.ID` 由客户端分配（正数）。
4. `Box.ClearProjection()`：清客户端 record / 命令组 / mark（保留版本，等服务端确认）。
5. `BlueprintStateChangeClient.SwitchState(ClearSelection)` → 服务端 `BuildingSelectServer.RequestClear`：清空权威选择 + 历史，`Version++`，回传 `ResetAll` 增量。
   - 只清“选择”，**不清** `SendCache` 上传的蓝图缓存；之后放置这份蓝图可以直接用 `info.ID`，不再上传。

### 3.8 放置

1. `SelectBuilding`：读 `SavesHandler.Current` → `Prepare` → `SendCache`（`ID > 0` 时直接复用；磁盘载入 `ID == 0` 才上传）→ 预览窗口 + 放置预览 + `Place=1`；清空当前选区。
2. `PlacePreviewHanlder`：跟随鼠标 + 9 个锚点；左键 → `Place(info, anchor + pivot)`。
3. 服务端 `BuildingPlaceServer`：缓存收齐后按命令执行；非 god 模式按 `(ObjectID, variation)` 池化扣材料；`BlockIfNotEnough` 在客户端提前拦截。
4. 冷却：`min(3s, 1s + 命令数 × 0.01s)`。

### 3.9 销毁

- 实体：记录里的 `GhostID + GhostSpawnTick` → `PlaceCommandRPC.DestroyEntity`（远处实体也能拆）。
- 物块：`TileCD + 坐标` → `DestroyTile`。
- 权限：`DestoryPrivileges`（管理员）+ guest 检查在服务端。

---

## 4. 网络与不变量（review 重点）

| 方向 | 消息 | 分块 |
|---|---|---|
| C→S | `PlaceCommandChunkRPC` | 20B/条，51 条/包，`Total` |
| C→S | `PlaceCommandRPC` | 单条（Place/Destroy） |
| C→S | `BoxCommitRPC` | 单条（松手提交，int2 矩形） |
| C→S | `ClickSelectRPC` | 单条（单格选择） |
| C→S | `SelectionUndoRPC` / `SelectionClearRPC` / `TileStateRPC` / `SelectionResyncRPC` | 单条 |
| S→C | `SelectionDeltaChunkRPC` | 变长增量，1024B/包，`TotalBytes` + 版本 |
| C→S | `BlueprintStateChangeRpc` | 单条（UI 状态） |

不变量：

1. RPC 不用 `FixedList`；只用 `FixedString` 字节流。
2. 单包 ≤ 1024B；接收端位图收齐后才执行。
3. 世界查询只在服务端做（客户端 ghost 范围不够）。
4. 选择记录自包含；存档/放置/销毁不依赖实体存活。
5. 服务端每个 op/undo 只产生**一条** `SelectionChange`；客户端不维护选择历史。
6. op/undo 只发**增量**；完整列表只出现在 `New/Reset` 和版本重同步。
7. 任何在途选择变化（提交 / 点击 / 物块 / 撤销 / 清空 / 重同步）都会置 `Box.PendingChangeID`；对应增量回来才清，期间 `Save / Destory / ChangeTileState / Undo / Redo / Clear` 禁用。no-op 请求服务端也回空增量，靠 10s 超时 + 重同步兜底。
8. `SelectHandler.Layer` 是唯一权威；check 只查当前层。
9. 排序：ghost(-1) < base(0) < overlay(+1) < check/边框(+2) < hover(+3)。

---

## 5. Prefab / UI 接线（`BlueprintUI.prefab`）

```
BlueprintUI (ModUIAuthoring, BlueprintUI)
  root
    InfoPanelHandler
    Function Panels
      PlacePreview (PlacePreviewHanlder)
        Camera
      SavesHandler (SaveHandler)
      SelectHandler
    Camera                      ← 镜头锚点（BlueprintUI.Camera）
      MarkRenderer
        MarkContianer
        MarkTemplate (inactive)
      BoxSelector
        SelectBorder (inactive)
```

- `BlueprintUI` 序列化引用：
  `HoverMark / Camera / SelectHandler / SavesHandler / PreviewWindow / BuildingTemplate / PlaceHanlder / Marks / Box / Info`。
- `Awake` 注入：
  - `Marks.CameraRoot = Camera`、`Marks.HoverMark = HoverMark`；
  - `Box.Marks = Marks`、`Box.SelectHandler = SelectHandler`；
  - `Info.Box = Box`、`Info.Marks = Marks`。
- `MarkTemplate` 是模板；hover 也是模板（`BaseSortingOrder + 3`）。
- `InfoPanelHandler` 的 5 个引用已接好（之前是 `{fileID: 0}`）。
- 两个 `Camera` 节点不要混：
  - `Function Panels/PlacePreview/Camera` 是放置预览用；
  - `root/Camera`（`BlueprintUI.Camera`）是 mark / 边框的镜头锚点。
- 按钮事件（prefab）：
  `Save / Destory / SelectBuilding / ExitPlaceMode / ChangeTileState / ClearSelection`、
  `SwitchPivot × 9`、层/模式/操作/物块筛选、存档列表操作等。

---

## 6. 配置 / 按键 / 存档

配置（`mods/BuildingBlueprint/Config.cfg`）：

| 键 | 默认 | 作用域 | 说明 |
|---|---|---|---|
| `DestoryPrivileges` | true | Admin | 销毁需要管理员 |
| `ClearSelected` | true | Client | 开 UI 清选区 |
| `ExitPlaceMode` | true | Client | 开 UI 退出放置 |
| `HideMaterialWhenEnough` | false | Client | 材料够时隐藏清单 |
| `BlockIfNotEnough` | false | Client | 材料不足不发送放置 |
| `GhostOpacity` | 0.5 | Client | 0~0.9，0 关闭幽灵层 |

按键：

- `B` 开 / 关 UI（`BuildingBlueprint_OpenUI`）
- `Ctrl+Z` 撤销（`BuildingBlueprint_Undo`）
- `Ctrl+Y` 重做（`BuildingBlueprint_Redo`）

存档：

- `BuildingInfo { Name, Description, Version, Size, Commands }`。
- 旧版（无 `Version`）：`EntityInfos` + `TileInfos`（含 `Color`），读取时转成 Commands。
- 路径：`%LocalLow%/Pugstorm/Core Keeper/Steam/<id>/mods/BuildingBlueprint/<folder>/<name>.json`。
- 文件夹顺序：`FolderOrder.json`；支持搜索、改名、删除、复制/剪切/粘贴、导入/导出。

---

## 7. 与 HEAD（`2ca0a653 第一版重构`）的差异

### 7.1 修复的回归

- `SelectedEntityBuffer` 曾把数据字段改成 `SendData=false`，只同步实体引用：
  - 客户端超出 ghost 范围时引用变 `Entity.Null` → 实体被静默丢弃。
- `SelectedEntity` 丢失 `Color`；容器/过滤改为存档时从实体读：
  - 大蓝图出现“选得到、存不全”。
- 现在：
  - 记录重新自包含；
  - 服务端结算一次；
  - 远处销毁真正可用（ghostId + spawnTick）；
  - 单选多格实体按自身坐标分组；
  - Save 包围盒按坐标（多格实体取中心格）。

### 7.2 相对旧设计的改进

- 拖动期间只同步**基础候选**（ghost buffer），不每帧全图扫；物块只扫框变化边条。
- 选择变化用**命令增量**下发；`New/Reset` 和版本重同步才会出现完整列表。
- 服务端持有选择、布尔运算、历史、命令；客户端只做显示投影 + 存档。
- 保留旧设计的两个正确判断：
  1. 选择是世界查询，必须在服务端；
  2. 记录必须是自包含快照。

---

## 8. 审查热点（按优先级）

1. **`SelectionDeltaClient`**
   - S→C RPC 是否真能收到（`RpcSystem` 顺序、client world、定向 connection）；
   - 位图 / 长度校验；批量销毁；版本缺口触发重同步。
2. **`BuildingSelectServer` 的 RPC 处理**
   - 主线程结构：`ecb` 创建增量实体、查询收包、组件查找在结构变化后的有效性；
   - 512 边长、增量字节上限；服务端选择/历史的生命周期。
3. **乐观显示 + 增量收敛**
   - `CommitLocal` 立即改显示；`ApplyDelta` 的 reset/增删是幂等的；
   - 乐观条目缺 ghostId，必须由增量替换（`AddEntityGroup` 的 remove+add）；
   - pending 超时（10s）→ 清 pending 并重同步；任何在途选择请求都会置 pending，对应增量回来才清。
4. **版本 / 缓存**
   - `DisplayVersion` 与 `BaseVersion` 的匹配；`New/Reset` 与反向增量；
   - `CacheId` 只用于标记服务端缓存来源；放置按 `BuildingInfo.ID`：`ID > 0` 已上传，`ID == 0`（磁盘载入/换会话）重新上传。
5. **记录自包含**
   - 命令组位置是绝对坐标，存档时减 origin；
   - `SelectedEntity` 相等性（身份）与 HashSet 去重；
   - `SerializeEntities.GetMark` 的 group-relative offset。
6. **pending 与其它动作互斥**
   - Save / Destory / ChangeTileState / Undo / Redo / Clear / Begin / HideUI。
7. **客户端候选范围**
   - 预览 buffer 由服务端维护（整个框）；`PlaceableCD` 是否确实存在于客户端世界（hover 依赖它）。
8. **网络量**
   - New/重同步可能一次几十万字节、几百个 1024B RPC；
   - 乱序 / 重复 / 增量在途时的 UI 操作。
9. **UI 状态仍走 RTT**
   - Layer / Mode / Op / TileTarget 的同步窗口；
   - 是否要进一步本地化。
10. **旧功能回归面**
    - 存档兼容、预览窗口、锚点、材料统计、权限、输入拦截。

---

## 9. 测试清单

### 选择

1. 单屏：四个框选 op；松手立即变绿；结果补齐；Undo/Redo。
2. 跨屏（173×48）：
   - 实体 / 物块分别框选；
   - 保存数量 / 位置；
   - 松手后立刻切检查，点刚框的格子。
3. 单选：1×1 / 3×1 / 2×2（点角落）；hover / check / 详情 / 保存原点。
4. 切层：幽灵层显示；切层后 check 收掉；跨层 Undo 自动切层。
5. 物块筛选：全选/全不选/反选；保存时 `State` 过滤；详情面板开关。
6. 取消/异常路径：松手后立刻关 UI / 开新框选 / 撤销；版本不匹配时能自动重同步。
7. 增量：Add/Subtract/Intersect 只发增删；Undo/Redo 反向增量；New 后客户端列表与服务器一致。

### 保存 / 放置

8. 涂色、箱子内容、机器人手臂/收集器过滤器：
   保存 → 异地放置 → 对比。
9. 9 个锚点；材料不足（`BlockIfNotEnough` 开/关）；god/creative。
10. 大蓝图（2.4 万命令级）分块上传；冷却；连续放置。
11. **刚存完直接放置**：保存后选区应清空；选中这份蓝图放置应复用服务端缓存（不再上传）并成功。
12. 远处选中后销毁；无权限/guest 被拒。

### 网络 / 多人

13. 非主机客户端：选择增量能收到；connection 校验通过。
14. 关 UI 后服务端增量回来不会误应用（记录仍更新，重开 UI 显示正确）。
15. 版本缺口 / 重同步：手动触发 `SelectionResyncRPC` 后客户端列表完整。

---

## 10. 构建 / 仓库状态

- 影子编译：`C:\Users\Windows11\AppData\Local\Temp\opencode\bbcheck`，**0 错误**（仅一个无关的 `System.IO.Compression` 版本警告）。
- 影子工程不跑 NetCode 源生成器和 Burst —— **必须进 Unity/游戏验证**。
- 当前进度：**阶段 1（服务端流式预览）、阶段 2（服务端权威选择 + 增量）、阶段 3（保存时 SendCache + 状态动作清选择）已实施**；详见第 12.6 节。
- 所有改动未提交；HEAD = `2ca0a653 第一版重构`。
- 新增脚本（`SelectionRPCs / SelectionTypes / SelectionDeltaCodec / SelectionDeltaClient`）还没有 `.meta`，Unity 打开时自动生成。
- 已删除：`SelectedEntityBuffer/SelectedTileBuffer` 的旧版本（现在已按新预览用途恢复）、`BoxSettleRPC`、`BoxResultChunkRPC`、`BoxResultCodec`、`BoxResultClient`、`SelectionHistory`。
- `SelectionOptionCD` 去掉 `Start / Current / InteractHeld`。
- `BlueprintUIAction.Release` 去掉。

---

## 11. 已知假设（需在游戏内确认）

1. 客户端世界确实有 `PlaceableCD`（`MarkPlaceable` 在双方世界的 conversion 期都会执行；click 模式依赖它）。
2. 服务端 `PlayerGhost.connection` 在联机 / 单机下都非空且等于 `ReceiveRpcCommandRequest.SourceConnection`。
3. S→C 的 `IRpcCommand` 定向发送工作正常（`SendRpcCommandRequest.TargetConnection`）。
4. 结算 job 能通过 Burst / NetCode 源生成（影子编译覆盖不到）。
5. 大结果（几百个 1024B RPC）不会被限流或丢弃。
6. 客户端 64×48 物块小地图与 `CreateClientSubMapSystem` 的实际范围一致。
7. `GhostOpacity = 0` 时幽灵层完全不画（但仍保留 record）。

---

## 12. 复审后的设计变更（目标架构）

> 2026-11-21 复审结论。落地前以本节为准；第 3 章描述的是当前实现（阶段 1）。

### 12.1 坐标统一为 int2（对应审查点 2.3）

- 选择记录统一 `int2`。
- 阶段 2 已删除 `BoxSettleRPC`：框的起止点由服务端根据同步的 `ClientInput.mouseOrJoystickWorldPoint.RoundToInt2()` 计算，客户端提交的 `BoxCommitRPC` 也是 `int2`。
- 客户端预览边框仍用浮点鼠标绘制（纯视觉，不参与选择判定）；实际选择由服务端按 `RoundToInt2` 的矩形决定，提交 RPC 也用同样的 int2 起止点。
- 命中判定：实体 footprint 与框只要**相交**（含边界相接）就算选中，和物块按格包含一致，不做“必须完全包含”。

### 12.2 UI 状态保持在服务端（对应审查点 3.2）

- 保留 `SelectionOptionCD` / `TileTargetStateBuffer` 的服务端状态与 RPC 同步。
- 原因：服务端 block/box 逻辑、原版攻击/交互语义依赖这份状态；RTT 成本可接受。
- 不做 UI 状态本地化。

### 12.3 恢复服务端流式框选 + 服务端持有命令（对应审查点 3.3）

目标：

1. **服务端权威选择**：每个玩家一份已选集合（实体/物块）与历史；布尔运算在服务端做。
2. **拖动期间增量预览**：
   - 服务端只在**鼠标格子变化**时更新，不每帧全图扫；
   - 用新旧矩形做差（四条边 / 对称差），只对变化区域增删 preview buffer；
   - preview buffer 仍通过 ghost 同步给客户端，供 overlay 渲染（只含基础字段，不含容器/颜色等 ex 数据）。
3. **服务端算命令并增量下发**：
   - 服务端把 op 应用到已选集合；
   - `New/Reset` 下发该层的完整命令；`Add/Subtract/Intersect` 只下发**增量的命令组/删除身份**；
   - 客户端维护累计命令列表，存档直接写这份列表；
   - 服务端命令缓存（放置复用）已回退：与“保存后清空选区”冲突，后续若要恢复需要 pin。
4. **客户端不再同步 ex 数据**：
   - 客户端显示用的记录（格子/实体矩形/图标）从命令列表投影即可（Entity + Size + Direction / Tile）；
   - 容器、颜色、过滤器只在服务端读取/生成，随命令增量到达；
   - ghost preview buffer 只保留拖动期间的基础显示字段。
5. **撤销/重做**：服务端保存 delta 历史，Undo/Redo 走 RPC；服务端回传**反向增量**（不重发完整列表）。

需要删除/替换的当前实现：

- `BoxSettleRPC`、`BoxResultChunkRPC`、`BoxResultCodec`、`BoxResultClient`（选择快照路径）。
- 客户端 `BoxSelector` 的乐观提交/回滚/本地历史（改为服务端驱动）。
- `SelectedEntity` 里的容器/颜色/过滤/ghostId 字段（客户端显示不再需要；服务端选择结构里保留）。
- 恢复 `BlueprintUIAction.Release`（只发“松手”，不带坐标）。

新增/恢复：

- 服务端拖动状态（`Start/Current/InteractHeld`）。
- 服务端已选集合 + 历史（native）。
- S→C 增量 RPC：命令组增删 + 物块格增删（1024B 分块，位图收齐）。
- `BaseVersion/Version` 校验；版本不匹配时请求全量重同步（等价于一次 `Reset`）。

### 12.4 保存包围盒按坐标（对应审查点 3.7，已实施）

- `BlueprintUI.Save` 的包围盒回到按 record 坐标（实体取中心格）；
- 多格实体差半格可接受，放置锚点时边角更直观。

### 12.5 已确认

1. 撤销/重做放服务端：**是**。
2. 客户端显示从命令列表投影：**是**。
3. op/undo 只传**增量**；完整列表只在 `New/Reset` 和异常重同步时出现。**是**。

### 12.6 实施进度

- **阶段 1（已实施）**：
  - 恢复 `SelectedEntityBuffer` / `SelectedTileBuffer`（基础字段，ghost 同步）；
  - 服务端在 int2 鼠标格子变化时增量更新预览（物块只扫变化边条，实体与已有候选对比）；
  - 客户端拖动 overlay 与松手补录都直接读这两个 buffer（整个框，跨屏）；
  - `BoxSettleRPC` 坐标改为 `int2`（阶段 2 已删除该消息）。
- **阶段 2（已实施）**：
  - 服务端 `PlayerSelection`：实体命令组 + 物块格 + 历史 + 版本 + 命令缓存；
  - `BoxCommitRPC` / `ClickSelectRPC` / `SelectionUndoRPC` / `SelectionClearRPC` / `TileStateRPC` / `SelectionResyncRPC`；
  - S→C `SelectionDeltaChunkRPC`（1024B、位图收齐、`BaseVersion/Version`）；
  - 客户端 `SelectionDeltaClient` + `BoxSelector.ApplyDelta`：显示投影 + 命令组累计；
  - 存档直接写命令组；Undo/Redo/Clear/物块开关/单击全部服务端权威；
  - 删除 `BoxSettleRPC` / `BoxResultChunkRPC` / `BoxResultCodec` / `BoxResultClient` / 客户端历史。
- **阶段 3（已按新流程实现）**：
  - 保存时 `SendCache` 把命令缓存到服务端（客户端正 ID），与“当前选择”缓存无关；
  - 保存后通过 `BlueprintUIAction.ClearSelection` 清空服务端权威选择 + 历史，回传 `ResetAll`；
  - 放置直接复用这份上传缓存，不再上传；磁盘载入/换会话 `ID == 0` 时重新上传。
- **行为变化**：`Save` 后清空选区（客户端 record + 显示 + 服务端选择）；进入放置模式也会清空。
- **物块视觉修正**：
  - 预览 mark 会按当前鼠标矩形裁剪，避免服务端预览滞后导致框外残留；
  - `Box()`/`CommitLocal`/`ApplyDelta` 在重建前先按 `SelectHandler.Layer` 同步 `DisplayTile`，避免 tile 记录被按 entity 层画。
- **在途选择变化跟踪（已实施）**：
  - 提交 / 点击 / 物块 / 撤销 / 清空 / 重同步都记 `PendingChangeID`，对应增量回来才清；期间保存等动作被禁用；
  - 服务端 no-op 请求也回同版本空增量，避免 pending 卡死；10s 超时 + 重同步兜底。
- **跨层撤销（已实施）**：
  - `SelectionChange.Layer` 随每次变化记录；
  - Undo/Redo 时服务端把 `SelectionOptionCD.Layer` 写回该步所在层，客户端 UI/显示层自动切过去，不再出现“撤销了但当前层看不到”。
- **物块拖动预览修正（已实施）**：
  - `UpdatePreviewTiles` 的 `DiffRect` 结果用反了（旧-新当成新增、新-旧当成删除），导致拖动中 `PreviewTiles` 不增长、只有松手全量扫描才刷新；已改为 旧-新→删除、新-旧→新增；
  - 客户端增加 buffer 长度变化触发补刷新，覆盖“鼠标停住、服务端预览晚一个 tick”的最后一段。
- **框选命中统一（已实施）**：
  - 选择范围的**源头**完全交给服务端：预览/乐观提交都由 `SelectedEntityBuffer` / `SelectedTileBuffer` 决定，客户端不做“是否在框内”的判定；
  - 客户端只按**镜头可视范围**做渲染裁剪（和 `MarkRenderer` 同口径，+2 格边距），镜头移动会触发 overlay 重算；Click 模式仍本地查格做 hover；
  - 服务端判定改为“实体 footprint 与框相交即选中”（含边界），与物块按格包含一致；
  - 客户端预览边框仍用浮点鼠标（纯视觉）；选择/提交坐标由服务端按 `RoundToInt2` 决定。


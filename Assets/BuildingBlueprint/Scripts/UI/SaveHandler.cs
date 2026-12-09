using Assets.BuildingBlueprint.Scripts.Components;
using Assets.BuildingBlueprint.Scripts.Core;
using Assets.BuildingBlueprint.Scripts.Enums;
using Assets.BuildingBlueprint.Scripts.Systems;
using I2.Loc;
using Newtonsoft.Json;
using PugMod;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.UI
{
    public class SaveHandler : UILinearLayoutContainer
    {
        #region ========== 常量 & 静态字段 ==========
        private const string SAVE_HEADER = "BuildingBlueprint/BuildingSaves";
        private const string LEGACY_SAVE_HEADER = "BuildingBlueprint";
        private const string DEFAULT = "Default";
        private const string PATH_SEPARATOR = " > ";
        private const string SAVE_ROOT_NAME = "BuildingSaves";
        private const string SAVE_EXTENSION = ".json";
        private const string BACKUP_EXTENSION = ".pugbackup";
        private const string FOLDER_ORDER_FILE = "FolderOrder.json";
        private const string FOLDER_KEYS_FILE = "FolderKeys.json";
        private const string FOLDER_MARKER_FILE = ".keep";
        // 安全检查屏蔽了文件相关命名空间，这里维护一份跨平台都安全的非法文件名表
        private const string INVALID_NAME_CHARS = "\\/:*?\"<>|";
        private static readonly Encoding UTF8NoBom = new UTF8Encoding(false);
        private static readonly WaitForSeconds waitForSeconds0_1 = new(0.1f);
        private static readonly JsonSerializerSettings jsonSettings = new()
        {
            Converters = new List<JsonConverter>() { new Int2JsonConverter(), new PlaceCommand.Converter(), new BuildingInfo.Converter() }
        };
        #endregion

        #region ========== UI 引用 ==========
        public UISaveSearcher Searcher;
        public GameObject Detail;
        public SpriteRenderer ImportTip;
        public TextInputField Desc;
        private BoxCollider descCollider;
        public GameObject DetailMark;
        public UIFolder FolderTemplate;
        public UIBuildingInfo InfoTemplate;
        public UIBuildingMiniMap Preview;
        public UIPath UIPath;
        [SerializeField] private UICanEnableButton resetPreviewButton;
        private readonly List<FileButtonState> fileButtons = new();
        #endregion

        #region ========== 数据 ==========
        public BuildingInfo Current { get; private set; }
        // 材料按钮只在“恰好选中一个蓝图条目”时展示材料；
        // 多选（或多个条目 + 文件夹）时只显示按钮提示，不显示某个条目的材料。
        public bool IsSingleEntrySelection => HasSingleEntrySelection;
        public bool IsFavoritesView => isFavoritesView;
        private readonly Dictionary<string, List<BuildingInfo>> saves = new();
        // IMod.Init 里预读的蓝图，SaveHandler.Awake 直接接管，避免打开存档页时卡顿
        private static Dictionary<string, List<BuildingInfo>> preloadedSaves;
        private readonly List<UIFolder> folders = new();
        private readonly List<UIBuildingInfo> infos = new();
        private sealed class FileSelection
        {
            public readonly List<BuildingInfo> Infos = new();
            public readonly List<string> Folders = new();
            public bool IsEmpty => Infos.Count == 0 && Folders.Count == 0;
            public void Clear()
            {
                Infos.Clear();
                Folders.Clear();
            }
        }

        private readonly FileSelection cutSelection = new();
        private readonly FileSelection copySelection = new();
        private string searchKey = string.Empty;
        private bool isSearching;
        private bool isFavoritesView;
        private string currentFolder = string.Empty;
        private string selectedFolder;
        // 多选：Info 和文件夹各自维护一组，Current/selectedFolder 只表示“主选中项”
        private readonly HashSet<BuildingInfo> selectedInfos = new();
        private readonly HashSet<string> selectedFolders = new(StringComparer.OrdinalIgnoreCase);
        private BuildingInfo selectionAnchorInfo;
        private string selectionAnchorFolder;
        private bool selectionAnchorIsFolder;
        private readonly List<GameObject> selectionMarkClones = new();
        private UIFolder renamingFolder;
        private UIBuildingInfo renamingInfo;
        private UIBuildingProperty[] sortProperties;
        private readonly Dictionary<BuildingSortKey, SortState> sortStates = new();

        // ---- 列表型复用 ----
        // 列表被摊平成一维行序列（文件夹头 + 条目），只实例化“可见窗口 + 缓冲”的控件，
        // 上下各放一个 spacer 把总高度补回去，滚动条/滚动范围保持和完整列表一致。
        private struct Row
        {
            public bool Folder;
            public string FolderName;
            public BuildingInfo Info;
        }
        private readonly List<Row> rows = new();
        private ListSpacer topSpacer;
        private ListSpacer bottomSpacer;
        private float entryHeight;
        private float folderHeight;
        private bool rowHeightsCached;
        private bool rowsDirty;
        private float boundScroll = float.NaN;
        #endregion

        #region ========== 路径 & IO 工具 ==========
        private string GetFolderPath(string folderName)
        {
            if (string.IsNullOrEmpty(folderName))
                return SAVE_HEADER;
            return SAVE_HEADER + "/" + folderName.Replace('\\', '/');
        }
        private string GetFilePath(string folderName, string fileName) => GetFolderPath(folderName) + "/" + fileName + SAVE_EXTENSION;

        // 只支持 '/' 分隔；用于写文件前补目录
        private static string GetDirectoryPart(string path)
        {
            if (string.IsNullOrEmpty(path))
                return string.Empty;
            int slash = path.LastIndexOf('/');
            return slash > 0 ? path[..slash] : string.Empty;
        }

        private static bool IsValidFileName(string name)
        {
            if (string.IsNullOrEmpty(name) || name == "." || name == "..")
                return false;
            if (name != name.Trim() || name.EndsWith("."))
                return false;
            foreach (char c in name)
            {
                if (c < 32 || INVALID_NAME_CHARS.IndexOf(c) >= 0)
                    return false;
            }
            return true;
        }

        private static string GetParentPath(string folder)
        {
            if (string.IsNullOrEmpty(folder))
                return string.Empty;
            int slash = folder.LastIndexOf('/');
            return slash > 0 ? folder[..slash] : string.Empty;
        }

        private static string GetFolderName(string folder)
        {
            if (string.IsNullOrEmpty(folder))
                return string.Empty;
            int slash = folder.LastIndexOf('/');
            return slash >= 0 ? folder[(slash + 1)..] : folder;
        }

        private byte[] Serialize<T>(T obj) => UTF8NoBom.GetBytes(JsonConvert.SerializeObject(obj, Formatting.Indented, jsonSettings));
        private static T Deserialize<T>(byte[] data) => JsonConvert.DeserializeObject<T>(UTF8NoBom.GetString(data), jsonSettings);
        private T DeserializeFromFile<T>(string path) => Deserialize<T>(API.ConfigFilesystem.Read(path));

        private static bool LooksLikeJsonObject(byte[] data)
        {
            if (data == null)
                return false;
            for (int i = 0; i < data.Length; i++)
            {
                byte b = data[i];
                if (b == (byte)' ' || b == (byte)'\t' || b == (byte)'\r' || b == (byte)'\n' || b == 0xEF || b == 0xBB || b == 0xBF)
                    continue;
                return b == (byte)'{';
            }
            return false;
        }

        private void EnsureDirectoryExists(string path)
        {
            if (!API.ConfigFilesystem.DirectoryExists(path))
                API.ConfigFilesystem.CreateDirectory(path);
        }

        private void WriteToFile(string path, object obj)
        {
            var folder = GetDirectoryPart(path);
            if (!string.IsNullOrEmpty(folder))
                EnsureDirectoryExists(folder);
            API.ConfigFilesystem.Write(path, Serialize(obj));
        }

        // 文件夹本身不会在 GetAllFiles 里出现，放一个空标记文件让空文件夹也能被扫到
        private void EnsureFolderMarker(string folder)
        {
            if (string.IsNullOrEmpty(folder))
                return;
            var folderPath = GetFolderPath(folder);
            EnsureDirectoryExists(folderPath);
            var path = folderPath + "/" + FOLDER_MARKER_FILE;
            if (!API.ConfigFilesystem.FileExists(path))
                API.ConfigFilesystem.Write(path, Array.Empty<byte>());
        }

        private void SaveBuildingInfo(BuildingInfo info)
        {
            EnsureFolderMarker(info.Header);
            var path = GetFilePath(info.Header, info.Name);
            WriteToFile(path, info);
        }

        private void DeleteBuildingFile(BuildingInfo info)
        {
            var path = GetFilePath(info.Header, info.Name);
            if (API.ConfigFilesystem.FileExists(path))
                API.ConfigFilesystem.Delete(path);
        }
        #endregion

        #region ========== Unity 生命周期 ==========
        public override void Awake()
        {
            // 描述面板常驻；没有选中条目时小地图也保留，只清掉图标并回到 0,0
            Detail.SetActive(true);
            if (Preview != null)
                Preview.ClearSelection();
            if (Desc != null)
            {
                descCollider = Desc.GetComponent<BoxCollider>();
                if (descCollider != null)
                    descCollider.enabled = false;
            }
            ImportTip.gameObject.SetActive(false);
            if (DetailMark != null)
                DetailMark.SetActive(false);
            FolderTemplate.gameObject.SetActive(false);
            InfoTemplate.gameObject.SetActive(false);

            sortProperties = GetComponentsInChildren<UIBuildingProperty>(true);
            for (int i = 0; i < sortProperties.Length; i++)
            {
                SortState state = sortProperties[i].Key == BuildingSortKey.Name
                    ? SortState.Ascending
                    : SortState.Enabled;
                sortProperties[i].SetState(state);
                sortStates[sortProperties[i].Key] = state;
            }

            // 文件按钮分散在目录行和条目行，统一从 SaveHandler 下收集；
            // 具体启用条件由每个按钮上的 FileButtonState.AllowCondition 决定。
            CacheFileButtons();

            LoadAllData();

            base.Awake();
            RenderSaves();
            UpdatePath();
            RefreshFileButtons();
        }

        private void CacheFileButtons()
        {
            fileButtons.Clear();
            fileButtons.AddRange(transform.GetComponentsInChildren<FileButtonState>(true));
        }
        protected override void OnDisable()
        {
            base.OnDisable();
            isFavoritesView = false;
            RefreshFileButtons();
        }

        private void Update()
        {
            PollScroll();
            RefreshPreviewResetButton();
            // 文件夹重命名被取消（Esc/点到别处）时，Deactivate(false) 不会触发 onInputFieldDone，
            // 这里兜底退出编辑态并恢复显示，避免输入框的碰撞体一直开着。
            if (renamingFolder != null)
            {
                var folder = renamingFolder;
                if (!folder.gameObject.activeSelf || folder.Input == null || !folder.Input.inputIsActive)
                {
                    renamingFolder = null;
                    folder.EndRename();
                    if (folder.gameObject.activeSelf && folder.Input != null)
                        folder.Bind(folder.Header, GetFolderEntryCount(folder.Header));
                }
            }
            if (renamingInfo != null)
            {
                var widget = renamingInfo;
                if (!widget.gameObject.activeSelf || widget.Name == null || !widget.Name.inputIsActive)
                {
                    renamingInfo = null;
                    widget.EndRename();
                    if (widget.gameObject.activeSelf && widget.Name != null && widget.Info != null)
                        widget.Bind(widget.Info);
                }
            }
            if (!Searcher.inputIsActive)
                return;
            var key = Searcher.pugText.GetText();
            if (searchKey == key)
                return;
            searchKey = key;
            isSearching = !string.IsNullOrEmpty(searchKey);
            // 过滤结果变了，回到顶部才看得到新列表的开头
            if (Scroll != null)
                Scroll?.ResetScroll();
            RenderSaves();
        }
        #endregion

        #region ========== 数据加载 ==========
        // 旧版蓝图直接放在 BuildingBlueprint/ 下（和 Config.cfg 同级）。
        // 新目录是 BuildingBlueprint/BuildingSaves。
        // 迁移按旧顶层文件夹整组处理：先把蓝图复制到新目录，
        // 确认全部到位后用 DeleteDirectory 真正删掉旧文件夹。
        // 注意：IConfigFilesystem.Delete 只是改名成 .pugbackup，不会物理删除；
        // DeleteDirectory 才是真删，所以这里按文件夹整体清理。
        private static void MigrateLegacySaves()
        {
            var sys = API.ConfigFilesystem;
            if (!sys.DirectoryExists(LEGACY_SAVE_HEADER))
                return;

            var prefix = LEGACY_SAVE_HEADER + "/";
            // 旧顶层每个文件夹下的全部可见文件
            var legacyFiles = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            // 其中属于蓝图存档的文件
            var blueprintFiles = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var loose = new List<string>();
            var legacyIndexes = new List<string>();

            foreach (var file in sys.GetAllFiles())
            {
                var normalized = file.Replace('\\', '/');
                if (!normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    continue;

                var relative = normalized[prefix.Length..];
                if (relative.Equals("Config.cfg", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (relative.Equals("BuildingSaves", StringComparison.OrdinalIgnoreCase)
                    || relative.StartsWith("BuildingSaves/", StringComparison.OrdinalIgnoreCase))
                    continue;

                // 旧索引文件没有迁移价值
                if (relative.Equals(FOLDER_ORDER_FILE, StringComparison.OrdinalIgnoreCase)
                    || relative.Equals(FOLDER_KEYS_FILE, StringComparison.OrdinalIgnoreCase))
                {
                    legacyIndexes.Add(normalized);
                    continue;
                }

                int slash = relative.IndexOf('/');
                if (slash <= 0)
                {
                    // 旧版根目录下散落的蓝图
                    if (relative.EndsWith(SAVE_EXTENSION, StringComparison.OrdinalIgnoreCase))
                        loose.Add(relative);
                    continue;
                }

                var top = relative[..slash];
                if (top.StartsWith(".", StringComparison.Ordinal))
                    continue;

                if (!legacyFiles.TryGetValue(top, out var all))
                    legacyFiles[top] = all = new List<string>();
                all.Add(relative);

                if (!relative.EndsWith(SAVE_EXTENSION, StringComparison.OrdinalIgnoreCase)
                    && !relative.EndsWith(FOLDER_MARKER_FILE, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!blueprintFiles.TryGetValue(top, out var bp))
                    blueprintFiles[top] = bp = new List<string>();
                bp.Add(relative);
            }

            // 旧索引在顶层，不能为了它们整个删 BuildingBlueprint，只能软删除
            foreach (var path in legacyIndexes)
                TryDelete(sys, path);

            foreach (var pair in blueprintFiles)
            {
                var top = pair.Key;
                legacyFiles.TryGetValue(top, out var all);
                MigrateLegacyFolder(sys, top, pair.Value, all);
            }

            // 根目录散落的旧蓝图：复制到新目录后软删除旧文件
            foreach (var relative in loose)
            {
                var source = LEGACY_SAVE_HEADER + "/" + relative;
                var target = SAVE_HEADER + "/" + relative;
                if (CopyLegacyFile(sys, source, target))
                    TryDelete(sys, source);
            }

            // 上一次迁移可能只留下 .pugbackup（GetAllFiles 看不到），
            // 用新目录里的顶层文件夹名反查旧目录，把残留整个删掉。
            CleanupLegacyBackupFolders(sys, blueprintFiles.Keys, legacyFiles.Keys);
        }

        private static bool CopyLegacyFile(IConfigFilesystem sys, string source, string target)
        {
            try
            {
                if (sys.FileExists(target))
                {
                    // 已经迁过：内容一致才算完成，不一致则保留旧文件，避免覆盖新存档
                    var oldData = sys.Read(source);
                    var newData = sys.Read(target);
                    return oldData != null && newData != null && oldData.SequenceEqual(newData);
                }

                var dir = GetDirectoryPart(target);
                if (!string.IsNullOrEmpty(dir) && !sys.DirectoryExists(dir))
                    sys.CreateDirectory(dir);
                sys.Write(target, sys.Read(source));
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"迁移旧蓝图失败: {source} -> {target}\n{ex}");
                return false;
            }
        }

        private static void MigrateLegacyFolder(IConfigFilesystem sys, string top, List<string> relatives, List<string> allFiles)
        {
            // 文件夹里除了蓝图还有别的东西时，迁移照做，但不能整个删掉
            bool canDelete = allFiles == null || relatives.Count == allFiles.Count;

            bool ok = true;
            foreach (var relative in relatives)
            {
                var source = LEGACY_SAVE_HEADER + "/" + relative;
                var target = SAVE_HEADER + "/" + relative;
                if (CopyLegacyFile(sys, source, target))
                    continue;
                ok = false;
                break;
            }

            if (!ok || !canDelete)
                return;

            // 复制完成，物理删除整个旧文件夹（连带 .pugbackup / .pugtmp）
            var oldTop = LEGACY_SAVE_HEADER + "/" + top;
            try
            {
                if (sys.DirectoryExists(oldTop))
                    sys.DeleteDirectory(oldTop);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"删除旧蓝图目录失败: {oldTop}\n{ex}");
            }
        }

        private static void CleanupLegacyBackupFolders(IConfigFilesystem sys, IEnumerable<string> migratedTops, IEnumerable<string> visibleLegacyTops)
        {
            var known = new HashSet<string>(migratedTops, StringComparer.OrdinalIgnoreCase);
            // 旧目录里还有可见文件的，不能删
            var keep = new HashSet<string>(visibleLegacyTops, StringComparer.OrdinalIgnoreCase);
            var newPrefix = SAVE_HEADER + "/";
            foreach (var file in sys.GetAllFiles())
            {
                var normalized = file.Replace('\\', '/');
                if (!normalized.StartsWith(newPrefix, StringComparison.OrdinalIgnoreCase))
                    continue;

                var relative = normalized[newPrefix.Length..];
                int slash = relative.IndexOf('/');
                if (slash <= 0)
                    continue;

                var top = relative[..slash];
                // 每个顶层文件夹只处理一次；已经迁移过的在上面删过了
                if (!known.Add(top))
                    continue;
                if (keep.Contains(top))
                    continue;

                // 新目录里有这个文件夹，旧目录里却只剩备份，直接整个删掉
                var oldTop = LEGACY_SAVE_HEADER + "/" + top;
                try
                {
                    if (sys.DirectoryExists(oldTop))
                        sys.DeleteDirectory(oldTop);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"清理旧蓝图目录失败: {oldTop}\n{ex}");
                }
            }
        }

        private static void TryDelete(IConfigFilesystem sys, string path)
        {
            try
            {
                if (sys.FileExists(path))
                    sys.Delete(path);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"删除旧蓝图失败: {path}\n{ex}");
            }
        }

        // IMod.Init 调用：提前把蓝图文件读进内存，避免第一次打开存档页时卡顿
        public static void PreloadAll()
        {
            if (preloadedSaves != null)
                return;
            preloadedSaves = ReadAllSaves();
        }

        private void LoadAllData()
        {
            saves.Clear();
            var data = preloadedSaves ?? ReadAllSaves();
            preloadedSaves = null;
            foreach (var pair in data)
                saves[pair.Key] = pair.Value;

            EnsureFolder(string.Empty);
            ScanFoldersFromDisk();
            EnsureFolder(DEFAULT);
            EnsureDirectoryExists(GetFolderPath(DEFAULT));
            EnsureFolderMarker(DEFAULT);

            if (!saves.ContainsKey(currentFolder))
                currentFolder = string.Empty;

            DeleteLegacyMetadata();
        }

        private static Dictionary<string, List<BuildingInfo>> ReadAllSaves()
        {
            var sys = API.ConfigFilesystem;
            MigrateLegacySaves();

            var result = new Dictionary<string, List<BuildingInfo>>(StringComparer.OrdinalIgnoreCase);
            var rootPrefix = SAVE_HEADER + "/";
            foreach (var file in sys.GetAllFiles())
            {
                var normalized = file.Replace('\\', '/');
                if (!normalized.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!normalized.EndsWith(SAVE_EXTENSION, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (normalized.EndsWith("/" + FOLDER_ORDER_FILE, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (normalized.EndsWith("/" + FOLDER_KEYS_FILE, StringComparison.OrdinalIgnoreCase))
                    continue;

                var relative = normalized[rootPrefix.Length..];
                if (IsHiddenRelativePath(relative))
                    continue;
                int slash = relative.LastIndexOf('/');
                var folder = slash >= 0 ? relative[..slash] : string.Empty;
                if (!result.TryGetValue(folder, out var list))
                    result[folder] = list = new List<BuildingInfo>();

                try
                {
                    var data = sys.Read(file);
                    if (!LooksLikeJsonObject(data))
                        continue;
                    var info = Deserialize<BuildingInfo>(data);
                    if (info == null)
                    {
                        Debug.LogError($"反序列化失败 (null): {file}");
                        continue;
                    }
                    info.Header = folder;
                    info.Date = ResolveDate(sys, info, file);
                    list.Add(info);
                }
                catch (Exception ex)
                {
                    Debug.LogError($"加载文件失败: {file}\n{ex}");
                }
            }
            return result;
        }

        // 旧版存档没有 Date 字段，或者迁移时文件被重写导致 Date 变成迁移时间。
        // 文件名本身是创建时的 yy-MM-dd HH_mm_ss，取更早的那个作为创建时间。
        // 重命名过的蓝图文件名不再是时间戳，就保留 JSON 里的 Date。
        private static DateTime ResolveDate(IConfigFilesystem sys, BuildingInfo info, string file)
        {
            DateTime? nameDate = TryParseFileNameDate(file);
            if (info.Date == default)
                return nameDate ?? sys.GetFileTime(file).ToLocalTime();

            if (nameDate.HasValue && nameDate.Value < info.Date)
                return nameDate.Value;

            return info.Date;
        }

        private static DateTime? TryParseFileNameDate(string file)
        {
            var normalized = file.Replace('\\', '/');
            int slash = normalized.LastIndexOf('/');
            var name = slash >= 0 ? normalized[(slash + 1)..] : normalized;
            if (name.EndsWith(SAVE_EXTENSION, StringComparison.OrdinalIgnoreCase))
                name = name[..^SAVE_EXTENSION.Length];

            return DateTime.TryParseExact(name, "yy-MM-dd HH_mm_ss",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                ? date
                : null;
        }

        // ConfigFilesystem 没有目录枚举接口，只能按文件推导文件夹；
        // 空文件夹靠 NewFolder 时写入的 .keep 标记文件保留。
        private void ScanFoldersFromDisk()
        {
            var rootPrefix = SAVE_HEADER + "/";
            foreach (var file in API.ConfigFilesystem.GetAllFiles())
            {
                var normalized = file.Replace('\\', '/');
                if (!normalized.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                    continue;
                int slash = normalized.LastIndexOf('/');
                if (slash <= SAVE_HEADER.Length)
                    continue;
                var folder = normalized[rootPrefix.Length..slash];
                if (IsHiddenRelativePath(folder))
                    continue;
                if (!string.IsNullOrEmpty(folder))
                    EnsureFolder(folder);
            }
        }

        private void DeleteLegacyMetadata()
        {
            try
            {
                var orderPath = SAVE_HEADER + "/" + FOLDER_ORDER_FILE;
                if (API.ConfigFilesystem.FileExists(orderPath))
                    API.ConfigFilesystem.Delete(orderPath);
                var keysPath = SAVE_HEADER + "/" + FOLDER_KEYS_FILE;
                if (API.ConfigFilesystem.FileExists(keysPath))
                    API.ConfigFilesystem.Delete(keysPath);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"清理旧文件夹索引失败: {ex.Message}");
            }
        }

        private void EnsureFolder(string folder)
        {
            folder ??= string.Empty;
            if (!saves.ContainsKey(folder))
                saves[folder] = new List<BuildingInfo>();
            if (folder.Length == 0)
                return;
            int slash = folder.LastIndexOf('/');
            EnsureFolder(slash > 0 ? folder[..slash] : string.Empty);
        }

        #endregion

        #region ========== 公开操作 ==========
        // 重新从磁盘读取蓝图列表
        public void Refresh()
        {
            LoadAllData();
            RenderSaves();
        }

        // 让当前详情/选中的文件夹进入重命名输入
        public void RenameCurrent()
        {
            if (!HasSingleEntrySelection && !HasSingleFolderSelection)
                return;
            CancelRename();
            if (Current == null)
            {
                if (selectedFolder == null)
                    return;
                for (int i = 0; i < folders.Count; i++)
                {
                    var folder = folders[i];
                    if (folder == null || !folder.gameObject.activeSelf || folder.Header != selectedFolder)
                        continue;
                    renamingFolder = folder;
                    folder.BeginRename();
                    return;
                }
                return;
            }
            renamingFolder = null;
            for (int i = 0; i < infos.Count; i++)
            {
                var widget = infos[i];
                if (widget == null || !widget.gameObject.activeSelf || !ReferenceEquals(widget.Info, Current))
                    continue;
                if (widget.Name == null)
                    continue;
                renamingInfo = widget;
                widget.BeginRename();
                return;
            }
        }

        private void CancelRename()
        {
            if (renamingFolder != null)
            {
                var folder = renamingFolder;
                renamingFolder = null;
                folder.EndRename();
            }
            if (renamingInfo != null)
            {
                var info = renamingInfo;
                renamingInfo = null;
                info.EndRename();
            }
        }

        public void Save(BuildingInfo info)
        {
            LeaveFavorites();
            var folder = selectedFolder ?? currentFolder;
            var target = string.IsNullOrEmpty(folder) ? DEFAULT : folder;
            EnsureFolder(target);
            info.Name = DateTime.Now.ToString("yy-MM-dd HH_mm_ss");
            info.Header = target;
            if (info.Date == default)
                info.Date = DateTime.Now;
            saves[target].Add(info);

            SaveBuildingInfo(info);
            // 在根目录保存时默认落到 Default，保存后直接进入该层，方便看到新蓝图
            currentFolder = target;
            ClearSelectedSets();
            Current = null;
            selectedFolder = null;
            CloseDetail();
            selectedInfos.Add(info);
            SetAnchorEntry(info);
            RenderSaves(true);
            // 新保存的条目作为选中项，并滚动到它在当前排序下的位置
            SelectAndNavigateToFirstSelected();
        }

        public void NewFolder()
        {
            if (isFavoritesView)
                return;
            if (isSearching)
                return;

            var baseName = LocalizationManager.GetTranslation("BuildingBlueprint/FolderName");
            var name = baseName;
            var path = string.IsNullOrEmpty(currentFolder) ? name : currentFolder + "/" + name;
            int i = 0;

            while (saves.ContainsKey(path) || API.ConfigFilesystem.DirectoryExists(GetFolderPath(path)))
            {
                name = $"{baseName}({++i})";
                path = string.IsNullOrEmpty(currentFolder) ? name : currentFolder + "/" + name;
            }

            API.ConfigFilesystem.CreateDirectory(GetFolderPath(path));
            EnsureFolderMarker(path);
            EnsureFolder(path);
            saves[path] = new List<BuildingInfo>();
            RenderSaves();
        }

        // 左键删除当前多选中的所有条目/文件夹
        public void DeleteSelected()
        {
            if (!HasSelection)
                return;

            var folders = selectedFolders.ToList();
            var infos = selectedInfos.ToList();
            // 父文件夹被选中时，子文件夹/子条目会随父目录一起删除，避免重复处理
            var topFolders = folders
                .Where(f => !folders.Any(p =>
                    !string.Equals(p, f, StringComparison.OrdinalIgnoreCase) && IsDescendantFolder(f, p)))
                .ToList();

            foreach (var folder in topFolders)
                RemoveFolder(folder, false);
            foreach (var info in infos)
            {
                if (topFolders.Any(f => info.Header == f || IsDescendantFolder(info.Header, f)))
                    continue;
                RemoveBuilding(info, false);
            }

            ClearSelectedSets();
            RenderSaves();
            UpdatePath();
        }

        private void RemoveFolder(string folder, bool render = true)
        {
            if (string.IsNullOrEmpty(folder) || folder == DEFAULT)
                return;

            var prefix = folder + "/";
            foreach (var key in saves.Keys.Where(x => x == folder || x.StartsWith(prefix)).ToList())
            {
                foreach (var info in saves[key])
                    BuildingPlaceClient.Forget(info);
                saves.Remove(key);
            }

            PruneSelectionFolder(cutSelection, folder, prefix);
            PruneSelectionFolder(copySelection, folder, prefix);

            API.ConfigFilesystem.DeleteDirectory(GetFolderPath(folder));
            if (currentFolder == folder || currentFolder.StartsWith(prefix))
                currentFolder = GetParentPath(folder);
            if (selectedFolder != null && (selectedFolder == folder || selectedFolder.StartsWith(prefix)))
                selectedFolder = null;
            if (render)
            {
                RenderSaves();
                UpdatePath();
            }
        }

        private void RemoveBuilding(BuildingInfo info, bool render = true)
        {
            if (info == null)
                return;
            var folder = info.Header;
            if (saves.TryGetValue(folder, out var list))
                list.Remove(info);
            EnsureFolderMarker(folder);
            BuildingPlaceClient.Forget(info);
            DeleteBuildingFile(info);

            // 删除的条目若还在剪贴板里，一并移除
            cutSelection.Infos.Remove(info);
            copySelection.Infos.Remove(info);
            if (render)
                RenderSaves();
        }

        // 左键：只记录当前多选的引用，粘贴时再深拷贝
        public void Copy()
        {
            if (!HasSelection)
                return;
            copySelection.Clear();
            FillSelection(copySelection, false);
            cutSelection.Clear();
            RefreshFileButtons();
        }

        // 右键：把当前条目序列化到系统剪切板，便于分享/导入
        public void CopyToClipboard()
        {
            if (Current == null || !HasSingleEntrySelection)
                return;
            GUIUtility.systemCopyBuffer = JsonConvert.SerializeObject(Current, Formatting.Indented, jsonSettings);
        }

        public void Cut()
        {
            // 收藏视图只是收藏项的聚合列表，不允许在这里剪切原文件
            if (isFavoritesView || !HasSelection)
                return;
            cutSelection.Clear();
            FillSelection(cutSelection, false);
            copySelection.Clear();
            RefreshFileButtons();
        }

        // 把当前多选整理成顶层的文件夹 + 不在这些文件夹里的条目，避免父目录和子项重复
        private void FillSelection(FileSelection target, bool includeNested)
        {
            var folders = new List<string>();
            if (includeNested)
            {
                folders.AddRange(selectedFolders);
            }
            else
            {
                foreach (var folder in selectedFolders)
                {
                    bool nested = selectedFolders.Any(parent =>
                        !string.Equals(parent, folder, StringComparison.OrdinalIgnoreCase) &&
                        IsDescendantFolder(folder, parent));
                    if (!nested)
                        folders.Add(folder);
                }
            }

            foreach (var folder in folders)
            {
                if (!target.Folders.Contains(folder))
                    target.Folders.Add(folder);
            }

            foreach (var info in selectedInfos)
            {
                if (!includeNested &&
                    folders.Any(folder => info.Header == folder || IsDescendantFolder(info.Header, folder)))
                    continue;
                if (!target.Infos.Contains(info))
                    target.Infos.Add(info);
            }
        }

        private static void PruneSelectionFolder(FileSelection selection, string folder, string prefix)
        {
            selection.Infos.RemoveAll(info =>
                info == null || info.Header == folder || info.Header?.StartsWith(prefix) == true);
            selection.Folders.RemoveAll(f => f == folder || f.StartsWith(prefix));
        }

        private static string RenameFolderPath(string path, string oldPath, string newPath, string oldPrefix)
        {
            if (string.Equals(path, oldPath, StringComparison.OrdinalIgnoreCase))
                return newPath;
            if (path != null && path.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase))
                return newPath + path[oldPath.Length..];
            return path;
        }

        private static void RenameSelectionFolder(FileSelection selection, string oldPath, string newPath, string oldPrefix)
        {
            for (int i = 0; i < selection.Folders.Count; i++)
                selection.Folders[i] = RenameFolderPath(selection.Folders[i], oldPath, newPath, oldPrefix);
            foreach (var info in selection.Infos)
                info.Header = RenameFolderPath(info.Header, oldPath, newPath, oldPrefix);
        }

        private BuildingInfo CloneInfo(BuildingInfo info)
        {
            if (info == null)
                return null;
            return Deserialize<BuildingInfo>(Serialize(info));
        }

        public void Import()
        {
            if (isFavoritesView)
                return;

            var data = GUIUtility.systemCopyBuffer;
            try
            {
                var info = Deserialize<BuildingInfo>(UTF8NoBom.GetBytes(data)) ?? throw new Exception("反序列化返回 null");
                info.Favorite = false;
                StartCoroutine(ReportImport(true));
                Save(info);
            }
            catch
            {
                StartCoroutine(ReportImport(false));
            }
        }

        public void ClearSearch()
        {
            Searcher.ResetText();
            searchKey = string.Empty;
            isSearching = false;
            RenderSaves();
        }

        public void RefreshSearch()
        {
            if (Searcher == null)
                return;
            if (!string.IsNullOrEmpty(searchKey))
                RenderSaves();
        }


        // 兼容旧版 BlueprintUI.prefab 的 Delete 右键事件；重新导出资源包后该事件已移除，可删掉此空实现。
        public void SwitchDeleteMode() { }

        // 左键：批量收藏/取消收藏选中的蓝图（文件夹无效）
        public void ToggleFavorite()
        {
            if (selectedInfos.Count == 0)
                return;

            // 全部已收藏 -> 取消；否则全部收藏
            bool favorite = !selectedInfos.All(info => info.Favorite);
            foreach (var info in selectedInfos)
            {
                info.Favorite = favorite;
                SaveBuildingInfo(info);
            }

            for (int i = 0; i < infos.Count; i++)
            {
                var widget = infos[i];
                if (widget == null || !widget.gameObject.activeSelf || widget.Info == null)
                    continue;
                if (selectedInfos.Contains(widget.Info))
                    widget.SetFavorite(favorite);
            }

            if (isFavoritesView)
                RenderSaves();
            else
                RefreshSelection();
        }

        // 右键：进入收藏列表
        public void OpenFavorites()
        {
            if (isFavoritesView)
            {
                ExitFavoritesToRoot();
                return;
            }
            ClearSelectedSets();
            isFavoritesView = true;
            selectedFolder = null;
            Current = null;
            CloseDetail();
            Scroll?.ResetScroll();
            RenderSaves();
            UpdatePath();
        }

        private void LeaveFavorites()
        {
            if (!isFavoritesView)
                return;
            isFavoritesView = false;
            currentFolder = string.Empty;
            selectedFolder = null;
        }

        private void ExitFavoritesToRoot()
        {
            ClearSelectedSets();
            isFavoritesView = false;
            currentFolder = string.Empty;
            selectedFolder = null;
            Current = null;
            CloseDetail();
            Scroll?.ResetScroll();
            RenderSaves();
            UpdatePath();
        }
        #endregion

        #region ========== 编辑操作 ==========
        public void FinishEditDesc()
        {
            if (!Desc.inputIsActive || Current == null)
                return;
            Current.Description = Desc.pugText.GetText();
            SaveBuildingInfo(Current);
        }

        public void FinishEditName(UIBuildingInfo go)
        {
            if (!go.Name.inputIsActive)
                return;

            if (ReferenceEquals(renamingInfo, go))
                renamingInfo = null;
            var info = go.Info;
            var oldName = info.Name;
            var newName = go.Name.pugText.GetText();
            if (oldName == newName)
            {
                go.EndRename();
                return;
            }
            if (string.IsNullOrEmpty(newName))
            {
                go.Name.pugText.Render(oldName, false, true);
                go.EndRename();
                return;
            }

            if (!IsValidFileName(newName))
            {
                go.Name.pugText.Render(oldName, false, true);
                go.EndRename();
                return;
            }

            try
            {
                var newPath = GetFilePath(info.Header, newName);
                if (API.ConfigFilesystem.FileExists(newPath))
                {
                    go.Name.pugText.Render(oldName, false, true);
                    go.EndRename();
                    return;
                }

                DeleteBuildingFile(info);
                info.Name = newName;
                SaveBuildingInfo(info);
                go.EndRename();
                RenderSaves(true);
            }
            catch (Exception ex)
            {
                Debug.LogError($"重命名失败: {ex.Message}");
                go.Name.pugText.Render(oldName, false, true);
                go.EndRename();
            }
        }

        public void FinishEditFolder(UIFolder go)
        {
            if (!go.Input.inputIsActive)
                return;

            renamingFolder = null;
            var newName = go.Input.pugText.GetText();
            var oldPath = go.Header;
            if (GetFolderName(oldPath) == newName)
            {
                go.EndRename();
                return;
            }

            if (!IsValidFileName(newName))
            {
                go.Input.pugText.Render(GetFolderName(oldPath), false, true);
                go.EndRename();
                return;
            }

            if (oldPath == DEFAULT)
                newName = DEFAULT;

            var parent = GetParentPath(oldPath);
            var newPath = string.IsNullOrEmpty(parent) ? newName : parent + "/" + newName;
            if (string.IsNullOrEmpty(newName) || saves.ContainsKey(newPath) ||
                API.ConfigFilesystem.DirectoryExists(GetFolderPath(newPath)))
            {
                go.Input.pugText.Render(GetFolderName(oldPath), false, true);
                go.EndRename();
                return;
            }

            try
            {
                var oldPrefix = oldPath + "/";
                var affected = saves.Keys.Where(x => x == oldPath || x.StartsWith(oldPrefix)).ToList();
                foreach (var key in affected)
                {
                    var suffix = key.Length == oldPath.Length ? string.Empty : key[oldPath.Length..];
                    var target = newPath + suffix;
                    saves[target] = saves[key];
                    if (key != oldPath)
                        saves.Remove(key);
                    foreach (var info in saves[target])
                        info.Header = target;
                }
                saves.Remove(oldPath);
                saves[newPath] = saves.GetValueOrDefault(newPath) ?? new List<BuildingInfo>();

                var sys = API.ConfigFilesystem;
                sys.CopyDirectory(GetFolderPath(oldPath), GetFolderPath(newPath));
                sys.DeleteDirectory(GetFolderPath(oldPath));

                if (currentFolder == oldPath || currentFolder.StartsWith(oldPrefix))
                    currentFolder = newPath + currentFolder[oldPath.Length..];
                if (selectedFolder != null && (selectedFolder == oldPath || selectedFolder.StartsWith(oldPrefix)))
                    selectedFolder = newPath + selectedFolder[oldPath.Length..];
                if (selectedFolders.Count > 0)
                {
                    var renamed = selectedFolders
                        .Select(f => RenameFolderPath(f, oldPath, newPath, oldPrefix))
                        .ToList();
                    selectedFolders.Clear();
                    foreach (var folder in renamed)
                        selectedFolders.Add(folder);
                }
                RenameSelectionFolder(cutSelection, oldPath, newPath, oldPrefix);
                RenameSelectionFolder(copySelection, oldPath, newPath, oldPrefix);

                go.Header = newPath;
                go.EndRename();
                RenderSaves(true);
                UpdatePath();
            }
            catch (Exception ex)
            {
                Debug.LogError($"重命名文件夹失败: {ex.Message}");
                go.Input.pugText.Render(GetFolderName(oldPath), false, true);
                go.EndRename();
            }
        }
        #endregion

        #region ========== 剪切/粘贴 ==========
        // 粘贴：把剪切/复制的所有条目和文件夹粘贴到当前所在文件夹
        public void Paste()
        {
            if (isFavoritesView)
                return;
            if (cutSelection.IsEmpty && copySelection.IsEmpty)
                return;

            var pastedFolders = new List<string>();
            var pastedInfos = new List<(string Header, string Name)>();
            foreach (var folder in cutSelection.Folders.ToList())
            {
                var newFolder = PasteFolderCore(folder, true);
                if (newFolder != null)
                    pastedFolders.Add(newFolder);
            }
            foreach (var info in cutSelection.Infos.ToList())
            {
                if (PasteCutCore(info, out var moved))
                    pastedInfos.Add((moved.Header, moved.Name));
            }
            foreach (var folder in copySelection.Folders.ToList())
            {
                var newFolder = PasteFolderCore(folder, false);
                if (newFolder != null)
                    pastedFolders.Add(newFolder);
            }
            foreach (var info in copySelection.Infos.ToList())
            {
                var created = PasteCopiedCore(info);
                if (created != null)
                    pastedInfos.Add((created.Header, created.Name));
            }

            bool changed = pastedFolders.Count > 0 || pastedInfos.Count > 0;
            if (changed)
            {
                LoadAllData();
                // 剪切内容成功粘贴后清空；复制内容保留，方便连续粘贴
                cutSelection.Clear();
                ApplyPastedSelection(pastedFolders, pastedInfos);
            }
            RefreshFileButtons();
        }

        private bool PasteCutCore(BuildingInfo info, out BuildingInfo moved)
        {
            moved = info;
            if (info == null)
                return false;

            var targetFolder = currentFolder;
            var oldFolder = info.Header;
            if (oldFolder != targetFolder)
            {
                if (saves.TryGetValue(oldFolder, out var oldList))
                    oldList.Remove(info);
                DeleteBuildingFile(info);
                info.Header = targetFolder;
                if (!saves.TryGetValue(targetFolder, out var targetList))
                {
                    targetList = new List<BuildingInfo>();
                    saves[targetFolder] = targetList;
                    EnsureFolderMarker(targetFolder);
                }
                targetList.Add(info);
            }

            SaveBuildingInfo(info);
            return true;
        }

        // 复制/剪切文件夹：只复制可见文件（备份不跟着复制），移动时复制完再删源目录
        private string PasteFolderCore(string source, bool move)
        {
            if (string.IsNullOrEmpty(source))
                return null;

            var parent = currentFolder;
            if (parent == source || parent.StartsWith(source + "/", StringComparison.Ordinal))
                return null;
            if (!saves.ContainsKey(source) && !API.ConfigFilesystem.DirectoryExists(GetFolderPath(source)))
                return null;

            var newPath = MakeUniqueFolderPath(parent, GetFolderName(source));
            try
            {
                CopyFolderFiles(source, newPath);
                if (move)
                    API.ConfigFilesystem.DeleteDirectory(GetFolderPath(source));
            }
            catch (Exception ex)
            {
                Debug.LogError($"粘贴文件夹失败: {ex}");
                return null;
            }
            return newPath;
        }

        private void CopyFolderFiles(string source, string destination)
        {
            var sys = API.ConfigFilesystem;
            var sourcePrefix = GetFolderPath(source) + "/";
            var destinationPath = GetFolderPath(destination);
            EnsureDirectoryExists(destinationPath);

            foreach (var file in sys.GetAllFiles())
            {
                var normalized = file.Replace('\\', '/');
                if (!normalized.StartsWith(sourcePrefix, StringComparison.OrdinalIgnoreCase))
                    continue;

                var relative = normalized[sourcePrefix.Length..];
                var target = destinationPath + "/" + relative;
                var dir = GetDirectoryPart(target);
                if (!string.IsNullOrEmpty(dir))
                    EnsureDirectoryExists(dir);
                sys.Write(target, sys.Read(file));
            }

            EnsureFolderMarker(destination);
        }

        private string MakeUniqueFolderPath(string parent, string baseName)
        {
            var prefix = string.IsNullOrEmpty(parent) ? string.Empty : parent + "/";
            var path = prefix + baseName;
            int i = 0;
            while (saves.ContainsKey(path) || API.ConfigFilesystem.DirectoryExists(GetFolderPath(path)))
                path = $"{prefix}{baseName}({++i})";
            return path;
        }

        // 把内部复制的条目粘贴成当前文件夹里的一份新蓝图
        private BuildingInfo PasteCopiedCore(BuildingInfo source)
        {
            var targetFolder = currentFolder;
            if (!saves.TryGetValue(targetFolder, out var list))
            {
                list = new List<BuildingInfo>();
                saves[targetFolder] = list;
                EnsureFolderMarker(targetFolder);
            }

            var info = CloneInfo(source);
            if (info == null)
                return null;

            // 复制保留原名字；重名时按文件系统习惯追加 (1)、(2)…
            var baseName = string.IsNullOrEmpty(source?.Name)
                ? DateTime.Now.ToString("yy-MM-dd HH_mm_ss")
                : source.Name;
            var name = baseName;
            int i = 0;
            while (list.Any(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)) ||
                   API.ConfigFilesystem.FileExists(GetFilePath(targetFolder, name)))
            {
                name = $"{baseName}({++i})";
            }

            info.Name = name;
            info.Header = targetFolder;
            info.Date = DateTime.Now;

            list.Add(info);
            SaveBuildingInfo(info);
            return info;
        }

        public void ClearCut()
        {
            cutSelection.Clear();
            copySelection.Clear();
            RefreshFileButtons();
        }
        #endregion

        #region ========== UI 交互 ==========
        // 多选只认物理 Ctrl / Shift，避免 PICK_UP_10 / PICK_UP_HALF 被换绑后误触
        internal static (bool Ctrl, bool Shift) GetSelectionModifiers()
        {
            bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            return (ctrl, shift);
        }

        private bool HasSelection => selectedInfos.Count > 0 || selectedFolders.Count > 0;
        private int SelectionCount => selectedInfos.Count + selectedFolders.Count;
        private bool HasSingleEntrySelection => selectedInfos.Count == 1 && selectedFolders.Count == 0;
        private bool HasSingleFolderSelection => selectedFolders.Count == 1 && selectedInfos.Count == 0;

        private void ClearSelectedSets(bool clearAnchor = true)
        {
            selectedInfos.Clear();
            selectedFolders.Clear();
            if (!clearAnchor)
                return;
            selectionAnchorInfo = null;
            selectionAnchorFolder = null;
            selectionAnchorIsFolder = false;
        }

        private void ClearSelection()
        {
            ClearSelectedSets();
            Current = null;
            selectedFolder = null;
        }

        private void SetAnchorEntry(BuildingInfo info)
        {
            selectionAnchorIsFolder = false;
            selectionAnchorInfo = info;
            selectionAnchorFolder = null;
        }

        private void SetAnchorFolder(string folder)
        {
            selectionAnchorIsFolder = true;
            selectionAnchorInfo = null;
            selectionAnchorFolder = folder;
        }

        private int FindAnchorRowIndex()
        {
            if (selectionAnchorIsFolder)
                return rows.FindIndex(r => r.Folder &&
                    string.Equals(r.FolderName, selectionAnchorFolder, StringComparison.OrdinalIgnoreCase));
            if (selectionAnchorInfo != null)
                return rows.FindIndex(r => !r.Folder && ReferenceEquals(r.Info, selectionAnchorInfo));
            return -1;
        }

        private void SelectRangeTo(int index, bool additive)
        {
            if (index < 0)
                return;
            int anchor = FindAnchorRowIndex();
            if (anchor < 0)
                anchor = index;
            if (!additive)
                ClearSelectedSets(false);
            int start = Math.Min(anchor, index);
            int end = Math.Max(anchor, index);
            for (int i = start; i <= end; i++)
            {
                var row = rows[i];
                if (row.Folder)
                    selectedFolders.Add(row.FolderName);
                else if (row.Info != null)
                    selectedInfos.Add(row.Info);
            }
        }

        private bool ToggleEntrySelection(BuildingInfo info)
        {
            if (selectedInfos.Remove(info))
                return false;
            selectedInfos.Add(info);
            return true;
        }

        private bool ToggleFolderSelection(string folder)
        {
            if (selectedFolders.Remove(folder))
                return false;
            selectedFolders.Add(folder);
            return true;
        }

        private void SetPrimaryEntry(BuildingInfo info)
        {
            Current = info;
            selectedFolder = null;
            Detail.SetActive(true);
            if (descCollider != null)
                descCollider.enabled = true;
            if (Preview != null)
                Preview.gameObject.SetActive(true);
            Desc.SetInputText(info?.Description ?? string.Empty);
            Preview?.Refresh(info);
        }

        private void SetPrimaryFolder(string folder)
        {
            Current = null;
            selectedFolder = folder;
            CloseDetail();
            selectedFolder = folder;
        }

        private void PromotePrimary()
        {
            if (selectedInfos.Count > 0)
            {
                SetPrimaryEntry(selectedInfos.First());
                return;
            }
            if (selectedFolders.Count > 0)
            {
                SetPrimaryFolder(selectedFolders.First());
                return;
            }
            ClearSelection();
            CloseDetail();
        }

        public void SelectEntry(UIBuildingInfo go) => SelectEntry(go, false, false);

        public void SelectEntry(UIBuildingInfo go, bool mod1, bool mod2)
        {
            if (go == null || go.Info == null)
                return;

            if (mod1 || mod2)
            {
                if (mod2)
                {
                    int index = rows.FindIndex(r => !r.Folder && ReferenceEquals(r.Info, go.Info));
                    SelectRangeTo(index, mod1);
                }
                else
                {
                    ToggleEntrySelection(go.Info);
                    SetAnchorEntry(go.Info);
                }

                if (selectedInfos.Contains(go.Info))
                    SetPrimaryEntry(go.Info);
                else if (ReferenceEquals(Current, go.Info))
                    PromotePrimary();
                RefreshSelection();
                RefreshFileButtons();
                return;
            }

            ClearSelectedSets();
            selectedInfos.Add(go.Info);
            SetAnchorEntry(go.Info);
            SetPrimaryEntry(go.Info);
            RefreshSelection();
            RefreshFileButtons();
        }

        public void SelectFolder(UIFolder go) => SelectFolder(go, false, false);

        public void SelectFolder(UIFolder go, bool mod1, bool mod2)
        {
            if (go == null)
                return;

            if (mod1 || mod2)
            {
                if (mod2)
                {
                    int index = rows.FindIndex(r => r.Folder &&
                        string.Equals(r.FolderName, go.Header, StringComparison.OrdinalIgnoreCase));
                    SelectRangeTo(index, mod1);
                }
                else
                {
                    ToggleFolderSelection(go.Header);
                    SetAnchorFolder(go.Header);
                }

                if (selectedFolders.Contains(go.Header))
                    SetPrimaryFolder(go.Header);
                else if (selectedFolder == go.Header)
                    PromotePrimary();
                RefreshSelection();
                RefreshFileButtons();
                return;
            }

            // 已经单选这个文件夹时，再点一次进入
            if (HasSingleFolderSelection &&
                string.Equals(selectedFolder, go.Header, StringComparison.OrdinalIgnoreCase))
            {
                EnterFolder(go.Header);
                return;
            }

            ClearSelectedSets();
            selectedFolders.Add(go.Header);
            SetAnchorFolder(go.Header);
            SetPrimaryFolder(go.Header);
            RefreshSelection();
            RefreshFileButtons();
        }

        public void EnterFolder(string folder)
        {
            ClearSelectedSets();
            isFavoritesView = false;
            currentFolder = folder ?? string.Empty;
            selectedFolder = null;
            Current = null;
            CloseDetail();
            Scroll.ResetScroll();
            RenderSaves();
            UpdatePath();
        }

        public void Back()
        {
            if (isFavoritesView)
            {
                ExitFavoritesToRoot();
                return;
            }
            if (string.IsNullOrEmpty(currentFolder))
                return;
            EnterFolder(GetParentPath(currentFolder));
        }

        // 关闭按钮：关闭蓝图存档页面，回到选择/信息面板
        public void ClosePanel()
        {
            BlueprintUI.Ins.ShowInfoContainer();
        }

        private void RefreshSelection()
        {
            RepinDetailMark();
        }

        // 兼容旧绑定
        public void SwitchDetail(UIBuildingInfo go) => SelectEntry(go);

        private void CloseDetail()
        {
            // 描述面板和小地图都保留；没有选中条目时只回零并清掉图标
            if (Preview != null)
                Preview.ClearSelection();
            Current = null;
            if (Desc != null)
            {
                if (Desc.inputIsActive)
                    Desc.Deactivate(false);
                Desc.SetInputText(string.Empty);
            }
            if (descCollider != null)
                descCollider.enabled = false;
        }

        private void UpdatePath()
        {
            if (isFavoritesView)
            {
                var favorites = LocalizationManager.GetTranslation("BuildingBlueprint/Favorites");
                if (string.IsNullOrEmpty(favorites))
                    favorites = "Favorites";
                Searcher?.SetSearchScope(favorites);
                UIPath?.SetPath(
                    FitSavePath(new[] { favorites }),
                    SAVE_ROOT_NAME + PATH_SEPARATOR + favorites);
                return;
            }
            var folders = string.IsNullOrEmpty(currentFolder)
                ? System.Array.Empty<string>()
                : currentFolder.Split('/');
            // 搜索 hint 显示当前所在目录名；根目录显示 BuildingSaves
            Searcher?.SetSearchScope(folders.Length == 0 ? SAVE_ROOT_NAME : folders[folders.Length - 1]);
            var full = folders.Length == 0
                ? SAVE_ROOT_NAME
                : SAVE_ROOT_NAME + PATH_SEPARATOR + string.Join(PATH_SEPARATOR, folders);
            UIPath?.SetPath(FitSavePath(folders), full);
        }

        // 存档路径固定从 BuildingSaves 开始；只有实际宽度超过路径文本自身 maxWidth 才省略
        private string FitSavePath(string[] folders)
        {
            string full = folders.Length == 0
                ? SAVE_ROOT_NAME
                : SAVE_ROOT_NAME + PATH_SEPARATOR + string.Join(PATH_SEPARATOR, folders);

            if (FitsPath(full))
                return full;

            // 先保留根目录和尾部文件夹，中间用 ... 省略
            if (folders.Length > 1)
            {
                for (int keep = folders.Length - 1; keep >= 1; keep--)
                {
                    var tail = string.Join(PATH_SEPARATOR, folders, folders.Length - keep, keep);
                    var candidate = SAVE_ROOT_NAME + PATH_SEPARATOR + "..." + PATH_SEPARATOR + tail;
                    if (FitsPath(candidate))
                        return candidate;
                }
            }

            // 根目录都放不下时，只保留尾部路径
            for (int keep = folders.Length; keep >= 1; keep--)
            {
                var tail = string.Join(PATH_SEPARATOR, folders, folders.Length - keep, keep);
                var candidate = "..." + PATH_SEPARATOR + tail;
                if (FitsPath(candidate))
                    return candidate;
            }

            // 单个文件夹名也太长：按实际渲染宽度从尾部保留字符
            for (int len = full.Length - 1; len > 0; len--)
            {
                var candidate = "..." + full[^len..];
                if (FitsPath(candidate))
                    return candidate;
            }
            return "...";
        }

        private bool FitsPath(string path)
        {
            return UIPath == null || UIPath.Fits(path);
        }
        #endregion

        #region ========== 材料匹配 ==========
        private bool MatchesMaterial(BuildingInfo info, string keyword)
        {
            if (string.IsNullOrEmpty(keyword))
                return false;

            var materials = info.GetMaterails(out var variations);

            bool isNumeric = int.TryParse(keyword, out var keywordId);

            for (int i = 0; i < materials.Count; i++)
            {
                var material = materials[i];

                if (isNumeric && (int)material.objectID == keywordId)
                    return true;

                var name = PlayerController.GetObjectName(new ContainedObjectsBuffer()
                {
                    objectData = new()
                    {
                        objectID = material.objectID,
                        variation = variations[i],
                    }
                }, true);

                if (name?.text?.Contains(keyword, StringComparison.OrdinalIgnoreCase) == true)
                    return true;
            }
            return false;
        }
        #endregion

        #region ========== 渲染 ==========
        public void RenderSaves(bool keepDetail = false)
        {
            // 关闭详情和选择，但保持剪贴板状态
            if (!keepDetail)
            {
                ClearSelectedSets();
                selectedFolder = null;
                CloseDetail();
            }
            RebuildRows();
            rowsDirty = true;
            boundScroll = float.NaN;
            // 不再每次打开/保存都回到顶部：沿用当前滚动位置。
            // 搜索词变化时由 Update 显式 ResetScroll。
            float scroll = Scroll != null && Scroll.scrollingContent != null
                ? Scroll.scrollingContent.localPosition.y
                : 0f;
            BindRows(scroll, true);
            rowsDirty = false;
            UpdatePath();
            RefreshFileButtons();
        }

        // 剪切/复制缓冲区里是否有内容
        private bool HasClipboard => !cutSelection.IsEmpty || !copySelection.IsEmpty;

        private void RefreshFileButtons()
        {
            var condition = CaptureFileButtonCondition();
            for (int i = 0; i < fileButtons.Count; i++)
                fileButtons[i].Refresh(condition);
        }

        private FileButtonCondition CaptureFileButtonCondition()
        {
            var condition = FileButtonCondition.None;

            if (isFavoritesView || !string.IsNullOrEmpty(currentFolder))
                condition |= FileButtonCondition.CanGoBack;
            if (selectedInfos.Count > 0)
                condition |= FileButtonCondition.HasSelectedBlueprint;
            if (selectedInfos.Count > 0 || selectedFolders.Count > 0)
                condition |= FileButtonCondition.HasSelection;
            if (SelectionCount == 1)
                condition |= FileButtonCondition.SingleSelection;
            if (HasSingleEntrySelection)
                condition |= FileButtonCondition.SingleEntry;
            if (HasClipboard)
                condition |= FileButtonCondition.HasClipboard;
            if (!isFavoritesView)
                condition |= FileButtonCondition.NotFavoritesView;
            if (!isSearching)
                condition |= FileButtonCondition.NotSearching;

            return condition;
        }

        private static void SetFileButtonEnabled(UICanEnableButton button, bool enable)
        {
            if (button != null && button.Enable != enable)
                button.SetState(enable);
        }

        // 预览没有拖动过时，复位按钮不可用
        private void RefreshPreviewResetButton()
        {
            if (resetPreviewButton == null || Preview == null)
                return;
            SetFileButtonEnabled(resetPreviewButton, Current != null && Preview.IsPanned);
        }

        // 滚动区空白处本身也有一块 BoxCollider（挂在 SaveHandler 根节点上），
        // UIMouse 点击空白时会选中 SaveHandler 自己，而不是“没有 UI 元素”。
        // 因此直接在这里处理空白点击，比在 Update 里轮询 Input 更可靠。
        public override void OnLeftClicked(bool mod1, bool mod2)
        {
            base.OnLeftClicked(mod1, mod2);
            if (IsMultiSelectModifierDown())
                return;
            // 点到的不是列表空白（比如条目、文件夹、滚动条、右侧详情）就不处理
            if (!IsMouseInsideScrollWindow() || IsPointerOverSelectableRow())
                return;
            if (!HasSelection)
                return;

            ClearSelection();
            CloseDetail();
            RefreshSelection();
            RefreshFileButtons();
        }

        // 和 UIScrollWindow 的滚轮判定保持一致：鼠标点在滚动窗口矩形内
        private bool IsMouseInsideScrollWindow()
        {
            if (Scroll == null || Manager.ui == null || Manager.ui.mouse == null ||
                Manager.ui.mouse.pointer == null)
                return false;

            Vector3 position = Manager.ui.mouse.pointer.transform.position;
            Vector2 size = new Vector2(Scroll.windowWidth, Scroll.windowHeight);
            Vector2 half = size / 2f;
            Vector3 center = Scroll.transform.position;
            Rect rect = new Rect(
                new Vector2(center.x, center.y) + Scroll.windowLocalCenter - half,
                size);
            return rect.Contains(position);
        }

        private static bool IsMultiSelectModifierDown()
        {
            var (ctrl, shift) = GetSelectionModifiers();
            return ctrl || shift;
        }

        private bool IsPointerOverSelectableRow()
        {
            if (Manager.ui == null || Manager.ui.mouse == null || Manager.ui.mouse.pointer == null)
                return false;

            Vector3 position = Manager.ui.mouse.pointer.transform.position;
            for (int i = 0; i < infos.Count; i++)
            {
                var widget = infos[i];
                if (widget == null || !widget.gameObject.activeSelf)
                    continue;
                var collider = widget.GetComponent<BoxCollider>();
                if (collider != null && collider.bounds.Contains(position))
                    return true;
            }
            for (int i = 0; i < folders.Count; i++)
            {
                var widget = folders[i];
                if (widget == null || !widget.gameObject.activeSelf)
                    continue;
                var collider = widget.GetComponent<BoxCollider>();
                if (collider != null && collider.bounds.Contains(position))
                    return true;
            }
            return false;
        }

        private int FindFirstSelectedRowIndex()
        {
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                if (row.Folder)
                {
                    if (selectedFolders.Contains(row.FolderName))
                        return i;
                }
                else if (row.Info != null && selectedInfos.Contains(row.Info))
                {
                    return i;
                }
            }
            return -1;
        }

        // 按当前排序找到第一个已选项，设为详情主项并滚动到它
        private void SelectAndNavigateToFirstSelected()
        {
            int index = FindFirstSelectedRowIndex();
            if (index < 0)
                return;

            var row = rows[index];
            if (row.Folder)
                SetPrimaryFolder(row.FolderName);
            else if (row.Info != null)
                SetPrimaryEntry(row.Info);

            RefreshSelection();
            RefreshFileButtons();
            ScrollToRow(index);
        }

        private void ScrollToRow(int rowIndex)
        {
            if (Scroll == null || Scroll.scrollingContent == null)
                return;
            if (rowIndex < 0 || rowIndex >= rows.Count)
                return;

            CacheRowHeights();
            float gap = Layout != null ? 0.0625f * Layout.gapBetweenItems : 0f;
            float padStart = Layout != null ? 0.0625f * Layout.paddingStart : 0f;
            float padEnd = Layout != null ? 0.0625f * Layout.paddingEnd : 0f;

            float top = padStart;
            for (int i = 0; i < rowIndex; i++)
                top += RowHeight(rows[i]) + gap;

            float total = padStart + padEnd - gap;
            for (int i = 0; i < rows.Count; i++)
                total += RowHeight(rows[i]) + gap;
            float maxScroll = Math.Max(0f, total - Math.Max(0.001f, Scroll.windowHeight));
            float scroll = Math.Min(top, maxScroll);

            var local = Scroll.scrollingContent.localPosition;
            local.y = scroll;
            Scroll.scrollingContent.localPosition = local;
            boundScroll = scroll;
            BindRows(scroll, true);
        }

        // 粘贴完成后，用“文件夹路径 + 条目 Header/Name”在新数据里找回对象并选中
        private void ApplyPastedSelection(
            List<string> folders,
            List<(string Header, string Name)> infos)
        {
            ClearSelectedSets();
            Current = null;
            selectedFolder = null;
            CloseDetail();

            foreach (var folder in folders)
            {
                if (saves.ContainsKey(folder))
                    selectedFolders.Add(folder);
            }
            foreach (var (header, name) in infos)
            {
                if (!saves.TryGetValue(header, out var list))
                    continue;
                var info = list.FirstOrDefault(x => x.Name == name);
                if (info != null)
                    selectedInfos.Add(info);
            }

            RenderSaves(true);
            if (SelectionCount > 1)
            {
                // 多选粘贴后不设置详情主项，只保留多选并滚动到第一个已选项
                Current = null;
                selectedFolder = null;
                CloseDetail();
                RefreshSelection();
                RefreshFileButtons();
                int first = FindFirstSelectedRowIndex();
                if (first >= 0)
                    ScrollToRow(first);
                return;
            }
            SelectAndNavigateToFirstSelected();
        }

        // 把当前目录的子文件夹和蓝图条目摊平成“行”：文件夹永远在蓝图前面
        private void RebuildRows()
        {
            rows.Clear();
            bool searching = !string.IsNullOrEmpty(searchKey);

            if (isFavoritesView)
            {
                var favorites = new List<BuildingInfo>();
                foreach (var folderList in saves.Values)
                {
                    for (int i = 0; i < folderList.Count; i++)
                    {
                        var info = folderList[i];
                        if (!info.Favorite)
                            continue;
                        if (searching && !MatchesSearch(info))
                            continue;
                        favorites.Add(info);
                    }
                }

                SortFiles(favorites);
                for (int i = 0; i < favorites.Count; i++)
                    rows.Add(new Row { Info = favorites[i] });
                return;
            }

            var subfolders = GetSubFolders(currentFolder);
            bool folderSearch = Searcher == null || Searcher.SearchFolder;
            // 递归搜索时，子目录里的文件夹名也要参与匹配（像文件系统搜索一样）
            if (searching && folderSearch && Searcher != null && Searcher.SearchDirectory)
            {
                var seen = new HashSet<string>(subfolders, StringComparer.OrdinalIgnoreCase);
                foreach (var folder in saves.Keys)
                {
                    if (!IsDescendantFolder(folder, currentFolder))
                        continue;
                    if (!GetFolderName(folder).Contains(searchKey, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (seen.Add(folder))
                        subfolders.Add(folder);
                }
                SortFolders(subfolders);
            }
            foreach (var folder in subfolders)
            {
                if (searching)
                {
                    if (!folderSearch)
                        continue;
                    if (!GetFolderName(folder).Contains(searchKey, StringComparison.OrdinalIgnoreCase))
                        continue;
                }
                rows.Add(new Row { Folder = true, FolderName = folder });
            }

            if (!saves.TryGetValue(currentFolder, out var list))
                return;

            List<BuildingInfo> filtered = list;
            if (searching)
            {
                filtered = new List<BuildingInfo>();
                foreach (var x in list)
                {
                    if (!MatchesSearch(x))
                        continue;
                    x.Header = currentFolder;
                    filtered.Add(x);
                }

                // 高级搜索：包含子目录内容
                if (Searcher != null && Searcher.SearchDirectory)
                {
                    foreach (var pair in saves)
                    {
                        if (pair.Key == currentFolder || !IsDescendantFolder(pair.Key, currentFolder))
                            continue;
                        foreach (var x in pair.Value)
                        {
                            if (MatchesSearch(x))
                                filtered.Add(x);
                        }
                    }
                }
                SortFiles(filtered);
            }
            else
            {
                // 排序直接作用到真实数据，后续增删/重绑不会回到旧顺序
                SortFiles(list);
            }
            foreach (var info in filtered)
            {
                if (!searching)
                    info.Header = currentFolder;
                rows.Add(new Row { Info = info });
            }
        }

        private static bool IsDescendantFolder(string folder, string parent)
        {
            if (string.IsNullOrEmpty(parent))
                return !string.IsNullOrEmpty(folder);
            return folder.StartsWith(parent + "/", StringComparison.OrdinalIgnoreCase);
        }

        private bool MatchesSearch(BuildingInfo info)
        {
            if (string.IsNullOrEmpty(searchKey))
                return true;

            bool building = Searcher == null || Searcher.SearchBuilding;
            bool extra = Searcher == null || Searcher.SearchExtra;

            if (building && (info.Name?.Contains(searchKey, StringComparison.OrdinalIgnoreCase) ?? false))
                return true;
            if (extra && (info.Description?.Contains(searchKey, StringComparison.OrdinalIgnoreCase) ?? false))
                return true;
            if (extra && MatchesMaterial(info, searchKey))
                return true;
            return false;
        }

        private int GetFolderEntryCount(string folder)
        {
            folder = NormalizeFolder(folder);
            int count = saves.TryGetValue(folder, out var list) && list != null ? list.Count : 0;
            count += GetSubFolders(folder).Count;
            return count;
        }

        private static string NormalizeFolder(string folder)
        {
            if (string.IsNullOrEmpty(folder))
                return string.Empty;
            return folder.Replace('\\', '/').TrimEnd('/');
        }

        private List<string> GetSubFolders(string parent)
        {
            parent = NormalizeFolder(parent);
            var result = new List<string>();
            var seen = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
            string prefix = parent.Length == 0 ? string.Empty : parent + "/";

            void Add(string key)
            {
                key = NormalizeFolder(key);
                if (string.IsNullOrEmpty(key) ||
                    string.Equals(key, parent, System.StringComparison.OrdinalIgnoreCase) ||
                    !key.StartsWith(prefix, System.StringComparison.OrdinalIgnoreCase))
                    return;
                var rest = key[prefix.Length..];
                if (rest.Length == 0 || rest.Contains('/'))
                    return;
                if (seen.Add(key))
                    result.Add(key);
            }

            foreach (var key in saves.Keys)
                Add(key);

            SortFolders(result);
            return result;
        }

        // 文件夹行和搜索结果里的文件夹共用同一套排序规则
        private void SortFolders(List<string> folders)
        {
            var active = GetActiveSort(out bool descending);
            if (active == BuildingSortKey.Size)
            {
                folders.Sort((a, b) =>
                {
                    int cmp = GetFolderEntryCount(a).CompareTo(GetFolderEntryCount(b));
                    return descending ? -cmp : cmp;
                });
            }
            else
            {
                // Date 排序时文件夹忽略日期，固定按名称升序；Name 排序时跟随升降序
                bool desc = active == BuildingSortKey.Name && descending;
                folders.Sort((a, b) => desc
                    ? string.Compare(GetFolderName(b), GetFolderName(a), StringComparison.OrdinalIgnoreCase)
                    : string.Compare(GetFolderName(a), GetFolderName(b), StringComparison.OrdinalIgnoreCase));
            }
        }

        private BuildingSortKey GetActiveSort(out bool descending)
        {
            foreach (var pair in sortStates)
            {
                if (pair.Value == SortState.Ascending || pair.Value == SortState.Descending)
                {
                    descending = pair.Value == SortState.Descending;
                    return pair.Key;
                }
            }

            for (int i = 0; i < sortProperties.Length; i++)
            {
                var state = sortProperties[i].State;
                if (state == SortState.Ascending || state == SortState.Descending)
                {
                    descending = state == SortState.Descending;
                    return sortProperties[i].Key;
                }
            }

            descending = false;
            return BuildingSortKey.Name;
        }

        private void SortFiles(List<BuildingInfo> list)
        {
            var active = GetActiveSort(out bool descending);
            Comparison<BuildingInfo> comparison = active switch
            {
                BuildingSortKey.Name => (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase),
                BuildingSortKey.Date => (a, b) => a.Date.CompareTo(b.Date),
                BuildingSortKey.Size => (a, b) =>
                    (a.Commands?.Count ?? 0).CompareTo(b.Commands?.Count ?? 0),
                _ => (a, b) => 0,
            };

            list.Sort((a, b) => descending ? comparison(b, a) : comparison(a, b));
        }

        private SortState GetSortState(BuildingSortKey key) =>
            sortStates.TryGetValue(key, out var state)
                ? state
                : (key == BuildingSortKey.Name ? SortState.Ascending : SortState.Enabled);

        public void SwitchSort(UIBuildingProperty source)
        {
            var next = UIBuildingProperty.NextState(source.State, source.CanDisable);
            bool active = next == SortState.Ascending || next == SortState.Descending;

            if (active)
            {
                // 只允许一个维度处于排序状态，其它维度回到“可用但不排序”
                foreach (var key in sortStates.Keys.ToList())
                    sortStates[key] = SortState.Enabled;

                for (int i = 0; i < sortProperties.Length; i++)
                {
                    var prop = sortProperties[i];
                    if (prop == source)
                        continue;
                    if (prop.State == SortState.Ascending || prop.State == SortState.Descending)
                        prop.SetState(SortState.Enabled);
                }
            }

            source.SetState(next);
            sortStates[source.Key] = next;

            // Enabled / Disabled 都回到名称升序
            if (!active)
            {
                if (source.Key == BuildingSortKey.Name)
                {
                    source.SetState(SortState.Ascending);
                    sortStates[BuildingSortKey.Name] = SortState.Ascending;
                }
                else
                {
                    for (int i = 0; i < sortProperties.Length; i++)
                    {
                        var prop = sortProperties[i];
                        if (prop.Key != BuildingSortKey.Name)
                            continue;
                        prop.SetState(SortState.Ascending);
                        sortStates[BuildingSortKey.Name] = SortState.Ascending;
                        break;
                    }
                }
            }

            RenderSaves();
        }

        // 滚动位置变了就重绑可见窗口（UIScrollWindow 直接把内容 localPosition 挪走）
        private void PollScroll()
        {
            if (rowsDirty || Scroll == null || Scroll.scrollingContent == null)
                return;
            float scroll = Scroll.scrollingContent.localPosition.y;
            if (Math.Abs(scroll - boundScroll) > 0.001f)
                BindRows(scroll, false);
        }

        private void BindRows(float scroll, bool force)
        {
            if (!force && rowsDirty)
                return;
            rowsDirty = false;
            if (!force && Math.Abs(scroll - boundScroll) <= 0.001f)
                return;
            // 正在输入时不要在光标下面换数据
            if (!force && IsEditing())
                return;

            CacheRowHeights();
            int count = rows.Count;
            float gap = Layout != null ? 0.0625f * Layout.gapBetweenItems : 0f;
            float padStart = Layout != null ? 0.0625f * Layout.paddingStart : 0f;
            float padEnd = Layout != null ? 0.0625f * Layout.paddingEnd : 0f;
            float viewHeight = Scroll != null ? Scroll.windowHeight : 10f;

            // force = 打开列表/搜索/增删后重建：内容高度可能变了，把旧滚动位置夹回有效范围，
            // 否则删除一批条目后可能停在空白处。
            if (force && count > 0)
            {
                float total = padStart + padEnd - gap;
                for (int i = 0; i < count; i++)
                    total += RowHeight(rows[i]) + gap;
                float maxScroll = Math.Max(0f, total - Math.Max(0.001f, viewHeight));
                if (scroll > maxScroll)
                {
                    scroll = maxScroll;
                    if (Scroll != null && Scroll.scrollingContent != null)
                    {
                        var local = Scroll.scrollingContent.localPosition;
                        local.y = scroll;
                        Scroll.scrollingContent.localPosition = local;
                    }
                }
            }
            boundScroll = scroll;
            var top = EnsureSpacer(ref topSpacer, "ListTopSpacer");
            var bottom = EnsureSpacer(ref bottomSpacer, "ListBottomSpacer");

            if (count == 0)
            {
                HideRows();
                top.gameObject.SetActive(false);
                bottom.gameObject.SetActive(false);
                Layout?.RenderUIComponent(true);
                RepinDetailMark();
                return;
            }

            // scrollingContent.localPosition.y 是正值：0 = 顶部，越大表示已经滚过的距离。
            // rowTop 也是"距内容顶部"的正向距离，两者同一坐标系，直接相加即可。
            float viewTop = scroll;
            float viewBottom = viewTop + Math.Max(0.001f, viewHeight);
            // 前后各留一行缓冲，避免滚动时边缘闪空
            float buffer = Math.Max(entryHeight, folderHeight);
            float rangeTop = viewTop - buffer;
            float rangeBottom = viewBottom + buffer;

            // 一次扫描：切出可见行 + 上下被跳过的行高
            float rowTop = padStart;
            int first = -1, last = -1;
            int prevCount = 0, nextCount = 0;
            float prevHeight = 0f, nextHeight = 0f;
            for (int i = 0; i < count; i++)
            {
                float h = RowHeight(rows[i]);
                if (rowTop + h < rangeTop)
                {
                    prevCount++;
                    prevHeight += h;
                }
                else if (rowTop > rangeBottom)
                {
                    nextCount++;
                    nextHeight += h;
                }
                else
                {
                    if (first < 0)
                        first = i;
                    last = i;
                }
                rowTop += h + gap;
            }
            if (first < 0)
            {
                // 极端情况（窗口完全不与列表相交）：退化到最靠近窗口的一行
                first = last = viewTop > 0f ? count - 1 : 0;
                prevCount = first;
                nextCount = count - 1 - last;
                prevHeight = 0f;
                nextHeight = 0f;
                for (int i = 0; i < first; i++)
                    prevHeight += RowHeight(rows[i]);
                for (int i = last + 1; i < count; i++)
                    nextHeight += RowHeight(rows[i]);
            }

            bool topActive = prevCount > 0;
            bool bottomActive = nextCount > 0;
            top.Height = topActive ? prevHeight + Math.Max(0, prevCount - 1) * gap : 0f;
            bottom.Height = bottomActive ? nextHeight + Math.Max(0, nextCount - 1) * gap : 0f;

            // 绑定可见行：按顺序摆放，多余控件回收
            int entryCursor = 0, folderCursor = 0, sibling = 0;
            top.gameObject.SetActive(topActive);
            if (topActive)
                top.transform.SetSiblingIndex(sibling++);
            for (int i = first; i <= last; i++)
            {
                var row = rows[i];
                if (row.Folder)
                {
                    var widget = GetFolder(folderCursor++);
                    widget.gameObject.SetActive(true);
                    widget.Bind(row.FolderName, GetFolderEntryCount(row.FolderName));
                    widget.transform.SetSiblingIndex(sibling++);
                }
                else
                {
                    var widget = GetEntry(entryCursor++);
                    widget.gameObject.SetActive(true);
                    widget.Bind(row.Info);
                    widget.SetPropertyVisible(BuildingSortKey.Date, GetSortState(BuildingSortKey.Date) != SortState.Disabled);
                    widget.SetPropertyVisible(BuildingSortKey.Size, GetSortState(BuildingSortKey.Size) != SortState.Disabled);
                    widget.transform.SetSiblingIndex(sibling++);
                }
            }
            for (int i = entryCursor; i < infos.Count; i++)
            {
                if (infos[i].gameObject.activeSelf)
                    infos[i].gameObject.SetActive(false);
            }
            for (int i = folderCursor; i < folders.Count; i++)
            {
                if (folders[i].gameObject.activeSelf)
                    folders[i].gameObject.SetActive(false);
            }
            bottom.gameObject.SetActive(bottomActive);
            if (bottomActive)
                bottom.transform.SetSiblingIndex(sibling);

            Layout?.RenderUIComponent(true);
            RepinDetailMark();
        }

        private void HideRows()
        {
            for (int i = 0; i < infos.Count; i++)
            {
                if (infos[i].gameObject.activeSelf)
                    infos[i].gameObject.SetActive(false);
            }
            for (int i = 0; i < folders.Count; i++)
            {
                if (folders[i].gameObject.activeSelf)
                    folders[i].gameObject.SetActive(false);
            }
        }

        private UIBuildingInfo GetEntry(int index)
        {
            if (index >= infos.Count)
            {
                var clone = Instantiate(InfoTemplate, Container);
                clone.gameObject.SetActive(true);
                infos.Add(clone);
            }
            return infos[index];
        }

        private UIFolder GetFolder(int index)
        {
            if (index >= folders.Count)
            {
                var clone = Instantiate(FolderTemplate, Container);
                clone.gameObject.SetActive(true);
                folders.Add(clone);
            }
            return folders[index];
        }

        private ListSpacer EnsureSpacer(ref ListSpacer spacer, string name)
        {
            if (spacer == null)
            {
                var go = new GameObject(name, typeof(RectTransform));
                go.transform.SetParent(Container, false);
                spacer = go.AddComponent<ListSpacer>();
            }
            else if (spacer.transform.parent != Container)
            {
                spacer.transform.SetParent(Container, false);
            }
            return spacer;
        }

        private void CacheRowHeights()
        {
            if (rowHeightsCached)
                return;
            entryHeight = MeasureRow(InfoTemplate);
            folderHeight = MeasureRow(FolderTemplate);
            rowHeightsCached = true;
        }

        // 模板平时是关着的：临时打开渲染一次量高度（只做一次）
        private float MeasureRow(MonoBehaviour template)
        {
            if (template == null)
                return 1f;
            var go = template.gameObject;
            bool wasActive = go.activeSelf;
            if (!wasActive)
                go.SetActive(true);
            var component = go.GetComponent<UIComponentMonoBehaviour>();
            float height = 1f;
            if (component != null)
            {
                component.RenderUIComponent(true);
                float measured = component.GetUIComponentRenderHeight();
                if (measured > 0.001f)
                    height = measured;
            }
            if (!wasActive)
                go.SetActive(false);
            return height;
        }

        private float RowHeight(in Row row) => row.Folder ? folderHeight : entryHeight;

        private bool IsEditing()
        {
            // 只拦“行内名字输入”：搜索/描述框不属于行控件，滚动时重绑不会影响它们
            for (int i = 0; i < infos.Count; i++)
            {
                var widget = infos[i];
                if (widget != null && widget.gameObject.activeSelf && widget.Name != null && widget.Name.inputIsActive)
                    return true;
            }
            for (int i = 0; i < folders.Count; i++)
            {
                var widget = folders[i];
                if (widget != null && widget.gameObject.activeSelf && widget.Input != null && widget.Input.inputIsActive)
                    return true;
            }
            return false;
        }

        // 多选标记：DetailMark 作为模板，按选中项数量复制并移动到对应行
        private void RepinDetailMark()
        {
            if (DetailMark == null)
                return;

            int used = 0;
            foreach (var folder in selectedFolders)
            {
                for (int i = 0; i < folders.Count; i++)
                {
                    var widget = folders[i];
                    if (widget == null || !widget.gameObject.activeSelf)
                        continue;
                    if (!string.Equals(widget.Header, folder, StringComparison.OrdinalIgnoreCase))
                        continue;
                    PlaceSelectionMark(used++, widget.transform);
                    break;
                }
            }
            foreach (var info in selectedInfos)
            {
                for (int i = 0; i < infos.Count; i++)
                {
                    var widget = infos[i];
                    if (widget == null || !widget.gameObject.activeSelf || !ReferenceEquals(widget.Info, info))
                        continue;
                    PlaceSelectionMark(used++, widget.transform);
                    break;
                }
            }

            if (used == 0 && DetailMark.activeSelf)
                DetailMark.SetActive(false);
            // 克隆索引 0 对应第 2 个选中项，所以从 used - 1 开始回收
            int hideFrom = used == 0 ? 0 : used - 1;
            for (int i = hideFrom; i < selectionMarkClones.Count; i++)
            {
                if (selectionMarkClones[i].activeSelf)
                    selectionMarkClones[i].SetActive(false);
            }
        }

        private void PlaceSelectionMark(int index, Transform target)
        {
            GameObject mark;
            if (index == 0)
            {
                mark = DetailMark;
            }
            else
            {
                int cloneIndex = index - 1;
                while (selectionMarkClones.Count <= cloneIndex)
                {
                    var clone = Instantiate(DetailMark, DetailMark.transform.parent);
                    clone.name = $"DetailMark_{selectionMarkClones.Count + 1}";
                    clone.SetActive(false);
                    selectionMarkClones.Add(clone);
                }
                mark = selectionMarkClones[cloneIndex];
            }

            mark.transform.position = target.position;
            if (!mark.activeSelf)
                mark.SetActive(true);
        }
        #endregion

        #region ========== 清理备份 ==========
        private const string CLEANUP_DIR = ".cleanup";

        // 备份文件（.pugbackup）被 ConfigFilesystem 过滤掉了，无法枚举或单独删除。
        // 做法：把文件夹里可见的文件暂存到临时目录，删掉整个文件夹（连带备份），再放回去。
        public void CleanBackups()
        {
            if (IsEditing())
                return;

            var sys = API.ConfigFilesystem;
            var rootPrefix = SAVE_HEADER + "/";
            var stagingRoot = SAVE_HEADER + "/" + CLEANUP_DIR + "/" + DateTime.UtcNow.Ticks;

            var groups = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in sys.GetAllFiles())
            {
                var normalized = file.Replace('\\', '/');
                if (!normalized.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                    continue;
                var relative = normalized[rootPrefix.Length..];
                int slash = relative.IndexOf('/');
                if (slash <= 0)
                    continue;
                var top = relative[..slash];
                if (IsHiddenRelativePath(relative))
                    continue;
                if (!groups.TryGetValue(top, out var list))
                    groups[top] = list = new List<string>();
                list.Add(normalized);
            }

            int cleaned = 0;
            bool failed = false;
            foreach (var pair in groups)
            {
                if (CleanFolderBackups(sys, pair.Key, pair.Value, stagingRoot))
                    cleaned++;
                else
                    failed = true;
            }

            if (!failed)
            {
                try
                {
                    if (sys.DirectoryExists(stagingRoot))
                        sys.DeleteDirectory(stagingRoot);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"删除备份清理临时目录失败: {ex.Message}");
                }
                if (cleaned > 0)
                    BuildingBlueprint.ShowTip("BuildingBlueprint/CleanBackupsDone");
            }
            else
            {
                Debug.LogWarning($"清理备份未完全成功，暂存文件保留在 {stagingRoot}");
            }

            Refresh();
        }

        private bool CleanFolderBackups(IConfigFilesystem sys, string top, List<string> files, string stagingRoot)
        {
            var topPath = SAVE_HEADER + "/" + top;
            var staging = stagingRoot + "/" + top;
            try
            {
                foreach (var file in files)
                {
                    var relative = file[(topPath.Length + 1)..];
                    var target = staging + "/" + relative;
                    var dir = GetDirectoryPart(target);
                    if (!string.IsNullOrEmpty(dir))
                        EnsureDirectoryExists(dir);
                    sys.Write(target, sys.Read(file));
                }

                sys.DeleteDirectory(topPath);
                sys.CopyDirectory(staging, topPath);
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogError($"清理备份失败 ({top}): {ex}");
                try
                {
                    if (sys.DirectoryExists(staging))
                    {
                        if (!sys.DirectoryExists(topPath))
                            sys.CreateDirectory(topPath);
                        sys.CopyDirectory(staging, topPath);
                    }
                }
                catch (Exception restoreEx)
                {
                    Debug.LogError($"恢复 {top} 失败: {restoreEx}");
                }
                return false;
            }
        }

        // 以 '.' 开头的路径段是内部临时/标记文件，不参与扫描
        private static bool IsHiddenRelativePath(string relative)
        {
            if (string.IsNullOrEmpty(relative))
                return false;
            int start = 0;
            while (start < relative.Length)
            {
                if (relative[start] == '.')
                    return true;
                int slash = relative.IndexOf('/', start);
                if (slash < 0)
                    return false;
                start = slash + 1;
            }
            return false;
        }
        #endregion

        #region ========== 导入反馈 ==========
        private IEnumerator ReportImport(bool success)
        {
            ImportTip.color = success ? Color.green : Color.red;
            var go = ImportTip.gameObject;

            for (int i = 0; i < 3; i++)
            {
                go.SetActive(true);
                yield return waitForSeconds0_1;
                go.SetActive(false);
                yield return waitForSeconds0_1;
            }
        }
        #endregion
    }
}

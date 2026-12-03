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
        public GameObject CutMark;
        public GameObject CopyMark;
        public GameObject DetailMark;
        public GameObject DeleteMark;
        public UIFolder FolderTemplate;
        public UIBuildingInfo InfoTemplate;
        public UIBuildingMiniMap Preview;
        public PugText PathText;
        #endregion

        #region ========== 数据 ==========
        public BuildingInfo Current { get; private set; }
        public bool IsFavoritesView => isFavoritesView;
        private readonly Dictionary<string, List<BuildingInfo>> saves = new();
        // IMod.Init 里预读的蓝图，SaveHandler.Awake 直接接管，避免打开存档页时卡顿
        private static Dictionary<string, List<BuildingInfo>> preloadedSaves;
        private readonly List<UIFolder> folders = new();
        private readonly List<UIBuildingInfo> infos = new();
        private BuildingInfo cut;
        private BuildingInfo copied;
        private string cutFolder;
        private string copiedFolder;
        private string searchKey = string.Empty;
        private bool isSearching;
        private bool isDeleting;
        private bool isFavoritesView;
        private string currentFolder = string.Empty;
        // 路径文本自身配置的最大宽度；实际渲染时临时设为 0，避免换行
        private float pathMaxWidth;
        private string selectedFolder;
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
            return slash > 0 ? path.Substring(0, slash) : string.Empty;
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
            return slash > 0 ? folder.Substring(0, slash) : string.Empty;
        }

        private static string GetFolderName(string folder)
        {
            if (string.IsNullOrEmpty(folder))
                return string.Empty;
            int slash = folder.LastIndexOf('/');
            return slash >= 0 ? folder.Substring(slash + 1) : folder;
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
            CutMark.SetActive(false);
            if (CopyMark != null)
                CopyMark.SetActive(false);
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
            // 路径只显示一行：长路径用省略号，不换行压到下面
            if (PathText != null)
            {
                pathMaxWidth = PathText.maxWidth;
                PathText.maxWidth = 0f;
            }

            sortProperties = GetComponentsInChildren<UIBuildingProperty>(true);
            for (int i = 0; i < sortProperties.Length; i++)
            {
                SortState state = sortProperties[i].Key == BuildingSortKey.Name
                    ? SortState.Ascending
                    : SortState.Enabled;
                sortProperties[i].SetState(state);
                sortStates[sortProperties[i].Key] = state;
            }

            LoadAllData();

            base.Awake();
            RenderSaves();
            UpdatePath();
        }

        private void OnDisable()
        {
            // 面板关闭时退出收藏视图，重新打开回到普通列表
            isFavoritesView = false;
        }

        private void Update()
        {
            if (CutMark != null)
                CutMark.SetActive(cut != null || !string.IsNullOrEmpty(cutFolder));
            if (CopyMark != null)
                CopyMark.SetActive(copied != null || !string.IsNullOrEmpty(copiedFolder));
            PollScroll();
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

                var relative = normalized.Substring(prefix.Length);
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

                var top = relative.Substring(0, slash);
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

                var relative = normalized.Substring(newPrefix.Length);
                int slash = relative.IndexOf('/');
                if (slash <= 0)
                    continue;

                var top = relative.Substring(0, slash);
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

                var relative = normalized.Substring(rootPrefix.Length);
                if (IsHiddenRelativePath(relative))
                    continue;
                int slash = relative.LastIndexOf('/');
                var folder = slash >= 0 ? relative.Substring(0, slash) : string.Empty;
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
            var name = slash >= 0 ? normalized.Substring(slash + 1) : normalized;
            if (name.EndsWith(SAVE_EXTENSION, StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.Length - SAVE_EXTENSION.Length);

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
                var folder = normalized.Substring(rootPrefix.Length, slash - rootPrefix.Length);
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
            EnsureFolder(slash > 0 ? folder.Substring(0, slash) : string.Empty);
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
            selectedFolder = null;
            RenderSaves();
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

        public void DeleteFolder(UIFolder go)
        {
            if (!isDeleting)
                return;
            RemoveFolder(go.Header);
        }

        // 左键直接删除当前选中的条目/文件夹，不受删除模式限制
        public void DeleteSelected()
        {
            if (Current != null)
            {
                RemoveBuilding(Current);
                return;
            }
            if (selectedFolder != null)
                RemoveFolder(selectedFolder);
        }

        private void RemoveFolder(string folder)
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

            if (cut != null && (cut.Header == folder || cut.Header.StartsWith(prefix)))
                cut = null;
            if (!string.IsNullOrEmpty(cutFolder) && (cutFolder == folder || cutFolder.StartsWith(prefix)))
                cutFolder = null;
            if (!string.IsNullOrEmpty(copiedFolder) && (copiedFolder == folder || copiedFolder.StartsWith(prefix)))
                copiedFolder = null;

            API.ConfigFilesystem.DeleteDirectory(GetFolderPath(folder));
            if (currentFolder == folder || currentFolder.StartsWith(prefix))
                currentFolder = GetParentPath(folder);
            if (selectedFolder != null && (selectedFolder == folder || selectedFolder.StartsWith(prefix)))
                selectedFolder = null;
            RenderSaves();
            UpdatePath();
        }

        public void DeleteBuilding(UIBuildingInfo go)
        {
            if (!isDeleting)
                return;
            RemoveBuilding(go.Info);
        }

        private void RemoveBuilding(BuildingInfo info)
        {
            if (info == null)
                return;
            var folder = info.Header;
            if (saves.TryGetValue(folder, out var list))
                list.Remove(info);
            EnsureFolderMarker(folder);
            BuildingPlaceClient.Forget(info);
            DeleteBuildingFile(info);

            // 如果删除的是 cut，清空 cut
            if (cut == info)
                cut = null;
            RenderSaves();
        }

        // 左键：只记录当前条目的引用，粘贴时再深拷贝一份
        public void Copy()
        {
            if (Current != null)
            {
                cut = null;
                cutFolder = null;
                copiedFolder = null;
                copied = Current;
                return;
            }
            if (selectedFolder != null)
            {
                cut = null;
                cutFolder = null;
                copied = null;
                copiedFolder = selectedFolder;
            }
        }

        // 右键：把当前条目序列化到系统剪切板，便于分享/导入
        public void CopyToClipboard()
        {
            if (Current == null)
                return;
            GUIUtility.systemCopyBuffer = JsonConvert.SerializeObject(Current, Formatting.Indented, jsonSettings);
        }

        public void Cut()
        {
            if (Current != null)
            {
                if (cut == Current)
                {
                    cut = null;
                    return;
                }

                cutFolder = null;
                copied = null;
                copiedFolder = null;
                cut = Current;
                return;
            }

            if (selectedFolder != null)
            {
                if (cutFolder == selectedFolder)
                {
                    cutFolder = null;
                    return;
                }

                cut = null;
                copied = null;
                copiedFolder = null;
                cutFolder = selectedFolder;
            }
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

        public void SwitchDelete()
        {
            isDeleting = !isDeleting;
            DeleteMark.SetActive(isDeleting);
        }

        // 左键：收藏/取消收藏当前蓝图（文件夹无效）
        public void ToggleFavorite()
        {
            if (Current == null)
                return;

            Current.Favorite = !Current.Favorite;
            SaveBuildingInfo(Current);

            for (int i = 0; i < infos.Count; i++)
            {
                var widget = infos[i];
                if (widget != null && widget.gameObject.activeSelf && ReferenceEquals(widget.Info, Current))
                    widget.SetFavorite(Current.Favorite);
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
                return;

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
                    var suffix = key.Length == oldPath.Length ? string.Empty : key.Substring(oldPath.Length);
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
                    currentFolder = newPath + currentFolder.Substring(oldPath.Length);
                if (selectedFolder != null && (selectedFolder == oldPath || selectedFolder.StartsWith(oldPrefix)))
                    selectedFolder = newPath + selectedFolder.Substring(oldPath.Length);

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
        // 粘贴：统一粘贴到当前所在文件夹
        public void Paste()
        {
            if (isFavoritesView)
                return;

            if (cut != null)
            {
                PasteCut();
                return;
            }
            if (!string.IsNullOrEmpty(cutFolder))
            {
                PasteFolder(cutFolder, true);
                return;
            }
            if (copied != null)
            {
                PasteCopied();
                return;
            }
            if (!string.IsNullOrEmpty(copiedFolder))
                PasteFolder(copiedFolder, false);
        }

        private void PasteCut()
        {
            var targetFolder = currentFolder;
            var oldFolder = cut.Header;

            if (oldFolder != targetFolder)
            {
                if (saves.TryGetValue(oldFolder, out var oldList))
                    oldList.Remove(cut);
                DeleteBuildingFile(cut);
                cut.Header = targetFolder;
                saves[targetFolder].Add(cut);
            }

            SaveBuildingInfo(cut);
            cut = null;
            RenderSaves();
        }

        // 复制/剪切文件夹：只复制可见文件（备份不跟着复制），移动时复制完再删源目录
        private void PasteFolder(string source, bool move)
        {
            if (string.IsNullOrEmpty(source))
                return;

            var parent = currentFolder;
            if (parent == source || parent.StartsWith(source + "/", StringComparison.Ordinal))
                return;
            if (!saves.ContainsKey(source) && !API.ConfigFilesystem.DirectoryExists(GetFolderPath(source)))
                return;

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
                return;
            }

            if (move)
                cutFolder = null;
            LoadAllData();
            RenderSaves();
            UpdatePath();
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

                var relative = normalized.Substring(sourcePrefix.Length);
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
        private void PasteCopied()
        {
            var targetFolder = currentFolder;
            if (!saves.TryGetValue(targetFolder, out var list))
                return;

            var info = CloneInfo(copied);
            if (info == null)
                return;

            var baseName = DateTime.Now.ToString("yy-MM-dd HH_mm_ss");
            var name = baseName;
            int i = 0;
            while (list.Any(x => x.Name == name))
                name = $"{baseName}({++i})";

            info.Name = name;
            info.Header = targetFolder;
            info.Date = DateTime.Now;

            list.Add(info);
            SaveBuildingInfo(info);
            RenderSaves();
        }

        public void ClearCut()
        {
            cut = null;
            copied = null;
            cutFolder = null;
            copiedFolder = null;
        }
        #endregion

        #region ========== UI 交互 ==========
        public void SelectEntry(UIBuildingInfo go)
        {
            if (go == null || go.Info == null)
                return;
            if (isDeleting)
            {
                DeleteBuilding(go);
                return;
            }
            selectedFolder = null;
            Current = go.Info;
            Detail.SetActive(true);
            if (descCollider != null)
                descCollider.enabled = true;
            if (Preview != null)
                Preview.gameObject.SetActive(true);
            Desc.SetInputText(Current.Description ?? string.Empty);
            Preview?.Refresh(Current);
            RefreshSelection();
        }

        public void SelectFolder(UIFolder go)
        {
            if (go == null)
                return;
            if (isDeleting)
            {
                DeleteFolder(go);
                return;
            }
            if (selectedFolder == go.Header)
            {
                EnterFolder(go.Header);
                return;
            }

            selectedFolder = go.Header;
            Current = null;
            CloseDetail();
            RefreshSelection();
        }

        public void EnterFolder(string folder)
        {
            isFavoritesView = false;
            currentFolder = folder ?? string.Empty;
            selectedFolder = null;
            Current = null;
            CloseDetail();
            Scroll?.ResetScroll();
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
            BlueprintUI.Ins?.ShowInfoContainer();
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
            if (PathText == null)
                return;
            if (isFavoritesView)
            {
                var favorites = LocalizationManager.GetTranslation("BuildingBlueprint/Favorites");
                if (string.IsNullOrEmpty(favorites))
                    favorites = "Favorites";
                PathText.Render(FitSavePath(new[] { favorites }), false, true);
                return;
            }
            var folders = string.IsNullOrEmpty(currentFolder)
                ? System.Array.Empty<string>()
                : currentFolder.Split('/');
            PathText.Render(FitSavePath(folders), false, true);
        }

        // 存档路径固定从 BuildingSaves 开始；只有实际宽度超过 PathText 自身 maxWidth 才省略
        private string FitSavePath(string[] folders)
        {
            string full = folders.Length == 0
                ? SAVE_ROOT_NAME
                : SAVE_ROOT_NAME + PATH_SEPARATOR + string.Join(PATH_SEPARATOR, folders);

            if (pathMaxWidth <= 0f || FitsPath(full))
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
                var candidate = "..." + full.Substring(full.Length - len);
                if (FitsPath(candidate))
                    return candidate;
            }
            return "...";
        }

        private bool FitsPath(string path)
        {
            PathText.Render(path, false, true);
            return PathText.dimensions.width <= pathMaxWidth;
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
            // 关闭详情，但保持 cut 状态
            if (!keepDetail)
                CloseDetail();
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
            foreach (var folder in subfolders)
            {
                if (searching && !GetFolderName(folder).Contains(searchKey, StringComparison.OrdinalIgnoreCase))
                    continue;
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
                    if (MatchesSearch(x))
                        filtered.Add(x);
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
                info.Header = currentFolder;
                rows.Add(new Row { Info = info });
            }
        }

        private bool MatchesSearch(BuildingInfo info)
        {
            if (string.IsNullOrEmpty(searchKey))
                return true;
            return (info.Name?.Contains(searchKey, StringComparison.OrdinalIgnoreCase) ?? false)
                || (info.Description?.Contains(searchKey, StringComparison.OrdinalIgnoreCase) ?? false)
                || MatchesMaterial(info, searchKey);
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
                var rest = key.Substring(prefix.Length);
                if (rest.Length == 0 || rest.Contains('/'))
                    return;
                if (seen.Add(key))
                    result.Add(key);
            }

            foreach (var key in saves.Keys)
                Add(key);

            var active = GetActiveSort(out bool descending);
            if (active == BuildingSortKey.Size)
            {
                result.Sort((a, b) =>
                {
                    int cmp = GetFolderEntryCount(a).CompareTo(GetFolderEntryCount(b));
                    return descending ? -cmp : cmp;
                });
            }
            else
            {
                // Date 排序时文件夹忽略日期，固定按名称升序；Name 排序时跟随升降序
                bool desc = active == BuildingSortKey.Name && descending;
                result.Sort((a, b) => desc
                    ? string.Compare(GetFolderName(b), GetFolderName(a), StringComparison.OrdinalIgnoreCase)
                    : string.Compare(GetFolderName(a), GetFolderName(b), StringComparison.OrdinalIgnoreCase));
            }

            return result;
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

            RenderSaves(true);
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

        // 共享的选中标记：文件夹选中或蓝图详情选中时移动到对应行
        private void RepinDetailMark()
        {
            if (DetailMark == null)
                return;

            Transform target = null;
            if (Current != null)
            {
                for (int i = 0; i < infos.Count; i++)
                {
                    var widget = infos[i];
                    if (widget == null || !widget.gameObject.activeSelf || !ReferenceEquals(widget.Info, Current))
                        continue;
                    target = widget.transform;
                    break;
                }
            }
            else if (selectedFolder != null)
            {
                for (int i = 0; i < folders.Count; i++)
                {
                    var widget = folders[i];
                    if (widget == null || !widget.gameObject.activeSelf || widget.Header != selectedFolder)
                        continue;
                    target = widget.transform;
                    break;
                }
            }

            if (target == null)
            {
                if (DetailMark.activeSelf)
                    DetailMark.SetActive(false);
                return;
            }

            DetailMark.transform.position = target.position;
            if (!DetailMark.activeSelf)
                DetailMark.SetActive(true);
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
                var relative = normalized.Substring(rootPrefix.Length);
                int slash = relative.IndexOf('/');
                if (slash <= 0)
                    continue;
                var top = relative.Substring(0, slash);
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
                    var relative = file.Substring(topPath.Length + 1);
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
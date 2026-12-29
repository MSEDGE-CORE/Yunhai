using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.AccessCache;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media.Imaging;

namespace YunhaiUWP
{
    /// <summary>
    /// 云文件：prepareUploadFile / uploadFile / getFileInfo / downloadFile 的客户端封装，
    /// 以及文件消息的 JSON 解析、大小格式化与 Assets/FileIcons 图标映射。
    /// </summary>
    public static class CloudFileService
    {
        private static readonly JsonSerializerOptions CamelCase = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        private static readonly JsonSerializerOptions CaseInsensitive = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

        private static string GetServerUrl()
        {
            var local = ApplicationData.Current.LocalSettings;
            var server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : "https://127.0.0.1:6101";
            if (string.IsNullOrWhiteSpace(server)) server = "https://127.0.0.1:6101";
            if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return null;
            return server;
        }

        private static (string UserId, string Password) GetCredentials()
        {
            var app = Application.Current as App;
            var user = app?.CurrentUserInfo;
            if (user == null) return (string.Empty, string.Empty);

            string storedPwd = string.Empty;
            try
            {
                if (!string.IsNullOrEmpty(user.UserEmail))
                {
                    var vault = new Windows.Security.Credentials.PasswordVault();
                    try
                    {
                        var cred = vault.Retrieve("YunhaiUWP", user.UserEmail);
                        cred?.RetrievePassword();
                        storedPwd = cred?.Password ?? string.Empty;
                    }
                    catch { }
                }
            }
            catch { }
            if (string.IsNullOrEmpty(storedPwd)) storedPwd = user.UserPassword ?? string.Empty;
            return (user.UserId ?? string.Empty, storedPwd);
        }

        private static HttpClient CreateClient()
        {
            var handler = new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
            };
            // 大文件流式传输可能超过默认的 100 秒；由 UI 的取消/进度负责终止
            return new HttpClient(handler) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
        }

        private static StringContent MakeContent(object req) =>
            new StringContent(JsonSerializer.Serialize(req, CamelCase), Encoding.UTF8, "application/json");

        /// <summary>注册文件元数据（FileId 与 Base64 为空），返回服务端生成的 FileId。</summary>
        public static async Task<(bool Success, string FileId)> PrepareUploadAsync(string fileName, string fileType, long fileSize)
        {
            try
            {
                var server = GetServerUrl();
                var (userId, password) = GetCredentials();
                if (server == null || string.IsNullOrEmpty(userId)) return (false, string.Empty);

                using var http = CreateClient();
                var req = new
                {
                    UserId = userId,
                    Password = password,
                    File = new Class_CloudFile { FileName = fileName, FileType = fileType, FileSize = fileSize, FileBase64 = string.Empty, FileId = string.Empty }
                };
                using var content = MakeContent(req);
                var resp = await http.PostAsync(server.TrimEnd('/') + "/api/prepareUploadFile", content).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return (false, string.Empty);
                var text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                var result = JsonSerializer.Deserialize<Class_CloudFileResponse>(text, CaseInsensitive);
                return (result?.Success ?? false, result?.FileId ?? string.Empty);
            }
            catch { return (false, string.Empty); }
        }

        /// <summary>把文件流分块写入请求体并上报 0-100 进度（不生成整文件 byte[] / Base64）。</summary>
        private sealed class ProgressableStreamContent : HttpContent
        {
            private readonly Stream _source;
            private readonly long _length;
            private readonly IProgress<double>? _progress;

            public ProgressableStreamContent(Stream source, long length, IProgress<double>? progress)
            {
                _source = source;
                _length = length;
                _progress = progress;
                Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
            }

            protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context)
                => CopyAsync(stream, System.Threading.CancellationToken.None);

            protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context, System.Threading.CancellationToken cancellationToken)
                => CopyAsync(stream, cancellationToken);

            private async Task CopyAsync(Stream target, System.Threading.CancellationToken cancellationToken)
            {
                var buffer = new byte[81920];
                long sent = 0;
                int n;
                while ((n = await _source.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await target.WriteAsync(buffer, 0, n, cancellationToken).ConfigureAwait(false);
                    sent += n;
                    if (_length > 0) _progress?.Report(Math.Min(99.0, sent * 100.0 / _length));
                }
                _progress?.Report(100);
            }

            protected override bool TryComputeLength(out long length)
            {
                length = _length;
                return _length > 0; // 带 Content-Length，避免 chunked
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) _source.Dispose();
                base.Dispose(disposing);
            }
        }

        /// <summary>
        /// 进度节流：分块循环 80KB 一次 Report 会让 Progress&lt;T&gt; 每次都 Post 到 UI 线程，
        /// 高速传输时上万次/秒的回调足以卡死 UI。整数百分比变化且距上次≥100ms 才转发，
        /// 或≥500ms 强制转发一次（超大文件低速时进度也能动），完成值 100 恒定转发。
        /// </summary>
        private sealed class ThrottledProgress : IProgress<double>
        {
            private readonly IProgress<double> _inner;
            private readonly object _gate = new object();
            private int _lastPct = -1;
            private long _lastTicks;

            public ThrottledProgress(IProgress<double> inner) { _inner = inner; }

            public void Report(double value)
            {
                if (_inner == null) return;
                value = Math.Max(0, Math.Min(100, value));
                var pct = (int)value;
                var nowTicks = DateTime.UtcNow.Ticks;
                bool forward;
                lock (_gate)
                {
                    var elapsedMs = (_lastTicks == 0) ? long.MaxValue : (nowTicks - _lastTicks) / TimeSpan.TicksPerMillisecond;
                    forward = _lastPct < 0 || value >= 100.0
                              || (pct != _lastPct && elapsedMs >= 100)
                              || elapsedMs >= 500;
                    if (forward) { _lastPct = pct; _lastTicks = nowTicks; }
                }
                if (forward) _inner.Report(value);
            }
        }

        // ===== 传输取消：FileId -> CTS 注册表，供文件气泡菜单「取消」中止上传/下载 =====
        private static readonly Dictionary<string, CancellationTokenSource> _transfers = new Dictionary<string, CancellationTokenSource>(StringComparer.OrdinalIgnoreCase);
        private static readonly object TransfersLock = new object();

        private static void RegisterTransfer(string fileId, CancellationTokenSource cts)
        {
            lock (TransfersLock)
            {
                if (_transfers.TryGetValue(fileId, out var old))
                {
                    try { old.Dispose(); } catch { }
                }
                _transfers[fileId] = cts;
            }
        }

        private static void EndTransfer(string fileId, CancellationTokenSource cts)
        {
            lock (TransfersLock)
            {
                if (_transfers.TryGetValue(fileId, out var cur) && ReferenceEquals(cur, cts))
                    _transfers.Remove(fileId);
            }
            try { cts.Dispose(); } catch { }
        }

        /// <summary>取消该 FileId 正在进行中的传输（未在传输则无效果）。</summary>
        public static void CancelTransfer(string fileId)
        {
            if (string.IsNullOrEmpty(fileId)) return;
            CancellationTokenSource cts;
            lock (TransfersLock)
            {
                if (!_transfers.TryGetValue(fileId, out cts)) return;
            }
            try { cts.Cancel(); } catch { }
        }

        /// <summary>上传实体文件：请求体为裸文件字节流，凭据/FileId 放 header（Base64 UTF-8，兼容中文密码）。
        /// 取消时抛 OperationCanceledException，调用方可区分「取消」与「失败」。</summary>
        public static async Task<(bool Success, string FileId)> UploadAsync(StorageFile file, string fileId, IProgress<double>? progress = null, CancellationToken ct = default)
        {
            var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            RegisterTransfer(fileId, cts);
            try
            {
                var server = GetServerUrl();
                var (userId, password) = GetCredentials();
                if (server == null || string.IsNullOrEmpty(userId) || file == null || string.IsNullOrEmpty(fileId)) return (false, string.Empty);

                var winrtStream = await file.OpenReadAsync();
                var length = (long)winrtStream.Size;
                using var source = winrtStream.AsStreamForRead();
                using var content = new ProgressableStreamContent(source, length,
                    progress != null ? new ThrottledProgress(progress) : null);
                using var http = CreateClient();
                using var request = new HttpRequestMessage(HttpMethod.Post, server.TrimEnd('/') + "/api/uploadFile") { Content = content };
                request.Headers.Add("X-Yunhai-UserId", Convert.ToBase64String(Encoding.UTF8.GetBytes(userId)));
                request.Headers.Add("X-Yunhai-Password", Convert.ToBase64String(Encoding.UTF8.GetBytes(password)));
                request.Headers.Add("X-Yunhai-FileId", fileId);
                using var resp = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return (false, string.Empty);
                var text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                var result = JsonSerializer.Deserialize<Class_CloudFileResponse>(text, CaseInsensitive);
                return (result?.Success ?? false, result?.FileId ?? string.Empty);
            }
            catch (OperationCanceledException) { throw; }
            catch { return (false, string.Empty); }
            finally { EndTransfer(fileId, cts); }
        }

        /// <summary>获取文件元数据（不含文件内容）。</summary>
        public static async Task<Class_CloudFile> GetFileInfoAsync(string fileId)
        {
            try
            {
                var server = GetServerUrl();
                var (userId, password) = GetCredentials();
                if (server == null || string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(fileId)) return null;

                using var http = CreateClient();
                var req = new { UserId = userId, Password = password, FileId = fileId };
                using var content = MakeContent(req);
                var resp = await http.PostAsync(server.TrimEnd('/') + "/api/getFileInfo", content).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return null;
                var text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                var result = JsonSerializer.Deserialize<Class_CloudFileResponse>(text, CaseInsensitive);
                return result?.Success == true ? result.CloudFile : null;
            }
            catch { return null; }
        }

        /// <summary>响应头里的文件名/类型是 Base64(UTF-8)，避免中文 header 非法。</summary>
        private static string DecodeHeaderValue(string? raw)
        {
            if (string.IsNullOrEmpty(raw)) return string.Empty;
            try { return Encoding.UTF8.GetString(Convert.FromBase64String(raw)); }
            catch { return raw; }
        }

        private static string HeaderValue(HttpResponseMessage resp, string name)
            => resp.Headers.TryGetValues(name, out var values) ? string.Join(string.Empty, values) : string.Empty;

        /// <summary>
        /// 流式下载：把响应体分块写入 TemporaryFolder 的固定临时文件（同名覆盖，不会堆积），
        /// 返回临时 StorageFile 与元数据。全程不把文件内容读进内存。
        /// </summary>
        public static async Task<(bool Success, StorageFile? File, string FileName, string FileType, long FileSize)> DownloadToTempFileAsync(string fileId, IProgress<double>? progress, CancellationToken ct = default)
        {
            var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            RegisterTransfer(fileId, cts);
            StorageFile tempFile = null;
            try
            {
                var server = GetServerUrl();
                var (userId, password) = GetCredentials();
                if (server == null || string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(fileId))
                    return (false, null, string.Empty, string.Empty, 0);

                using var http = CreateClient();
                var req = new { UserId = userId, Password = password, FileId = fileId };
                using var content = MakeContent(req);
                using var request = new HttpRequestMessage(HttpMethod.Post, server.TrimEnd('/') + "/api/downloadFile") { Content = content };
                using var resp = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return (false, null, string.Empty, string.Empty, 0);

                var fileName = DecodeHeaderValue(HeaderValue(resp, "X-Yunhai-FileName"));
                var fileType = DecodeHeaderValue(HeaderValue(resp, "X-Yunhai-FileType"));
                long total = resp.Content.Headers.ContentLength ?? 0;
                if (total <= 0 && long.TryParse(HeaderValue(resp, "X-Yunhai-FileSize"), out var declared)) total = declared;

                var tempName = "Yunhai_" + fileId + ".tmp";
                tempFile = await ApplicationData.Current.TemporaryFolder.CreateFileAsync(tempName, CreationCollisionOption.ReplaceExisting);
                using (var winrtStream = await tempFile.OpenAsync(FileAccessMode.ReadWrite))
                using (var target = winrtStream.AsStreamForWrite())
                using (var source = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                {
                    var throttled = progress != null ? new ThrottledProgress(progress) : null;
                    var buffer = new byte[81920];
                    long readTotal = 0;
                    int n;
                    while ((n = await source.ReadAsync(buffer, 0, buffer.Length, cts.Token).ConfigureAwait(false)) > 0)
                    {
                        await target.WriteAsync(buffer, 0, n).ConfigureAwait(false);
                        readTotal += n;
                        if (total > 0) throttled?.Report(Math.Min(99.0, readTotal * 100.0 / total));
                    }
                    await target.FlushAsync().ConfigureAwait(false);
                    progress?.Report(100);
                }

                RegisterLocalFile(fileId, tempFile);
                return (true, tempFile, fileName, fileType, total);
            }
            catch (OperationCanceledException)
            {
                // 取消下载：清掉半截临时文件（固定名覆盖写，不删也不会堆积，删掉更干净）
                if (tempFile != null) { try { await tempFile.DeleteAsync(); } catch { } }
                return (false, null, string.Empty, string.Empty, 0);
            }
            catch { return (false, null, string.Empty, string.Empty, 0); }
            finally { EndTransfer(fileId, cts); }
        }

        // 内存本地文件缓存：只保存 StorageFile 引用（发送者刚选的文件 / 刚下载的图片），
        // 供图片气泡直接以文件流预览，取代原先常驻的整图 Base64 缓存。
        private static readonly Dictionary<string, StorageFile> _localFiles = new Dictionary<string, StorageFile>(StringComparer.OrdinalIgnoreCase);
        private static readonly object LocalFilesLock = new object();

        public static void RegisterLocalFile(string fileId, StorageFile file)
        {
            if (string.IsNullOrEmpty(fileId) || file == null) return;
            lock (LocalFilesLock) _localFiles[fileId] = file;
        }

        public static StorageFile GetLocalFile(string fileId)
        {
            if (string.IsNullOrEmpty(fileId)) return null;
            StorageFile file;
            lock (LocalFilesLock)
            {
                if (!_localFiles.TryGetValue(fileId, out file)) return null;
            }
            if (file == null) return null;
            if (IsLocalCacheFileMissing(file))
            {
                UnregisterLocalFile(fileId, file);
                return null;
            }
            return file;
        }

        public static void UnregisterLocalFile(string fileId, StorageFile expected = null)
        {
            if (string.IsNullOrEmpty(fileId)) return;
            lock (LocalFilesLock)
            {
                if (!_localFiles.TryGetValue(fileId, out var cur)) return;
                if (expected != null && !ReferenceEquals(cur, expected)) return;
                _localFiles.Remove(fileId);
            }
        }

        /// <summary>
        /// 仅校验应用本地目录（LocalFolder/{UserId}/Photos|Downloads）内的缓存文件是否真实存在；
        /// 发送者原始文件位于任意目录，File.Exists 可能受权限影响，不做存在性判定。
        /// </summary>
        private static bool IsLocalCacheFileMissing(StorageFile file)
        {
            if (file == null) return true;
            try
            {
                var path = file.Path;
                if (string.IsNullOrEmpty(path)) return false;
                var localRoot = ApplicationData.Current.LocalFolder?.Path;
                if (string.IsNullOrEmpty(localRoot)) return false;
                if (!path.StartsWith(localRoot, StringComparison.OrdinalIgnoreCase)) return false;
                return !File.Exists(path);
            }
            catch { return false; }
        }

        // ===== 本地文件索引：LocalFolder/{UserId}/LocalFileIndex.json + Photos / Downloads =====
        // FileId -> 本地文件条目。加载列表时同步查内存索引；索引指向的文件消失则自动清条目、回退重新下载。
        private const string IndexFileName = "LocalFileIndex.json";
        private const string DownloadedHistoryFileName = "DownloadedHistory.json";
        private const string DownloadFolderName = "Downloads";
        private const string PhotosFolderName = "Photos";
        private static readonly string[] ImageExtensions = { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".webp", ".tif", ".tiff", ".heic", ".ico" };
        private static readonly object IndexLock = new object();
        private static Dictionary<string, LocalFileIndexEntry> _index;
        private static string _indexUserId;

        // 「曾经下载成功」历史：与索引分开持久化，缓存文件被手动删除后仍然保留，
        // 用于图片气泡「重新下载」从首次下载后始终显示，以及识别“曾下载但文件已丢失”。
        private static readonly object DownloadedHistoryLock = new object();
        private static readonly SemaphoreSlim DownloadedHistorySaveGate = new SemaphoreSlim(1, 1);
        private static HashSet<string> _downloadedHistory = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static string _downloadedHistoryUserId = string.Empty;
        private static bool _downloadedHistoryLoaded;

        private static async Task EnsureDownloadedHistoryLoadedAsync()
        {
            var uid = GetCurrentUserId();
            lock (DownloadedHistoryLock)
            {
                if (_downloadedHistoryLoaded && string.Equals(_downloadedHistoryUserId, uid, StringComparison.Ordinal)) return;
            }
            var loaded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!string.IsNullOrEmpty(uid))
                {
                    var root = await ApplicationData.Current.LocalFolder.CreateFolderAsync(uid, CreationCollisionOption.OpenIfExists);
                    if (await root.TryGetItemAsync(DownloadedHistoryFileName) is StorageFile file)
                    {
                        var raw = await FileIO.ReadTextAsync(file);
                        var list = JsonSerializer.Deserialize<List<string>>(raw);
                        if (list != null)
                            foreach (var id in list)
                                if (!string.IsNullOrEmpty(id)) loaded.Add(id);
                    }
                }
            }
            catch { }
            lock (DownloadedHistoryLock)
            {
                if (!_downloadedHistoryLoaded || !string.Equals(_downloadedHistoryUserId, uid, StringComparison.Ordinal))
                {
                    _downloadedHistory = loaded;
                    _downloadedHistoryUserId = uid;
                    _downloadedHistoryLoaded = true;
                }
                else
                {
                    // 同一账号加载期间可能刚写入新记录，合并而不是覆盖
                    foreach (var id in loaded) _downloadedHistory.Add(id);
                }
            }
        }

        private static async Task SaveDownloadedHistoryAsync()
        {
            await DownloadedHistorySaveGate.WaitAsync();
            try
            {
                string uid;
                List<string> snapshot;
                lock (DownloadedHistoryLock)
                {
                    uid = _downloadedHistoryUserId;
                    if (!_downloadedHistoryLoaded || string.IsNullOrEmpty(uid)) return;
                    snapshot = new List<string>(_downloadedHistory);
                }
                var root = await ApplicationData.Current.LocalFolder.CreateFolderAsync(uid, CreationCollisionOption.OpenIfExists);
                var file = await root.CreateFileAsync(DownloadedHistoryFileName, CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(file, JsonSerializer.Serialize(snapshot));
            }
            catch { }
            finally { DownloadedHistorySaveGate.Release(); }
        }

        /// <summary>记录「该 FileId 曾成功下载」，缓存被手动删除后记录仍保留。</summary>
        public static void RememberDownloaded(string fileId)
        {
            if (string.IsNullOrEmpty(fileId)) return;
            bool loaded, added = false;
            lock (DownloadedHistoryLock)
            {
                loaded = _downloadedHistoryLoaded && string.Equals(_downloadedHistoryUserId, GetCurrentUserId(), StringComparison.Ordinal);
                if (loaded) added = _downloadedHistory.Add(fileId);
            }
            if (!loaded)
            {
                _ = RememberDownloadedAfterLoadAsync(fileId);
                return;
            }
            if (added) _ = SaveDownloadedHistoryAsync();
        }

        private static async Task RememberDownloadedAfterLoadAsync(string fileId)
        {
            await EnsureDownloadedHistoryLoadedAsync();
            bool added;
            lock (DownloadedHistoryLock)
            {
                _downloadedHistoryUserId = GetCurrentUserId();
                added = _downloadedHistory.Add(fileId);
            }
            if (added) await SaveDownloadedHistoryAsync();
        }

        public static bool HasEverDownloaded(string fileId)
        {
            if (string.IsNullOrEmpty(fileId)) return false;
            lock (DownloadedHistoryLock)
            {
                if (!_downloadedHistoryLoaded)
                {
                    _ = EnsureDownloadedHistoryLoadedAsync();
                    return _downloadedHistory.Contains(fileId);
                }
                return _downloadedHistory.Contains(fileId);
            }
        }

        public static async Task<bool> HasEverDownloadedAsync(string fileId)
        {
            if (string.IsNullOrEmpty(fileId)) return false;
            await EnsureDownloadedHistoryLoadedAsync();
            lock (DownloadedHistoryLock) return _downloadedHistory.Contains(fileId);
        }

        /// <summary>同步判断 FileId 当前是否存在可用的本地副本（内存引用 / 索引路径 / FAL token）。</summary>
        public static bool HasExistingLocalCopy(string fileId)
        {
            if (string.IsNullOrEmpty(fileId)) return false;
            if (GetLocalFile(fileId) != null) return true;
            Dictionary<string, LocalFileIndexEntry> index;
            lock (IndexLock) { index = _index; }
            if (index == null || !index.TryGetValue(fileId, out var entry) || entry == null) return false;
            if (!string.IsNullOrEmpty(entry.LocalPath) && File.Exists(entry.LocalPath)) return true;
            if (!string.IsNullOrEmpty(entry.FalToken)
                && StorageApplicationPermissions.FutureAccessList.ContainsItem(entry.FalToken)) return true;
            return false;
        }

        /// <summary>当前账号的本地文件索引是否已载入内存（用于区分“确实缺失”与“尚未加载索引”）。</summary>
        public static bool IsIndexLoaded
        {
            get { lock (IndexLock) return _index != null; }
        }

        /// <summary>索引条目：Source = "upload"（发送者原始文件） / "download"（Photos 或 Downloads 内的副本）。</summary>
        public sealed class LocalFileIndexEntry
        {
            public string FileName { get; set; }
            public string FileType { get; set; }
            public long FileSize { get; set; }
            public string LocalFileName { get; set; } // Photos / Downloads 内的实际文件名（重名时会带 (1)）
            public string LocalPath { get; set; }     // 完整本地路径，用于快速存在性检查与打开
            public string Source { get; set; }
            public long SavedUtc { get; set; }        // Unix 秒
            // 上传条目专用：原始文件/其父目录的 FutureAccessList token。
            // UWP 对任意目录无直接 IO 权限，File.Exists(path) 会假阴性，重启后靠 token 恢复访问。
            public string FalToken { get; set; }
            public string FolderToken { get; set; }
        }

        private static string GetCurrentUserId()
            => (Application.Current as App)?.CurrentUserInfo?.UserId ?? string.Empty;

        private static async Task<StorageFolder> GetUserRootFolderAsync()
        {
            var uid = GetCurrentUserId();
            if (string.IsNullOrEmpty(uid)) return null;
            return await ApplicationData.Current.LocalFolder.CreateFolderAsync(uid, CreationCollisionOption.OpenIfExists);
        }

        /// <summary>获取当前账号的文件 Downloads 目录（LocalFolder/{UserId}/Downloads），不存在则创建。</summary>
        public static async Task<StorageFolder> GetDownloadsFolderAsync()
        {
            var root = await GetUserRootFolderAsync();
            if (root == null) return null;
            return await root.CreateFolderAsync(DownloadFolderName, CreationCollisionOption.OpenIfExists);
        }

        /// <summary>获取当前账号的图片 Photos 目录（LocalFolder/{UserId}/Photos），不存在则创建。</summary>
        public static async Task<StorageFolder> GetPhotosFolderAsync()
        {
            var root = await GetUserRootFolderAsync();
            if (root == null) return null;
            return await root.CreateFolderAsync(PhotosFolderName, CreationCollisionOption.OpenIfExists);
        }

        /// <summary>按 MIME 或扩展名判定是否为图片，用于决定本地副本落位到 Photos 还是 Downloads。</summary>
        public static bool IsImageFile(string fileName, string fileType)
        {
            if (!string.IsNullOrWhiteSpace(fileType))
            {
                var t = fileType.Trim().ToLowerInvariant();
                if (t.StartsWith("image/")) return true;
            }
            var ext = GetExtension(fileName, string.Empty);
            if (string.IsNullOrEmpty(ext)) return false;
            if (ext[0] != '.') ext = "." + ext;
            foreach (var imageExt in ImageExtensions)
                if (string.Equals(imageExt, ext, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>确保当前用户的索引已载入内存（切换账号会自动换索引）。加载列表前调用。</summary>
        public static Task EnsureIndexLoadedAsync() => LoadIndexAsync();

        private static async Task<Dictionary<string, LocalFileIndexEntry>> LoadIndexAsync()
        {
            var uid = GetCurrentUserId();
            lock (IndexLock)
            {
                if (_index != null && _indexUserId == uid && !string.IsNullOrEmpty(uid)) return _index;
            }
            await EnsureDownloadedHistoryLoadedAsync();
            var map = new Dictionary<string, LocalFileIndexEntry>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!string.IsNullOrEmpty(uid))
                {
                    var root = await ApplicationData.Current.LocalFolder.CreateFolderAsync(uid, CreationCollisionOption.OpenIfExists);
                    var file = await root.TryGetItemAsync(IndexFileName) as StorageFile;
                    if (file != null)
                    {
                        var raw = await FileIO.ReadTextAsync(file);
                        var loaded = JsonSerializer.Deserialize<Dictionary<string, LocalFileIndexEntry>>(raw);
                        if (loaded != null)
                            foreach (var kv in loaded)
                                if (!string.IsNullOrEmpty(kv.Key) && kv.Value != null && !string.IsNullOrEmpty(kv.Value.LocalPath))
                                    map[kv.Key] = kv.Value;
                    }
                }
            }
            catch { }
            lock (IndexLock)
            {
                _index = map;
                _indexUserId = uid;
                return _index;
            }
        }

        private static async Task SaveIndexAsync()
        {
            Dictionary<string, LocalFileIndexEntry> snapshot;
            lock (IndexLock)
            {
                if (_index == null) return;
                snapshot = new Dictionary<string, LocalFileIndexEntry>(_index);
            }
            try
            {
                var root = await GetUserRootFolderAsync();
                if (root == null) return;
                var file = await root.CreateFileAsync(IndexFileName, CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(file, JsonSerializer.Serialize(snapshot));
            }
            catch { }
        }

        private static async Task AddIndexEntryAsync(string fileId, LocalFileIndexEntry entry)
        {
            if (string.IsNullOrEmpty(fileId) || entry == null) return;
            await LoadIndexAsync();
            lock (IndexLock) { _index[fileId] = entry; }
            await SaveIndexAsync();
        }

        private static async Task RemoveIndexEntryAsync(string fileId)
        {
            await LoadIndexAsync();
            bool removed;
            lock (IndexLock) { removed = _index != null && _index.Remove(fileId); }
            if (removed) await SaveIndexAsync();
        }

        private static async Task<LocalFileIndexEntry> GetIndexEntryAsync(string fileId)
        {
            if (string.IsNullOrEmpty(fileId)) return null;
            var index = await LoadIndexAsync();
            lock (IndexLock) return index.TryGetValue(fileId, out var entry) ? entry : null;
        }

        /// <summary>
        /// 同步快查（加载列表用）：路径存在或 FutureAccessList token 仍有效才算「已下载」。
        /// 上传条目对任意目录的 File.Exists 可能因权限假阴性，靠 token 兜底。
        /// 两者都失效时后台清理索引条目，调用方 fallback 到重新下载。
        /// </summary>
        public static bool HasDownloadRecord(string fileId)
        {
            if (string.IsNullOrEmpty(fileId)) return false;
            Dictionary<string, LocalFileIndexEntry> index;
            lock (IndexLock) { index = _index; }
            if (index == null || !index.TryGetValue(fileId, out var entry)) return false;
            var pathOk = !string.IsNullOrEmpty(entry.LocalPath) && File.Exists(entry.LocalPath);
            var tokenOk = !string.IsNullOrEmpty(entry.FalToken)
                          && StorageApplicationPermissions.FutureAccessList.ContainsItem(entry.FalToken);
            if (pathOk || tokenOk) return true;
            RememberDownloaded(fileId);
            _ = RemoveIndexEntryAsync(fileId);
            return false;
        }

        /// <summary>
        /// 把上传完成的原始文件写入索引（Source=upload，LocalPath=原位置），并把文件与其父目录
        /// 登记进 FutureAccessList，保证重启后仍能访问任意位置的原始文件（「打开文件夹」/拖拽）。
        /// 点「重新下载」会从服务端重新下载并把本条目更新到 Photos / Downloads 对应新位置。
        /// </summary>
        public static async Task SetDownloadRecordAsync(string fileId, StorageFile file, long fileSize = 0)
        {
            if (string.IsNullOrEmpty(fileId) || file == null || string.IsNullOrEmpty(file.Path)) return;
            string fileToken = null, folderToken = null;
            try { fileToken = StorageApplicationPermissions.FutureAccessList.Add(file, fileId); } catch { }
            try
            {
                StorageFolder parent = null;
                try { parent = await file.GetParentAsync(); } catch { }
                var dir = Path.GetDirectoryName(file.Path);
                if (parent == null && !string.IsNullOrEmpty(dir))
                {
                    try { parent = await StorageFolder.GetFolderFromPathAsync(dir); } catch { }
                }
                if (parent != null)
                {
                    try { folderToken = StorageApplicationPermissions.FutureAccessList.Add(parent, "YunhaiFolder_" + fileId); } catch { }
                }
            }
            catch { }
            await AddIndexEntryAsync(fileId, new LocalFileIndexEntry
            {
                FileName = file.Name,
                FileType = GetExtension(file.Name, string.Empty),
                FileSize = fileSize,
                LocalFileName = file.Name,
                LocalPath = file.Path,
                Source = "upload",
                SavedUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                FalToken = fileToken,
                FolderToken = folderToken
            });
            RememberDownloaded(fileId);
        }

        /// <summary>
        /// 把下载好的临时文件落位到 Photos（图片）或 Downloads（其他文件）并写索引。
        /// 重名时新文件自动改为 name(1).ext、name(2).ext ……；返回落位后的 StorageFile。
        /// </summary>
        public static async Task<StorageFile> SaveDownloadedFileAsync(StorageFile tempFile, string fileId, string fileName, string fileType, long fileSize)
        {
            try
            {
                if (tempFile == null || string.IsNullOrEmpty(fileId)) return null;
                var folder = IsImageFile(fileName, fileType)
                    ? await GetPhotosFolderAsync()
                    : await GetDownloadsFolderAsync();
                if (folder == null) return null;

                var finalName = await GetUniqueFileNameAsync(folder, SanitizeFileName(fileName));
                var saved = await tempFile.CopyAsync(folder, finalName, NameCollisionOption.FailIfExists);
                await AddIndexEntryAsync(fileId, new LocalFileIndexEntry
                {
                    FileName = !string.IsNullOrEmpty(fileName) ? fileName : finalName,
                    FileType = GetExtension(finalName, fileType),
                    FileSize = fileSize,
                    LocalFileName = finalName,
                    LocalPath = saved.Path,
                    Source = "download",
                    SavedUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                });
                RegisterLocalFile(fileId, saved);
                RememberDownloaded(fileId);
                return saved;
            }
            catch { return null; }
        }

        private static string SanitizeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return string.Empty;
            var invalid = Path.GetInvalidFileNameChars();
            var builder = new StringBuilder();
            foreach (var c in name.Trim())
                builder.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
            var result = builder.ToString();
            return result.Length > 120 ? result.Substring(0, 120) : result;
        }

        /// <summary>在文件夹内找不重名的名字：name.ext -> name(1).ext -> name(2).ext …</summary>
        private static async Task<string> GetUniqueFileNameAsync(StorageFolder folder, string desiredName)
        {
            if (string.IsNullOrEmpty(desiredName)) desiredName = "file";
            string stem = desiredName, ext = string.Empty;
            var dot = desiredName.LastIndexOf('.');
            if (dot > 0) { stem = desiredName.Substring(0, dot); ext = desiredName.Substring(dot); }
            var name = desiredName;
            for (int i = 1; ; i++)
            {
                if (await folder.TryGetItemAsync(name) == null) return name;
                name = $"{stem}({i}){ext}";
            }
        }

        public static void ClearDownloadRecord(string fileId)
        {
            if (string.IsNullOrEmpty(fileId)) return;
            _ = RemoveIndexEntryAsync(fileId);
        }

        /// <summary>删除索引指向的本地文件并清索引（只删 Photos / Downloads 内的下载副本，不动上传登记的原始文件）。</summary>
        public static async Task DeleteIndexedFileAsync(string fileId)
        {
            var entry = await GetIndexEntryAsync(fileId);
            if (entry == null) return;
            if (string.Equals(entry.Source, "download", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrEmpty(entry.LocalPath))
            {
                try
                {
                    if (File.Exists(entry.LocalPath)) File.Delete(entry.LocalPath);
                }
                catch { }
            }
            await RemoveIndexEntryAsync(fileId);
            UnregisterLocalFile(fileId);
        }

        /// <summary>取索引指向的本地文件：先按路径，失败再用 FutureAccessList token；两者都失效则清索引并返回 null（调用方 fallback 重新下载）。</summary>
        public static async Task<StorageFile> GetDownloadedFileAsync(string fileId)
        {
            var entry = await GetIndexEntryAsync(fileId);
            if (entry == null || (string.IsNullOrEmpty(entry.LocalPath) && string.IsNullOrEmpty(entry.FalToken))) return null;
            if (!string.IsNullOrEmpty(entry.LocalPath) && File.Exists(entry.LocalPath))
            {
                try
                {
                    var byPath = await StorageFile.GetFileFromPathAsync(entry.LocalPath);
                    if (byPath != null)
                    {
                        RegisterLocalFile(fileId, byPath);
                        return byPath;
                    }
                }
                catch { }
            }
            if (!string.IsNullOrEmpty(entry.FalToken))
            {
                try
                {
                    var byToken = await StorageApplicationPermissions.FutureAccessList.GetFileAsync(entry.FalToken);
                    if (byToken != null)
                    {
                        RegisterLocalFile(fileId, byToken);
                        return byToken;
                    }
                }
                catch { }
            }
            // 索引曾有记录但文件已不存在：迁移/补记「曾经下载」历史，再清失效索引
            RememberDownloaded(fileId);
            await RemoveIndexEntryAsync(fileId);
            UnregisterLocalFile(fileId);
            return null;
        }

        /// <summary>
        /// 打开文件所在文件夹并选中该文件（下载图片在 Photos、其他文件在 Downloads，上传文件在原始目录，重启后靠
        /// FutureAccessList 的目录 token 恢复访问）；索引失效（文件被删等）返回 false，调用方清状态后回退重新下载。
        /// </summary>
        public static async Task<bool> OpenContainingFolderAsync(string fileId)
        {
            var entry = await GetIndexEntryAsync(fileId);
            if (entry == null) return false;
            var file = await GetDownloadedFileAsync(fileId);
            if (file == null)
            {
                await RemoveIndexEntryAsync(fileId);
                return false;
            }

            var dir = !string.IsNullOrEmpty(file.Path) ? Path.GetDirectoryName(file.Path) : null;

            // 只有 LaunchFolderAsync(folder, FolderLauncherOptions) 支持在资源管理器里选中文件
            StorageFolder folder = null;
            try { folder = await file.GetParentAsync(); } catch { }
            if (folder == null && !string.IsNullOrEmpty(dir))
            {
                try { folder = await StorageFolder.GetFolderFromPathAsync(dir); } catch { }
            }
            if (folder == null && !string.IsNullOrEmpty(entry.FolderToken))
            {
                try { folder = await StorageApplicationPermissions.FutureAccessList.GetFolderAsync(entry.FolderToken); } catch { }
            }

            if (folder != null)
            {
                try
                {
                    var options = new FolderLauncherOptions();
                    // 用目标文件夹里的 StorageItem，保证 Explorer 能在该文件夹内定位并选中
                    IStorageItem item = null;
                    try { item = await folder.TryGetItemAsync(file.Name); } catch { }
                    options.ItemsToSelect.Add(item ?? file);
                    if (await Launcher.LaunchFolderAsync(folder, options)) return true;
                }
                catch { }
            }

            // 兜底：按路径直接打开文件夹（此重载不支持选中，仅保证能打开）
            if (!string.IsNullOrEmpty(dir))
            {
                try { if (await Launcher.LaunchFolderPathAsync(dir)) return true; } catch { }
            }

            // 最后回退：直接打开文件本身
            try { return await Launcher.LaunchFileAsync(file); }
            catch { return false; }
        }

        /// <summary>读取本地文件为字节，并生成消息里的文件条目。</summary>
        public static async Task<(Class_FileInMessage Entry, byte[] Bytes)> ReadStorageFileAsync(StorageFile file)
        {
            using var stream = await file.OpenReadAsync();
            var buffer = new Windows.Storage.Streams.Buffer((uint)stream.Size);
            await stream.ReadAsync(buffer, (uint)stream.Size, Windows.Storage.Streams.InputStreamOptions.None);
            var bytes = buffer.ToArray();
            var ext = GetExtension(file.Name, string.Empty);
            return (new Class_FileInMessage
            {
                FileName = file.Name,
                FileType = ext,
                FileSize = bytes.Length,
                FileId = string.Empty
            }, bytes);
        }

        public static string SerializeEntries(List<Class_FileInMessage> entries) => JsonSerializer.Serialize(entries ?? new List<Class_FileInMessage>());

        /// <summary>解析新格式的 JsonList；不是数组则返回 null（旧格式是裸 Base64）。</summary>
        public static List<Class_FileInMessage> ParseEntries(string content)
        {
            if (string.IsNullOrWhiteSpace(content) || !content.TrimStart().StartsWith("[")) return null;
            try { return JsonSerializer.Deserialize<List<Class_FileInMessage>>(content, CaseInsensitive); }
            catch { return null; }
        }

        public static bool IsLegacyBase64(string content)
        {
            if (string.IsNullOrWhiteSpace(content) || content.TrimStart().StartsWith("[")) return false;
            try { Convert.FromBase64String(content); return true; }
            catch { return false; }
        }

        public static string FormatFileSize(long bytes)
        {
            if (bytes < 1024) return $"{bytes} B";
            if (bytes < 1024L * 1024) return $"{bytes / 1024.0:F1} KB";
            if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024):F1} MB";
            return $"{bytes / (1024.0 * 1024 * 1024):F2} GB";
        }

        public static string GetExtension(string fileName, string fileType)
        {
            if (!string.IsNullOrEmpty(fileType))
            {
                var t = fileType.Trim().ToLowerInvariant();
                if (t.Contains("/")) t = t.Substring(t.LastIndexOf('/') + 1);
                t = t.TrimStart('.');
                if (!string.IsNullOrEmpty(t)) return t;
            }
            if (!string.IsNullOrEmpty(fileName))
            {
                var dot = fileName.LastIndexOf('.');
                if (dot >= 0 && dot < fileName.Length - 1) return fileName.Substring(dot + 1).ToLowerInvariant();
            }
            return string.Empty;
        }

        /// <summary>图标来自 Assets/FileIcons，未匹配到格式时 fallback 到 txt.png。</summary>
        public static BitmapImage GetFileIcon(string fileName, string fileType)
        {
            var ext = GetExtension(fileName, fileType);
            var icon = MapIconName(ext);
            try { return new BitmapImage(new Uri($"ms-appx:///Assets/FileIcons/{icon}.png")); }
            catch { return new BitmapImage(new Uri("ms-appx:///Assets/FileIcons/txt.png")); }
        }

        private static string MapIconName(string ext)
        {
            switch (ext)
            {
                case "txt": case "log": case "md": case "ini": case "bat": case "cmd": return "txt";
                case "doc": case "docx": return "docx";
                case "dot": case "dotx": return "dotx";
                case "xls": case "xlsx": case "xlsm": case "xlsb": return "xlsx";
                case "xlt": case "xltx": return "xltx";
                case "csv": return "csv";
                case "ppt": case "pptx": case "pptm": return "pptx";
                case "pot": case "potx": return "potx";
                case "pps": case "ppsx": return "ppsx";
                case "pdf": return "pdf";
                case "rtf": return "rtf";
                case "xml": return "xml";
                case "html": case "htm": case "css": return "html";
                case "js": case "ts": case "py": case "cs": case "cpp": case "c": case "h": case "java": case "go": case "rs": case "sh": case "json": case "yml": case "yaml": return "code";
                case "png": case "jpg": case "jpeg": case "gif": case "bmp": case "webp": case "heic": case "tif": case "tiff": return "photo";
                case "svg": case "ai": case "eps": return "vector";
                case "mp3": case "wav": case "flac": case "m4a": case "aac": case "ogg": case "wma": case "mid": return "audio";
                case "mp4": case "avi": case "mkv": case "mov": case "wmv": case "flv": case "webm": return "video";
                case "zip": case "rar": case "7z": case "tar": case "gz": case "bz2": return "archive";
                case "exe": case "msi": case "appx": return "exe";
                case "dll": case "sys": case "drv": case "bin": return "sysfile";
                case "ttf": case "otf": case "woff": case "woff2": return "font";
                case "eml": case "msg": return "email";
                case "ics": case "vcf": return "calendar";
                case "vcard": case "contact": return "contact";
                case "accdb": case "mdb": return "accdb";
                case "one": return "one";
                case "onetoc": return "onetoc";
                case "vsdx": case "vsd": return "vsdx";
                case "vssx": return "vssx";
                case "vstx": return "vstx";
                case "mpp": return "mpp";
                case "mpt": return "mpt";
                case "pub": return "pub";
                case "url": case "lnk": return "link";
                case "splist": return "splist";
                case "spo": return "spo";
                case "powerbi": return "powerbi";
                case "fluid": return "fluid";
                case "sway": return "sway";
                case "folder": return "folder";
                case "presentation": return "presentation";
                case "spreadsheet": return "spreadsheet";
                case "model": return "model";
                case "genericfile": return "genericfile";
                default: return "txt";
            }
        }
    }
}

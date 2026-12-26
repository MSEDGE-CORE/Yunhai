using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.Storage;
using Windows.System;
using Windows.UI.Xaml;

namespace YunhaiUWP
{
    /// <summary>
    /// 软件自更新：CheckForUpdate / DownloadUpdateAppx / DownloadUpdateCert 客户端封装，
    /// 以及跨页面（About 反复打开）保留的内存下载状态、取消、SHA256 校验与流式落盘。
    /// 状态只保持在内存，不做断点续传；取消即删除已下文件、重建状态。
    /// </summary>
    public static class UpdateService
    {
        private static readonly JsonSerializerOptions CamelCase = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        private static readonly JsonSerializerOptions CaseInsensitive = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

        private const string Platform = "uwp";
        private const string UpdateRoot = "CloudUpdate";

        // ==================== 数据结构 ====================

        public class UpdateDetail
        {
            public int VerMajor { get; set; }
            public int VerMinor { get; set; }
            public int VerBuild { get; set; }
            public int VerRevision { get; set; }
            public string NewFeatures { get; set; } = string.Empty;

            /// <summary>界面展示用版本号：不显示 Revision（Major.Minor.Build）。</summary>
            public string DisplayVersion => $"{VerMajor}.{VerMinor}.{VerBuild}";
        }

        public class CheckResult
        {
            public bool Success { get; set; }
            public bool NewVerAvailable { get; set; }
            public int VerMajor { get; set; }
            public int VerMinor { get; set; }
            public int VerBuild { get; set; }
            public int VerRevision { get; set; }
            /// <summary>服务端下发的 UpdateLogs 原始 JSON 字符串（承载 UpdateDetail 列表）。</summary>
            public string UpdateLogs { get; set; } = string.Empty;
            public List<UpdateDetail> Logs { get; set; } = new List<UpdateDetail>();
            public bool IsCertUpdated { get; set; }
            public bool IsMandatory { get; set; }
            public string PackageAppxSHA { get; set; } = string.Empty;
            public string PackageCertSHA { get; set; } = string.Empty;
            /// <summary>安装包与需要更新的证书的总下载大小，单位 KB；旧服务端未返回时为 0。</summary>
            public long TotalDownloadSize { get; set; }

            /// <summary>按钮展示用总大小：服务端 KB 换算为 MB，保留两位小数；未知大小时为空。</summary>
            public string DownloadSizeText => TotalDownloadSize > 0
                ? $"{(TotalDownloadSize / 1024.0).ToString("F2")}MB"
                : string.Empty;

            /// <summary>四段完整版本号，用于下载目录等内部用途。</summary>
            public string VersionText => $"{VerMajor}.{VerMinor}.{VerBuild}.{VerRevision}";

            /// <summary>界面展示用版本号：不显示 Revision（Major.Minor.Build）。</summary>
            public string DisplayVersion => $"{VerMajor}.{VerMinor}.{VerBuild}";
        }

        /// <summary>下载状态：0 未检查/无更新，1 发现更新，2 下载中，3 已下载。</summary>
        public enum UpdateState { Idle = 0, Found = 1, Downloading = 2, Downloaded = 3 }

        public class DownloadStatus
        {
            public UpdateState State { get; set; } = UpdateState.Idle;
            public double Progress { get; set; }
            public string StatusText { get; set; } = string.Empty;
            public CheckResult Result { get; set; }
            public string AppxPath { get; set; } = string.Empty;
            public string CertPath { get; set; } = string.Empty;
            public string VersionFolder { get; set; } = string.Empty;
        }

        // ==================== 内存状态（跨 About 页保留） ====================

        private static readonly DownloadStatus _status = new DownloadStatus();
        private static CancellationTokenSource _downloadCts;
        private static int _downloadToken; // 防止旧任务回调污染新状态

        public static DownloadStatus Status => _status;

        /// <summary>状态变化事件（在 UI 线程触发）。About 页订阅以刷新界面，重开时先读 Status 再订阅。</summary>
        public static event Action StatusChanged;

        public static void Reset()
        {
            CancelDownload();
            lock (_status)
            {
                _status.State = UpdateState.Idle;
                _status.Progress = 0;
                _status.StatusText = string.Empty;
                _status.Result = null;
                _status.AppxPath = string.Empty;
                _status.CertPath = string.Empty;
                _status.VersionFolder = string.Empty;
            }
            RaiseStatusChanged();
        }

        private static void RaiseStatusChanged()
        {
            try
            {
                var dispatcher = Windows.ApplicationModel.Core.CoreApplication.MainView?.CoreWindow?.Dispatcher;
                if (dispatcher == null || dispatcher.HasThreadAccess)
                    StatusChanged?.Invoke();
                else
                    _ = dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () => StatusChanged?.Invoke());
            }
            catch { }
        }

        /// <summary>把检查结果写入内存状态：有更新 -> Found，无更新/失败 -> Idle。</summary>
        public static void ApplyCheckResult(CheckResult result)
        {
            lock (_status)
            {
                _status.Result = result;
                _status.Progress = 0;
                if (result == null)
                {
                    _status.State = UpdateState.Idle;
                    _status.StatusText = "检查更新失败";
                }
                else if (!result.NewVerAvailable)
                {
                    _status.State = UpdateState.Idle;
                    _status.StatusText = "已是最新版本";
                }
                else
                {
                    _status.State = UpdateState.Found;
                    _status.StatusText = "发现新版本";
                }
            }
            RaiseStatusChanged();
        }

        // ==================== 自动更新开关（LocalSettings，默认开） ====================

        private const string AutoUpdateKey = "autoCheckUpdate";

        public static bool AutoUpdateEnabled
        {
            get
            {
                try
                {
                    var local = ApplicationData.Current.LocalSettings;
                    return local.Values.ContainsKey(AutoUpdateKey) ? (local.Values[AutoUpdateKey] as bool? ?? true) : true;
                }
                catch { return true; }
            }
            set
            {
                try { ApplicationData.Current.LocalSettings.Values[AutoUpdateKey] = value; } catch { }
            }
        }

        // ==================== HTTP 基础 ====================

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
                    var cred = vault.Retrieve("YunhaiUWP", user.UserEmail);
                    cred?.RetrievePassword();
                    storedPwd = cred?.Password ?? string.Empty;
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
            return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        }

        private static StringContent MakeContent(object req) =>
            new StringContent(JsonSerializer.Serialize(req, CamelCase), Encoding.UTF8, "application/json");

        private static string DecodeHeaderValue(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return string.Empty;
            try { return Encoding.UTF8.GetString(Convert.FromBase64String(raw)); }
            catch { return raw; }
        }

        // ==================== 检查更新 ====================

        public static async Task<CheckResult> CheckForUpdateAsync(CancellationToken ct = default)
        {
            try
            {
                var server = GetServerUrl();
                var (userId, password) = GetCredentials();
                if (server == null || string.IsNullOrEmpty(userId)) return null;

                var cur = Package.Current.Id.Version;
                var req = new
                {
                    UserId = userId,
                    Password = password,
                    Platform = Platform,
                    VerMajor = (int)cur.Major,
                    VerMinor = (int)cur.Minor,
                    VerBuild = (int)(cur.Build),
                    VerRevision = (int)cur.Revision
                };

                using var http = CreateClient();
                using var content = MakeContent(req);
                using var request = new HttpRequestMessage(HttpMethod.Post, server.TrimEnd('/') + "/api/checkForUpdate") { Content = content };
                using var resp = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                // 401 密码错误 / 其它失败
                if (!resp.IsSuccessStatusCode) return null;

                var text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                var dto = JsonSerializer.Deserialize<CheckResult>(text, CaseInsensitive);
                if (dto == null) return null;

                // UpdateLogs 是 JSON 字符串承载的列表
                if (!string.IsNullOrEmpty(dto.UpdateLogs))
                {
                    try { dto.Logs = JsonSerializer.Deserialize<List<UpdateDetail>>(dto.UpdateLogs, CaseInsensitive) ?? new List<UpdateDetail>(); }
                    catch { dto.Logs = new List<UpdateDetail>(); }
                }
                return dto;
            }
            catch { return null; }
        }

        // ==================== 下载更新 ====================

        public static bool IsDownloading => _downloadCts != null;

        public static void CancelDownload()
        {
            var cts = _downloadCts;
            if (cts == null) return;
            try { cts.Cancel(); } catch { }
        }

        /// <summary>
        /// 启动下载（cert 可选 + appx），进度按两文件总字节累加。
        /// 状态写入 Status 并通过 StatusChanged 通知；重复调用会取消上一次。
        /// </summary>
        public static void StartDownload(CheckResult result)
        {
            CancelDownload();
            var cts = new CancellationTokenSource();
            _downloadCts = cts;
            _lastPercent = -1;
            var token = Interlocked.Increment(ref _downloadToken);
            _ = DownloadCoreAsync(result, cts.Token, token);
        }

        private static async Task DownloadCoreAsync(CheckResult result, CancellationToken ct, int token)
        {
            lock (_status)
            {
                _status.State = UpdateState.Downloading;
                _status.Result = result;
                _status.VersionFolder = result.VersionText;
                _status.Progress = 0;
                _status.StatusText = "下载中";
                _status.AppxPath = string.Empty;
                _status.CertPath = string.Empty;
            }
            RaiseStatusChanged();

            var folderPath = Path.Combine(ApplicationData.Current.LocalFolder.Path, UpdateRoot, result.VersionText);
            try
            {
                Directory.CreateDirectory(folderPath);

                // 先取两个文件的大小，用于按总字节计算进度
                long certSize = 0, appxSize = 0;
                if (result.IsCertUpdated)
                    certSize = await TryGetLengthAsync("/api/downloadUpdateCert", result, ct).ConfigureAwait(false);
                appxSize = await TryGetLengthAsync("/api/downloadUpdateAppx", result, ct).ConfigureAwait(false);
                long total = certSize + appxSize;
                var downloaded = new long[1];

                string certPath = string.Empty, appxPath = string.Empty;

                if (result.IsCertUpdated)
                {
                    certPath = await DownloadOneAsync("/api/downloadUpdateCert", result, folderPath, result.PackageCertSHA,
                        total, downloaded, ct, token).ConfigureAwait(false);
                    if (string.IsNullOrEmpty(certPath)) throw new OperationCanceledException();
                }

                appxPath = await DownloadOneAsync("/api/downloadUpdateAppx", result, folderPath, result.PackageAppxSHA,
                    total, downloaded, ct, token).ConfigureAwait(false);
                if (string.IsNullOrEmpty(appxPath)) throw new OperationCanceledException();

                lock (_status)
                {
                    _status.CertPath = certPath;
                    _status.AppxPath = appxPath;
                    _status.State = UpdateState.Downloaded;
                    _status.Progress = 100;
                    _status.StatusText = "下载完成";
                }
                RaiseStatusChanged();
            }
            catch (OperationCanceledException)
            {
                TryDeleteFolder(folderPath);
                if (token == _downloadToken) Reset();
            }
            catch (Exception ex)
            {
                TryDeleteFolder(folderPath);
                if (token == _downloadToken)
                {
                    lock (_status)
                    {
                        _status.State = UpdateState.Found;
                        _status.StatusText = "下载失败：" + ex.Message;
                        _status.Progress = 0;
                    }
                    RaiseStatusChanged();
                }
            }
            finally
            {
                if (token == _downloadToken) { _downloadCts = null; }
            }
        }

        private static async Task<long> TryGetLengthAsync(string endpoint, CheckResult result, CancellationToken ct)
        {
            try
            {
                var server = GetServerUrl();
                var (userId, password) = GetCredentials();
                var req = new
                {
                    UserId = userId, Password = password, Platform = Platform,
                    VerMajor = result.VerMajor, VerMinor = result.VerMinor, VerBuild = result.VerBuild, VerRevision = result.VerRevision
                };
                using var http = CreateClient();
                using var content = MakeContent(req);
                using var request = new HttpRequestMessage(HttpMethod.Post, server.TrimEnd('/') + endpoint) { Content = content };
                using var resp = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return 0;
                return resp.Content.Headers.ContentLength ?? 0;
            }
            catch { return 0; }
        }

        // 进度节流：整数百分比变化才写状态并触发事件，避免高速下载时刷屏卡 UI。
        private static int _lastPercent = -1;

        /// <summary>单个文件流式下载并按总字节更新进度；成功落盘路径，失败/取消返回空串。</summary>
        private static async Task<string> DownloadOneAsync(
            string endpoint, CheckResult result, string folderPath, string expectedSha,
            long total, long[] downloaded, CancellationToken ct, int token)
        {
            var server = GetServerUrl();
            var (userId, password) = GetCredentials();
            var req = new
            {
                UserId = userId, Password = password, Platform = Platform,
                VerMajor = result.VerMajor, VerMinor = result.VerMinor, VerBuild = result.VerBuild, VerRevision = result.VerRevision
            };

            using var http = CreateClient();
            using var content = MakeContent(req);
            using var request = new HttpRequestMessage(HttpMethod.Post, server.TrimEnd('/') + endpoint) { Content = content };
            using var resp = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return string.Empty;

            var fileName = DecodeHeaderValue(resp.Headers.TryGetValues("X-Yunhai-FileName", out var vs) ? vs.FirstOrDefault() : null);
            if (string.IsNullOrWhiteSpace(fileName)) fileName = Path.GetFileName(endpoint) + ".bin";
            fileName = SanitizeFileName(fileName);

            var fullPath = Path.Combine(folderPath, fileName);
            using (var target = new FileStream(fullPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
            using (var source = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
            {
                var buffer = new byte[81920];
                int n;
                while ((n = await source.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false)) > 0)
                {
                    await target.WriteAsync(buffer, 0, n, ct).ConfigureAwait(false);
                    downloaded[0] += n;
                    if (total > 0)
                    {
                        var percent = (int)Math.Min(99.0, downloaded[0] * 100.0 / total);
                        if (percent != _lastPercent)
                        {
                            _lastPercent = percent;
                            lock (_status) { _status.Progress = percent; _status.StatusText = $"下载中 {percent}%"; }
                            RaiseStatusChanged();
                        }
                    }
                    if (token != _downloadToken) return string.Empty;
                }
                await target.FlushAsync(ct).ConfigureAwait(false);
            }

            if (!string.IsNullOrEmpty(expectedSha) && !VerifySha256(fullPath, expectedSha))
                throw new InvalidDataException("文件校验失败: " + Path.GetFileName(fullPath));
            return fullPath;
        }

        private static bool VerifySha256(string path, string expected)
        {
            try
            {
                using var sha = SHA256.Create();
                using var stream = File.OpenRead(path);
                var hash = sha.ComputeHash(stream);
                var actual = BitConverter.ToString(hash).Replace("-", string.Empty);
                var exp = (expected ?? string.Empty).Trim().Replace("-", string.Empty).Replace(" ", string.Empty);
                return string.Equals(actual, exp, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private static string SanitizeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "file.bin";
            var sb = new StringBuilder();
            foreach (var c in name.Trim())
                sb.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0 ? '_' : c);
            var result = sb.ToString();
            return result.Length > 160 ? result.Substring(result.Length - 160) : result;
        }

        private static void TryDeleteFolder(string path)
        {
            try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { }
        }

        // ==================== 安装 ====================

        /// <summary>有 cer 打开版本文件夹（用户手动装 cer 再点 appx），否则直接 launch appx。</summary>
        public static async Task<bool> InstallAsync()
        {
            try
            {
                if (string.IsNullOrEmpty(_status.AppxPath) || !File.Exists(_status.AppxPath)) return false;
                if (!string.IsNullOrEmpty(_status.CertPath) && File.Exists(_status.CertPath))
                {
                    var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(_status.AppxPath));
                    var options = new FolderLauncherOptions();
                    options.ItemsToSelect.Add(await StorageFile.GetFileFromPathAsync(_status.AppxPath));
                    return await Launcher.LaunchFolderAsync(folder, options);
                }
                var file = await StorageFile.GetFileFromPathAsync(_status.AppxPath);
                return await Launcher.LaunchFileAsync(file);
            }
            catch { return false; }
        }
    }
}

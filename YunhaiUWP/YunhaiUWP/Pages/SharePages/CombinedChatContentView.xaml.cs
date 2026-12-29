using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;
using YunhaiUWP.Helpers;

namespace YunhaiUWP.Pages.SharePages
{
    public sealed class CombinedChatContentViewArgs
    {
        public string Title { get; set; }
        public List<Class_ChatMessage> Messages { get; set; } = new List<Class_ChatMessage>();
        public int Depth { get; set; }
    }

    /// <summary>聊天内容窗（合并转发的 ChatHistory 展示，支持嵌套多层 FromRight 滑入）。</summary>
    public sealed partial class CombinedChatContentView : Page
    {
        private readonly ObservableCollection<Class_ChatMessage> _items = new ObservableCollection<Class_ChatMessage>();
        // 仅用于按 MessageQuoteMessageId 解析原消息预览，不参与任何搜索索引
        private readonly Dictionary<string, Class_ChatMessage> _messageById = new Dictionary<string, Class_ChatMessage>(StringComparer.OrdinalIgnoreCase);
        private CombinedChatContentViewArgs _args;

        public CombinedChatContentView()
        {
            this.InitializeComponent();
            Search_ListView.ItemsSource = _items;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            List<Class_ChatMessage> source = null;
            string title = "聊天内容";

            if (e.Parameter is CombinedChatContentViewArgs args)
            {
                _args = args;
                source = args.Messages;
                title = args.Title;
            }
            else if (e.Parameter is string json)
            {
                _args = new CombinedChatContentViewArgs();
                source = ChatHistoryHelper.Parse(json);
                title = ChatHistoryHelper.BuildTitle(source, ResolveName);
            }
            else if (e.Parameter is SearchChatHistoryOpenArgs searchArgs)
            {
                _args = new CombinedChatContentViewArgs();
                source = ChatHistoryHelper.Parse(searchArgs.InitialKeyword);
                title = ChatHistoryHelper.BuildTitle(source, ResolveName);
            }

            Sheet.SetTitle(string.IsNullOrWhiteSpace(title) ? "聊天内容" : title);
            _ = CloudFileService.EnsureIndexLoadedAsync();
            _items.Clear();
            _messageById.Clear();
            if (source == null) return;
            foreach (var m in source)
            {
                if (m != null && !string.IsNullOrEmpty(m.MessageId) && !_messageById.ContainsKey(m.MessageId))
                    _messageById[m.MessageId] = m;
            }
            foreach (var m in source)
            {
                if (m == null) continue;
                var copy = CloneForDisplay(m);
                PrepareDisplay(copy);
                _items.Add(copy);
            }
        }

        private static Class_ChatMessage CloneForDisplay(Class_ChatMessage m)
        {
            return new Class_ChatMessage
            {
                MessageId = m.MessageId,
                MessageSentUtc = m.MessageSentUtc,
                FromUserId = m.FromUserId,
                ToChatGroupId = m.ToChatGroupId,
                MessageType = m.MessageType,
                MessageContentJson = m.MessageContentJson,
                MessageQuoteMessageId = m.MessageQuoteMessageId,
                MessageStatus = m.MessageStatus,
                ReadMembers = m.ReadMembers,
                ToGroupThreadId = m.ToGroupThreadId,
                FromUserNickName = m.FromUserNickName,
                IsFromSelf = false // 所有气泡统一居左显示
            };
        }

        private void PrepareDisplay(Class_ChatMessage msg)
        {
            msg.SenderName = ResolveName(msg.FromUserId, msg.FromUserNickName);
            msg.SenderImage = ResolveImage(msg.FromUserId);
            msg.ShowSenderName = true;
            msg.ShowTime = false;
            msg.DisplayTime = ChatContentView.FormatMessageTime(msg.MessageSentUtc);

            switch (msg.MessageType)
            {
                case "Photo":
                    msg.DisplayContent = "[图片]";
                    _ = ChatContentView.LoadPhotoImageAsync(msg);
                    break;
                case "File":
                case "Voice":
                case "MultiFiles":
                case "MultiPhotos":
                    ChatContentView.SetupFileDisplay(msg);
                    break;
                case "ChatHistory":
                    var nested = ChatHistoryHelper.Parse(msg.MessageContentJson);
                    msg.ChatHistoryTitle = ChatHistoryHelper.BuildTitle(nested, ResolveName, msg.ToChatGroupId);
                    msg.ChatHistoryPreview = ChatHistoryHelper.BuildPreview(nested, ResolveName);
                    msg.DisplayContent = ChatHistoryHelper.DisplayPlaceholder;
                    break;
                case "DynamicFontSizeText":
                    try
                    {
                        var parts = System.Text.Json.JsonSerializer.Deserialize<List<Class_DynamicFontSizeText>>(msg.MessageContentJson ?? "[]");
                        msg.DisplayContent = parts != null ? string.Join("", parts.Select(p => p.Text)) : "";
                    }
                    catch { msg.DisplayContent = msg.MessageContentJson ?? ""; }
                    break;
                case "Tickle":
                    msg.DisplayContent = "[拍一拍]";
                    break;
                default:
                    msg.DisplayContent = msg.MessageContentJson ?? "";
                    break;
            }

            msg.ShowQuote = !string.IsNullOrEmpty(msg.MessageQuoteMessageId);
            msg.QuoteDisplayText = msg.ShowQuote ? BuildQuoteDisplayTextForId(msg.MessageQuoteMessageId) : string.Empty;
        }

        private string BuildQuoteDisplayTextForId(string quoteMessageId)
        {
            if (string.IsNullOrEmpty(quoteMessageId) || !_messageById.TryGetValue(quoteMessageId, out var target) || target == null)
                return "原消息不可用";

            string sender = ResolveName(target.FromUserId, target.FromUserNickName);
            if (target.MessageStatus == "recalled" || target.MessageStatus == "deleted")
                return $"{sender}: [消息已撤回]";

            string preview;
            switch (target.MessageType)
            {
                case "Photo":
                case "MultiPhotos":
                    preview = "[图片]";
                    break;
                case "File":
                    var quotedFileName = LocalChatSearchEngine.TryExtractFileNames("File", target.MessageContentJson)?.FirstOrDefault();
                    preview = string.IsNullOrWhiteSpace(quotedFileName) ? "[文件]" : $"[文件] {quotedFileName}";
                    break;
                case "MultiFiles":
                case "Voice":
                    preview = "[文件]";
                    break;
                case "ChatHistory":
                    preview = ChatHistoryHelper.DisplayPlaceholder;
                    break;
                case "DynamicFontSizeText":
                    preview = LocalChatSearchEngine.TryExtractTextBody(target.MessageType, target.MessageContentJson) ?? target.MessageContentJson ?? string.Empty;
                    break;
                default:
                    preview = target.MessageContentJson ?? string.Empty;
                    break;
            }
            return $"{sender}: {NormalizeSingleLineLocal(preview)}";
        }

        private static string NormalizeSingleLineLocal(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            return text.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Trim();
        }

        private static string ResolveName(string userId) => ResolveName(userId, null);

        private static string ResolveName(string userId, string nickName)
        {
            var app = Application.Current as App;
            if (string.Equals(userId, app?.CurrentUserInfo?.UserId, StringComparison.OrdinalIgnoreCase))
                return !string.IsNullOrEmpty(app?.CurrentUserInfo?.UserName) ? app.CurrentUserInfo.UserName : userId;
            var contact = app?.ContactInfoList?.FirstOrDefault(c => c.ContactId == userId);
            if (contact != null)
                return !string.IsNullOrEmpty(contact.RemarkForContact) ? contact.RemarkForContact
                    : (!string.IsNullOrEmpty(contact.ContactName) ? contact.ContactName : userId);
            return !string.IsNullOrEmpty(nickName) ? nickName : userId;
        }

        private static BitmapImage ResolveImage(string userId)
        {
            var app = Application.Current as App;
            if (string.Equals(userId, app?.CurrentUserInfo?.UserId, StringComparison.OrdinalIgnoreCase))
                return app?.CurrentUserInfo?.UserImage;
            return app?.ContactInfoList?.FirstOrDefault(c => c.ContactId == userId)?.ContactImage;
        }

        private Class_ChatMessage GetTappedMessage(object sender)
        {
            var msgId = (sender as FrameworkElement)?.Tag as string;
            return _items.FirstOrDefault(m => string.Equals(m.MessageId, msgId, StringComparison.OrdinalIgnoreCase));
        }

        private static readonly string[] PhotoExtensions = { ".jpg", ".jpeg", ".png", ".bmp", ".gif" };

        private static bool IsPhotoFile(StorageFile file)
        {
            if (file == null) return false;
            var ext = file.FileType;
            if (string.IsNullOrEmpty(ext)) ext = CloudFileService.GetExtension(file.Name, string.Empty);
            if (string.IsNullOrEmpty(ext)) return false;
            if (ext[0] != '.') ext = "." + ext;
            return PhotoExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase);
        }

        // 聊天内容窗没有「撤回 / 选择」等动态菜单项，Opening 仅占位以匹配原版 MenuFlyout 绑定
        private void MenuFlyout_Opening(object sender, object e) { }

        // 右键「复制」：图片 / 文件优先复制本地原始文件（图片附带位图），否则复制文本
        private async void MenuFlyout_Copy_Click(object sender, RoutedEventArgs e)
        {
            var msg = GetTappedMessage(sender);
            if (msg == null) return;
            try
            {
                var entries = msg.FileEntries;
                if (entries == null || entries.Count == 0)
                    entries = CloudFileService.ParseEntries(msg.MessageContentJson);
                var fileId = entries?.FirstOrDefault()?.FileId;
                if (!string.IsNullOrEmpty(fileId))
                {
                    var file = CloudFileService.GetLocalFile(fileId) ?? await CloudFileService.GetDownloadedFileAsync(fileId);
                    if (file != null)
                    {
                        var dp = new DataPackage();
                        dp.SetStorageItems(new IStorageItem[] { file });
                        if (IsPhotoFile(file))
                        {
                            try { dp.SetBitmap(RandomAccessStreamReference.CreateFromFile(file)); }
                            catch { }
                        }
                        Clipboard.SetContent(dp);
                        return;
                    }
                }

                var text = msg.DisplayContent;
                if (string.IsNullOrEmpty(text)) return;
                var dataPackage = new DataPackage();
                dataPackage.SetText(text);
                Clipboard.SetContent(dataPackage);
            }
            catch (Exception ex) { Debug.WriteLine("MenuFlyout_Copy_Click error: " + ex); }
        }

        // 文件气泡左键 Flyout / 右键菜单：下载 / 打开文件夹 / 重新下载 / 取消
        private async void Button_FileBubble_Click(object sender, RoutedEventArgs e)
        {
            Class_ChatMessage msg = null;
            try
            {
                string action = (sender as MenuFlyoutItem)?.Text;
                msg = GetTappedMessage(sender);
                // 图片消息的 FileEntries 可能为空，另存为内部直接从 MessageContentJson 解析
                if (action == "另存为")
                {
                    await FileSaveAsHelper.SaveAsync(msg);
                    return;
                }
                if (msg == null) return;

                // 图片消息未走 SetupFileDisplay，FileEntries 可能为空，统一从 MessageContentJson 兜底解析
                var entries = msg.FileEntries;
                if (entries == null || entries.Count == 0)
                    entries = CloudFileService.ParseEntries(msg.MessageContentJson);
                var entry = entries?.FirstOrDefault();
                if (entry == null || string.IsNullOrEmpty(entry.FileId)) return;
                var fileId = entry.FileId;

                if (action == "取消")
                {
                    CloudFileService.CancelTransfer(fileId);
                    return;
                }
                if (msg.IsBusy) return;

                // 图片气泡右键「重新下载」：强制重新下载并恢复 Photos 缓存，成功后刷新气泡图片
                if (msg.IsPhotoType && action == "重新下载")
                {
                    msg.IsDownloading = true;
                    msg.DownloadProgress = 0;
                    try
                    {
                        await PhotoCacheHelper.LoadPhotoAsync(msg, PhotoLoadMode.ForceRedownload);
                    }
                    finally
                    {
                        msg.IsDownloading = false;
                        msg.HasPhotoDownloadHistory = CloudFileService.HasEverDownloaded(fileId);
                    }
                    return;
                }

                if (action == "打开文件夹")
                {
                    if (await CloudFileService.OpenContainingFolderAsync(fileId)) return;
                    CloudFileService.ClearDownloadRecord(fileId);
                    msg.IsFileDownloaded = false;
                    return;
                }

                if (action == "重新下载")
                {
                    await CloudFileService.DeleteIndexedFileAsync(fileId);
                    msg.IsFileDownloaded = false;
                }
                else if (msg.IsFileDownloaded)
                {
                    return;
                }

                msg.IsDownloading = true;
                msg.DownloadProgress = 0;
                var progress = new Progress<double>(p => msg.DownloadProgress = p);
                var (ok, tempFile, serverName, serverType, serverSize) = await CloudFileService.DownloadToTempFileAsync(fileId, progress);
                if (!ok || tempFile == null) return;

                var displayName = !string.IsNullOrEmpty(serverName) ? serverName : (!string.IsNullOrEmpty(entry.FileName) ? entry.FileName : "download");
                var saved = await CloudFileService.SaveDownloadedFileAsync(tempFile, fileId, displayName, serverType, serverSize > 0 ? serverSize : entry.FileSize);
                if (saved == null) return;

                msg.IsFileDownloaded = true;
            }
            catch (Exception ex) { Debug.WriteLine("Button_FileBubble_Click error: " + ex); }
            finally { if (msg != null) msg.IsDownloading = false; }
        }

        // 文件 / 图片气泡拖出：提供本地原始文件
        private async void Bubble_DragStarting(UIElement sender, DragStartingEventArgs args)
        {
            var deferral = args.GetDeferral();
            try
            {
                var msg = GetTappedMessage(sender);
                if (msg == null) return;
                var entries = msg.FileEntries;
                if (entries == null || entries.Count == 0)
                    entries = CloudFileService.ParseEntries(msg.MessageContentJson);
                var fileId = entries?.FirstOrDefault()?.FileId;
                if (string.IsNullOrEmpty(fileId)) return;
                var file = CloudFileService.GetLocalFile(fileId) ?? await CloudFileService.GetDownloadedFileAsync(fileId);
                if (file == null) return;
                args.Data.SetStorageItems(new IStorageItem[] { file });
                args.AllowedOperations = DataPackageOperation.Copy;
            }
            catch (Exception ex) { Debug.WriteLine("Bubble_DragStarting error: " + ex); }
            finally { deferral.Complete(); }
        }

        private void Bubble_ChatHistory_Click(object sender, RoutedEventArgs e)
        {
            var msg = GetTappedMessage(sender);
            if (msg == null || msg.MessageType != "ChatHistory") return;
            int depth = (_args?.Depth ?? 0) + 1;
            if (depth > ChatHistoryHelper.MaxDepth) return;
            var nested = ChatHistoryHelper.Parse(msg.MessageContentJson);
            if (nested.Count == 0) return;
            Sheet.Navigate(typeof(CombinedChatContentView), new CombinedChatContentViewArgs
            {
                Title = ChatHistoryHelper.BuildTitle(nested, ResolveName, msg.ToChatGroupId),
                Messages = nested,
                Depth = depth
            }, new SlideNavigationTransitionInfo { Effect = SlideNavigationTransitionEffect.FromRight });
        }

        // ===== 图片预览 / 图片打开（主窗口预览 / 新窗口 / 系统打开由 NavPage 按设置分发）=====

        private async void Button_PhotoBubble_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var msg = GetTappedMessage(sender);
                if (msg == null || !msg.IsPhotoType) return;

                // 点击时重新识别本地文件是否已被手动删除；缺失则重新下载并等待完成后再打开预览
                bool ready = await PhotoCacheHelper.LoadPhotoAsync(msg, PhotoLoadMode.EnsureForOpen);
                if (!ready || msg.PhotoImage == null) return;
                Search_ListView.UpdateLayout();

                var photos = _items.Where(m => m.IsPhotoType).ToList();
                int startIndex = photos.IndexOf(msg);
                if (startIndex < 0) return;

                var nav = GetNavPage();
                if (nav == null) return;

                // 进入动画源：优先取气泡内可见的 Image；找不到时退回覆盖按钮本身，保证预览仍能打开
                Image sourceImage = null;
                var container = Search_ListView.ContainerFromItem(msg) as DependencyObject;
                if (container != null) sourceImage = FindPhotoImageInTree(container, msg);
                FrameworkElement animationSource = sourceImage ?? sender as FrameworkElement;
                if (animationSource == null) return;

                await nav.ShowPhotoPreviewAsync(animationSource, photos, startIndex, ResolvePhotoBubbleImageAsync);
            }
            catch (Exception ex) { Debug.WriteLine("Button_PhotoBubble_Click error: " + ex); }
        }

        /// <summary>返回动画目标：把对应图片气泡滚入完整可见且位置稳定后返回其 Image。</summary>
        private async Task<Image> ResolvePhotoBubbleImageAsync(string messageId)
        {
            if (string.IsNullOrEmpty(messageId)) return null;
            var msg = _items.FirstOrDefault(m => string.Equals(m.MessageId, messageId, StringComparison.OrdinalIgnoreCase));
            if (msg == null || !IsElementVisibleChain(Search_ListView)) return null;

            if (!PhotoCacheHelper.IsPhotoAvailableLocally(msg))
            {
                msg.PhotoImage = null;
                return null;
            }
            if (msg.PhotoImage == null)
            {
                // 返回动画目标只读缓存，缺失说明本地文件已被删除，不再触发下载，直接跳过动画
                try { await PhotoCacheHelper.LoadPhotoAsync(msg, PhotoLoadMode.CacheOnly); }
                catch (Exception ex) { Debug.WriteLine("ResolvePhotoBubbleImageAsync load error: " + ex); }
            }
            if (msg.PhotoImage == null) return null;

            var sv = FindScrollViewer(Search_ListView);
            Windows.Foundation.Point? lastPos = null;
            for (int attempt = 0; attempt < 40; attempt++)
            {
                Search_ListView.UpdateLayout();
                var container = Search_ListView.ContainerFromItem(msg) as DependencyObject;
                var image = container != null ? FindPhotoImageInTree(container, msg) : null;

                // 目标区域按窗口坐标限定在 y=52 到窗口 ActualHeight 以内（避开顶部 52px 栏）
                double visibleTop = 52;
                double visibleBottom = (Window.Current?.Content as FrameworkElement)?.ActualHeight ?? double.MaxValue;
                bool hasVisibleBounds = visibleBottom - visibleTop > 20;
                bool hasSvBounds = sv != null && sv.ActualHeight > 10
                    && TryGetBoundsInWindow(sv, out _, out _, out _, out _);

                if (image != null && image.Source != null && image.ActualWidth > 2 && image.ActualHeight > 2
                    && TryGetBoundsInWindow(image, out double ix, out double iy, out _, out double ih))
                {
                    double topBound = hasVisibleBounds ? visibleTop + 2 : 0;
                    double bottomBound = hasVisibleBounds ? visibleBottom - 2 : double.MaxValue;
                    double minTop = topBound + 4;
                    double maxBottom = bottomBound - 8;
                    // 目标图像高于窗口可见区时无法完整落入；按与可见区的有效交集判定，
                    // 避免上下边界互相冲突来回滚动、或顶部被顶栏挡住且已到滚动极限时超时返回 null 变成无动画。
                    bool tallerThanViewport = hasVisibleBounds && ih > (bottomBound - topBound + 2);
                    bool fullyVisible;
                    if (!hasVisibleBounds)
                    {
                        fullyVisible = true;
                    }
                    else if (tallerThanViewport)
                    {
                        double deltaToTop = iy - minTop;
                        bool aligned = Math.Abs(deltaToTop) <= 8;
                        bool atScrollLimit = hasSvBounds && Math.Abs(
                            Math.Max(0, Math.Min(sv.ScrollableHeight, sv.VerticalOffset + deltaToTop)) - sv.VerticalOffset) <= 0.1;
                        double overlap = Math.Max(0, Math.Min(iy + ih, bottomBound) - Math.Max(iy, topBound));
                        fullyVisible = (aligned || atScrollLimit)
                            && overlap >= Math.Min(ih, bottomBound - topBound) * 0.5;
                    }
                    else
                    {
                        fullyVisible = iy >= topBound - 1 && iy + ih <= bottomBound + 1;
                    }

                    if (fullyVisible)
                    {
                        if (lastPos.HasValue
                            && Math.Abs(lastPos.Value.X - ix) < 0.5
                            && Math.Abs(lastPos.Value.Y - iy) < 0.5)
                        {
                            return image;
                        }
                        lastPos = new Windows.Foundation.Point(ix, iy);
                        await Task.Delay(40);
                        continue;
                    }

                    lastPos = null;
                    // 用无动画 ChangeView 精确滚动到 y=52..ActualHeight 可视区，
                    // 避免反复 ScrollIntoView 被判“已可见”或重启平滑滚动。
                    if (hasVisibleBounds && hasSvBounds)
                    {
                        double delta = 0;
                        if (tallerThanViewport)
                        {
                            // 无条件把顶部对齐到 minTop，最大化可见交集，避免交集不足时 delta=0 超时变无动画
                            delta = iy - minTop;
                        }
                        else
                        {
                            if (iy < minTop) delta = iy - minTop;
                            else if (iy + ih > maxBottom) delta = (iy + ih) - maxBottom;
                        }

                        if (Math.Abs(delta) > 0.5)
                        {
                            double newOffset = Math.Max(0, Math.Min(sv.ScrollableHeight, sv.VerticalOffset + delta));
                            if (Math.Abs(newOffset - sv.VerticalOffset) > 0.1)
                                sv.ChangeView(null, newOffset, null, true);
                            else
                                lastPos = new Windows.Foundation.Point(ix, iy);
                        }
                    }
                    else
                    {
                        Search_ListView.ScrollIntoView(msg, ScrollIntoViewAlignment.Leading);
                    }
                }
                else
                {
                    lastPos = null;
                    if (container == null) Search_ListView.ScrollIntoView(msg);
                }
                await Task.Delay(40);
            }
            return null;
        }

        private static NavPage GetNavPage()
        {
            var rootFrame = Window.Current?.Content as Frame;
            var mainPage = rootFrame?.Content as MainPage;
            var mainFrame = mainPage?.FindName("MainFrame") as Frame;
            return mainFrame?.Content as NavPage;
        }

        private static ScrollViewer FindScrollViewer(DependencyObject root)
        {
            if (root is ScrollViewer sv) return sv;
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var found = FindScrollViewer(VisualTreeHelper.GetChild(root, i));
                if (found != null) return found;
            }
            return null;
        }

        private static bool IsElementVisibleChain(DependencyObject element)
        {
            for (var cur = element; cur != null; cur = VisualTreeHelper.GetParent(cur))
            {
                if (cur is FrameworkElement fe && fe.Visibility != Visibility.Visible) return false;
            }
            return true;
        }

        private static bool TryGetBoundsInWindow(FrameworkElement element, out double x, out double y, out double w, out double h)
        {
            x = y = w = h = 0;
            if (element == null || Window.Current?.Content == null) return false;
            try
            {
                var p = element.TransformToVisual(Window.Current.Content).TransformPoint(new Windows.Foundation.Point(0, 0));
                x = p.X; y = p.Y; w = element.ActualWidth; h = element.ActualHeight;
                return true;
            }
            catch { return false; }
        }

        private static Image FindPhotoImageInTree(DependencyObject root, Class_ChatMessage msg)
        {
            if (root == null || msg == null) return null;
            if (root is FrameworkElement feCheck && feCheck.Visibility != Visibility.Visible) return null;

            if (root is FrameworkElement fe && fe is not Button && fe.Tag is string tag
                && string.Equals(tag, msg.MessageId, StringComparison.OrdinalIgnoreCase))
            {
                var taggedImage = FindFirstDescendantImage(fe);
                if (taggedImage != null && taggedImage.Source != null && IsElementVisibleChain(taggedImage))
                    return taggedImage;
            }

            if (root is Image image && msg.PhotoImage != null && ReferenceEquals(image.Source, msg.PhotoImage)
                && IsElementVisibleChain(image))
            {
                return image;
            }

            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var found = FindPhotoImageInTree(VisualTreeHelper.GetChild(root, i), msg);
                if (found != null) return found;
            }
            return null;
        }

        private static Image FindFirstDescendantImage(DependencyObject root)
        {
            if (root is Image img) return img;
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var found = FindFirstDescendantImage(VisualTreeHelper.GetChild(root, i));
                if (found != null) return found;
            }
            return null;
        }
    }
}

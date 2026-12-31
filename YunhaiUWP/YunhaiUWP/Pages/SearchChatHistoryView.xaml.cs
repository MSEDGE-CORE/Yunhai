using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;
using YunhaiUWP.Helpers;
using YunhaiUWP.Pages.SharePages;

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace YunhaiUWP.Pages
{
    /// <summary>从全局搜索等入口打开本页时携带的导航参数：指定会话 groupId 与预填搜索框的关键词。</summary>
    public class SearchChatHistoryOpenArgs
    {
        public string GroupId { get; set; }
        public string InitialKeyword { get; set; }
    }

    /// <summary>
    /// 只负责某一个会话（groupId）的内容搜索：
    /// - 文本&文件 Tab：匹配规则与全局搜索聊天内容一致（只匹配正文文本或文件名），结果用 ChatContent 气泡展示；
    /// - 文件 Tab：列出本群全部文件消息，上新下旧；
    /// - 图片 Tab：暂留空。
    /// 点击列表 item 跳转对应聊天页并执行与“引用·定位”相同的定位逻辑。
    /// </summary>
    public sealed partial class SearchChatHistoryView : Page
    {
        private string _groupId = string.Empty;
        private bool _isContactType;
        private string _currentUserId = string.Empty;
        private string _currentUserName = string.Empty;

        private List<Class_ChatMessage> _allMessages = new List<Class_ChatMessage>();
        private Dictionary<string, Class_ChatMessage> _messageById = new Dictionary<string, Class_ChatMessage>(StringComparer.OrdinalIgnoreCase);
        private HashSet<string> _locallyDeletedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, BitmapImage> _userImageMap = new Dictionary<string, BitmapImage>(StringComparer.OrdinalIgnoreCase);
        private Func<string, string, string> _senderNameResolver;

        private DispatcherTimer _searchDebounceTimer;
        private CancellationTokenSource _searchCts;
        private int _searchSeq;
        private int _initSeq;
        private int _focusSeq;
        private bool _suppressSearchTextChanged;
        private bool _isJumping;
        private List<PhotoGridItem> _allPhotoItems = new List<PhotoGridItem>();
        private bool _photosThumbnailsStarted;
        private readonly PhotoGridLayout _photoLayout = new PhotoGridLayout();

        private const double PhotoItemMinWidth = 90;
        private const double PhotoItemMaxWidth = 120;

        // 图片 Tab 共享尺寸源：只更新一次 CellWidth/CellMargin，所有绑定到 Layout.* 的内层 Grid 一起刷新
        private sealed class PhotoGridLayout : INotifyPropertyChanged
        {
            private double _cellWidth = 100;

            public double CellWidth
            {
                get => _cellWidth;
                set
                {
                    if (Math.Abs(_cellWidth - value) < 0.5) return;
                    _cellWidth = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CellWidth)));
                }
            }


            public event PropertyChangedEventHandler PropertyChanged;
        }

        // 包装 Class_ChatMessage，附带共享 Layout 引用，避免污染消息实体本身
        private sealed class PhotoGridItem : INotifyPropertyChanged
        {
            private readonly Class_ChatMessage _message;
            public Class_ChatMessage MessageInternal => _message;
            public PhotoGridLayout Layout { get; }
            public string MessageId => _message?.MessageId;

            public BitmapImage PhotoImage => _message?.PhotoImage;

            public PhotoGridItem(Class_ChatMessage message, PhotoGridLayout layout)
            {
                _message = message;
                Layout = layout;
            }

            public void NotifyPhotoImageChanged() =>
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PhotoImage)));

            public event PropertyChangedEventHandler PropertyChanged;
        }

        public SearchChatHistoryView()
        {
            this.InitializeComponent();
            GridView_Photos.Loaded += (s, e) => UpdatePhotoItemLayout();
            this.Loaded += (s, e) => FocusSearchBox();
            // 用户一旦点击页面内容，取消尚未完成的补焦，避免抢走焦点
            this.PointerPressed += (s, e) => _focusSeq++;
        }

        // 只计算格子尺寸并写入共享 Layout：最少 3 列，单格宽高 90~120 正方形，只改模板内层 Grid
        private void UpdatePhotoItemLayout()
        {
            if (GridView_Photos == null) return;
            double availW = ActualWidth - 16;
            if (availW < 1) return;

            int cols = Math.Max(3, (int)Math.Floor(availW / 108.0 + 0.5));
            double rawW = availW / cols - 4;
            double cellW = Math.Floor(Math.Min(PhotoItemMaxWidth, Math.Max(PhotoItemMinWidth, rawW)));

            _photoLayout.CellWidth = cellW;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);

            string groupId = string.Empty;
            string initialKeyword = string.Empty;

            if (e.Parameter is string s)
            {
                groupId = s;
            }
            else if (e.Parameter is SearchChatHistoryOpenArgs args)
            {
                groupId = args.GroupId ?? string.Empty;
                initialKeyword = args.InitialKeyword ?? string.Empty;
            }

            bool inSheet = this.IsInSheet();
            ApplyLayoutForEnvironment(inSheet);

            // 重置 Tab 回默认“聊天文本&文件”页（防止同实例复用时停留在其他 Tab）
            ResetTabsToSearchText();
            FocusSearchBox();

            _ = InitializeGroupDataAsync(groupId, initialKeyword);
        }

        private void ResetTabsToSearchText()
        {
            if (_sheetTabCommandBar != null)
            {
                foreach (var command in _sheetTabCommandBar.PrimaryCommands)
                {
                    if (command is AppBarToggleButton tb)
                        tb.IsChecked = tb.Name == "Button_TabSearchText";
                }
            }
            Grid_SearchTextPanel.Visibility = Visibility.Visible;
            Grid_PhotosPanel.Visibility = Visibility.Collapsed;
            Grid_FilesPanel.Visibility = Visibility.Collapsed;
            if (this.IsInSheet())
                Sheet.HideTitleBarBackground = true;
        }

        private async Task InitializeGroupDataAsync(string groupId, string initialKeyword)
        {
            int initSeq = ++_initSeq;
            _groupId = groupId ?? string.Empty;
            _ = CloudFileService.EnsureIndexLoadedAsync();

            _searchDebounceTimer?.Stop();
            _searchSeq++;
            try { _searchCts?.Cancel(); } catch { }

            Search_ListView.ItemsSource = null;
            TextBlock_NoSearchResults.Visibility = Visibility.Collapsed;
            FilesPanel_ListView.ItemsSource = null;
            TextBlock_NoFiles.Visibility = Visibility.Collapsed;
            GridView_Photos.ItemsSource = null;
            TextBlock_NoPhotos.Visibility = Visibility.Collapsed;
            _allPhotoItems = new List<PhotoGridItem>();
            _photosThumbnailsStarted = false;

            _allMessages = new List<Class_ChatMessage>();
            _messageById = new Dictionary<string, Class_ChatMessage>(StringComparer.OrdinalIgnoreCase);
            _locallyDeletedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _userImageMap = new Dictionary<string, BitmapImage>(StringComparer.OrdinalIgnoreCase);

            var app = Application.Current as App;
            _currentUserId = app?.CurrentUserInfo?.UserId ?? string.Empty;
            _currentUserName = app?.CurrentUserInfo?.UserName ?? string.Empty;
            var groupInfo = app?.ChatGroupInfo?.FirstOrDefault(x => x.ChatId == _groupId);
            _isContactType = string.Equals(groupInfo?.ChatGroupType, "Contact", StringComparison.OrdinalIgnoreCase);

            if (!string.IsNullOrEmpty(_currentUserId) && app.CurrentUserInfo.UserImage != null)
                _userImageMap[_currentUserId] = app.CurrentUserInfo.UserImage;

            var contactsSnap = new List<LocalContactSearchItem>();
            if (app?.ContactInfoList != null)
            {
                foreach (var c in app.ContactInfoList)
                {
                    if (c == null || string.IsNullOrEmpty(c.ContactId)) continue;
                    if (!_userImageMap.ContainsKey(c.ContactId) && c.ContactImage != null)
                        _userImageMap[c.ContactId] = c.ContactImage;
                    contactsSnap.Add(new LocalContactSearchItem
                    {
                        ContactId = c.ContactId,
                        ContactName = c.ContactName,
                        ContactKeyName = c.ContactKeyName,
                        Remark = c.RemarkForContact,
                        Image = c.ContactImage
                    });
                }
            }
            _senderNameResolver = LocalChatSearchEngine.CreateSenderNameResolver(
                _currentUserId, _currentUserName, contactsSnap,
                uid => NavPage.TryGetCachedUserName(uid, out var un) ? un : null);

            var nav = GetNavPage();
            HashSet<string> deletedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<Class_ChatMessage> raw = nav != null
                ? nav.GetGroupMessagesSnapshotForSearch(_groupId, out deletedIds)
                : new List<Class_ChatMessage>();

            // 内存缓存尚未加载该群时，兜底直接从本机 .dpapi 缓存读取
            if (raw.Count == 0 && !string.IsNullOrEmpty(_currentUserId) && !string.IsNullOrEmpty(_groupId))
            {
                try
                {
                    var loaded = await App.LoadAllChatContentLocallyAsync(_currentUserId, new List<string> { _groupId });
                    if (loaded != null && loaded.TryGetValue(_groupId, out var diskList) && diskList != null)
                        raw = diskList.Where(m => m != null).ToList();
                    foreach (var m in raw)
                    {
                        if (m.MessageStatus == "deleted" && !string.IsNullOrEmpty(m.MessageId))
                            deletedIds.Add(m.MessageId);
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("LoadAllChatContentLocallyAsync error: " + ex);
                }
            }

            if (initSeq != _initSeq) return;

            _locallyDeletedIds = deletedIds ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // 按 MessageId 去重并升序存放，供正文搜索与引用目标查找共用
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var deduped = new List<Class_ChatMessage>();
            foreach (var m in raw)
            {
                if (m == null) continue;
                if (!string.IsNullOrEmpty(m.MessageId) && !seenIds.Add(m.MessageId)) continue;
                deduped.Add(m);
            }
            _allMessages = deduped.OrderBy(m => m.MessageSentUtc).ToList();
            foreach (var m in _allMessages)
            {
                if (!string.IsNullOrEmpty(m.MessageId) && !_messageById.ContainsKey(m.MessageId))
                    _messageById[m.MessageId] = m;
            }

            // 文件 Tab：本群所有文件，上新下旧
            var allFiles = _allMessages
                .Where(m => IsFileMessageForTab(m) && LocalChatSearchEngine.IsMessageVisible(m.MessageStatus, m.MessageId, _groupId, _locallyDeletedIds))
                .OrderByDescending(m => m.MessageSentUtc)
                .ThenByDescending(m => m.MessageId ?? string.Empty, StringComparer.Ordinal)
                .ToList();
            var filesCopies = allFiles.Select(BuildDisplayCopy).ToList();
            FilesPanel_ListView.ItemsSource = filesCopies;
            _ = InitializeFilesDownloadStateAsync(filesCopies);
            TextBlock_NoFiles.Visibility = allFiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            // 图片 Tab：本群所有 Photo 图片消息（口径同聊天页 IsPhotoType），上新下旧
            _allPhotoItems = LocalChatSearchEngine.CollectPhotoMessages(_allMessages, _groupId, _locallyDeletedIds)
                .OrderByDescending(m => m.MessageSentUtc)
                .ThenByDescending(m => m.MessageId ?? string.Empty, StringComparer.Ordinal)
                .Select(m => new PhotoGridItem(BuildDisplayCopy(m), _photoLayout))
                .ToList();
            GridView_Photos.ItemsSource = _allPhotoItems;
            TextBlock_NoPhotos.Visibility = _allPhotoItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (Grid_PhotosPanel.Visibility == Visibility.Visible)
                StartPhotoThumbnailsLoading();

            // 预填全局搜索带入的关键词并立即执行一次文本&文件搜索
            _suppressSearchTextChanged = true;
            try { TextBox_SearchBox.Text = initialKeyword ?? string.Empty; }
            finally { _suppressSearchTextChanged = false; }
            RunSearchNow();
        }

        private static bool IsFileMessageForTab(Class_ChatMessage m)
        {
            if (m == null || m.IsSpacer || m.IsStaged || m.IsFailedHint) return false;
            return m.MessageType == "File" || m.MessageType == "MultiFiles" || m.MessageType == "Voice" || m.MessageType == "MultiPhotos";
        }

        private void ApplyLayoutForEnvironment(bool inSheet)
        {
            if (inSheet)
            {
                Sheet.HideTitleBarBackground = true;
                var cmdBar = BuildSheetTabCommandBar();
                cmdBar.LayoutUpdated -= SheetTabCommandBar_LayoutUpdated;
                cmdBar.LayoutUpdated += SheetTabCommandBar_LayoutUpdated;
                Sheet.SetCustomToolBar(cmdBar);
                CenterSheetTabCommandBar();
            }

        }

        private void SheetTabCommandBar_LayoutUpdated(object sender, object e)
        {
            CenterSheetTabCommandBar();
        }

        private CommandBar _sheetTabCommandBar;

        // 原 XAML 底部注释块的 CommandBar：3 个切换按钮（聊天文本&文件 / 所有图片 / 所有文件）
        private CommandBar BuildSheetTabCommandBar()
        {
            if (_sheetTabCommandBar != null) return _sheetTabCommandBar;

            _sheetTabCommandBar = new CommandBar
            {
                Background = new SolidColorBrush(Windows.UI.Colors.Transparent),
                IsOpen = false,
                DefaultLabelPosition = CommandBarDefaultLabelPosition.Collapsed,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 0)
            };

            string[] glyphs = { "\uE721", "\uE91B", "\uE8B7" };
            string[] names = { "Button_TabSearchText", "Button_TabPhotos", "Button_TabFiles" };
            for (int i = 0; i < glyphs.Length; i++)
            {
                var btn = new AppBarToggleButton
                {
                    Name = names[i],
                    Width = 44,
                    CornerRadius = new CornerRadius(8),
                    Background = new SolidColorBrush(Windows.UI.Colors.Transparent),
                    BorderBrush = new SolidColorBrush(Windows.UI.Colors.Transparent),
                    Icon = new FontIcon
                    {
                        FontFamily = new FontFamily("Segoe Fluent Icons"),
                        Glyph = glyphs[i]
                    }
                };
                btn.Click += Button_Tabs_Click;
                if (i == 0) btn.IsChecked = true;
                _sheetTabCommandBar.PrimaryCommands.Add(btn);
            }

            return _sheetTabCommandBar;
        }

        private void Button_Tabs_Click(object sender, RoutedEventArgs e)
        {
            if (sender is AppBarToggleButton clickedButton)
            {
                foreach (var command in _sheetTabCommandBar.PrimaryCommands)
                {
                    if (command is AppBarToggleButton toggleButton && toggleButton != clickedButton)
                    {
                        toggleButton.IsChecked = false;
                    }
                }
                clickedButton.IsChecked = true;

                bool isTextTab = clickedButton.Name == "Button_TabSearchText";
                bool isPhotosTab = clickedButton.Name == "Button_TabPhotos";
                bool isFilesTab = clickedButton.Name == "Button_TabFiles";


                Grid_SearchTextPanel.Visibility = isTextTab ? Visibility.Visible : Visibility.Collapsed;
                Grid_PhotosPanel.Visibility = isPhotosTab ? Visibility.Visible : Visibility.Collapsed;
                Grid_FilesPanel.Visibility = isFilesTab ? Visibility.Visible : Visibility.Collapsed;

                // 只有 Grid_SearchTextPanel 隐藏 Sheet 标题栏背景，图片/文件面板保持显示标题栏背景
                if (this.IsInSheet())
                    Sheet.HideTitleBarBackground = isTextTab;

                if (isTextTab)
                    FocusSearchBox();
                else if (isPhotosTab)
                    StartPhotoThumbnailsLoading();
            }
        }

        // 进入搜索 Tab 自动聚焦输入框：Low 优先级避开同步栈焦点抢占；
        // Sheet 打开动画约 0.6s，动画期间/结束后分段补焦，直到获得焦点或用户切走 Tab
        private async void FocusSearchBox()
        {
            if (Grid_SearchTextPanel == null || TextBox_SearchBox == null) return;
            int seq = ++_focusSeq;
            await Dispatcher.RunAsync(CoreDispatcherPriority.Low, () => TryFocusSearchBox(seq));
            foreach (int delayMs in new[] { 200, 450, 250 })
            {
                await Task.Delay(delayMs);
                if (seq != _focusSeq) return;
                await Dispatcher.RunAsync(CoreDispatcherPriority.Low, () => TryFocusSearchBox(seq));
                if (TextBox_SearchBox.FocusState != FocusState.Unfocused) return;
            }
        }

        private void TryFocusSearchBox(int seq)
        {
            if (seq != _focusSeq || Grid_SearchTextPanel == null || TextBox_SearchBox == null) return;
            if (Grid_SearchTextPanel.Visibility != Visibility.Visible) return;
            if (TextBox_SearchBox.FocusState != FocusState.Unfocused) return;
            TextBox_SearchBox.Focus(FocusState.Programmatic);
        }

        // 图片 Tab 首次打开时开始批量加载缩略图（并发限制为 3，避免一次性并发下载大量图片）
        private void StartPhotoThumbnailsLoading()
        {
            UpdatePhotoItemLayout();
            if (_photosThumbnailsStarted) return;
            _photosThumbnailsStarted = true;
            _ = LoadPhotoThumbnailsAsync(_allPhotoItems, _initSeq);
        }

        private async Task LoadPhotoThumbnailsAsync(List<PhotoGridItem> items, int initSeq)
        {
            if (items == null || items.Count == 0) return;
            var semaphore = new SemaphoreSlim(3, 3);
            try
            {
                var tasks = items.Select(async item =>
                {
                    await semaphore.WaitAsync();
                    try
                    {
                        if (initSeq != _initSeq || item.PhotoImage != null) return;
                        // 复用 ChatContentView 的本地优先加载逻辑（加载完成后写入内部消息副本的 PhotoImage）
                        await ChatContentView.LoadPhotoImageAsync(GetMessageOf(item));
                        if (Dispatcher.HasThreadAccess) item.NotifyPhotoImageChanged();
                        else await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => item.NotifyPhotoImageChanged());
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine("SearchChatHistoryView photo thumb load error: " + ex.Message);
                    }
                    finally
                    {
                        semaphore.Release();
                    }
                });
                await Task.WhenAll(tasks);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("SearchChatHistoryView LoadPhotoThumbnailsAsync error: " + ex);
            }
        }

        // 外层 SheetCommandBarRightToolBarAreaStackPanel 位于右对齐的 StackPanel 内：
        // 增大 CommandBar 的右侧 Margin 会把 CommandBar 整体向左推，直接算出绝对 Margin.Right 使其居中
        private bool _isCenteringTabCommandBar;

        private void CenterSheetTabCommandBar()
        {
            if (_isCenteringTabCommandBar || _sheetTabCommandBar == null || ActualWidth < 1) return;
            try
            {
                double cmdWidth = _sheetTabCommandBar.ActualWidth;
                if (cmdWidth < 1) return;

                var pos = _sheetTabCommandBar.TransformToVisual(this).TransformPoint(new Windows.Foundation.Point(0, 0));
                double currentCenterX = pos.X + cmdWidth / 2.0;
                double currentRightMargin = _sheetTabCommandBar.Margin.Right;
                // 右对齐 StackPanel 中 C(r) = C(0) - r，先还原出 Margin.Right = 0 时的中心位置再算绝对右侧 Margin
                double centerAtZeroMargin = currentCenterX + currentRightMargin;
                double rightMargin = centerAtZeroMargin - ActualWidth / 2.0;
                if (Math.Abs(currentRightMargin - rightMargin) < 0.5) return;

                _isCenteringTabCommandBar = true;
                var m = _sheetTabCommandBar.Margin;
                _sheetTabCommandBar.Margin = new Thickness(m.Left, m.Top, rightMargin, m.Bottom);
            }
            catch
            {
                // 不在当前可视树中（如 Sheet 已导航离开）时忽略
            }
            finally
            {
                _isCenteringTabCommandBar = false;
            }
        }

        private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (ActualWidth < 1) return;

            CenterSheetTabCommandBar();
            UpdatePhotoItemLayout();
        }

        // ===== 文本&文件搜索（规则与全局搜索聊天内容一致，逐条命中消息用气泡展示） =====

        private void Button_Search_Click(object sender, RoutedEventArgs e)
        {
            RunSearchNow();
        }

        private void TextBox_SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppressSearchTextChanged) return;

            TextBlock_NoSearchResults.Visibility = Visibility.Collapsed;
            _searchDebounceTimer?.Stop();
            _searchSeq++;
            try { _searchCts?.Cancel(); } catch { }

            string keyword = TextBox_SearchBox.Text?.Trim() ?? string.Empty;
            if (keyword.Length == 0)
            {
                Search_ListView.ItemsSource = null;
                return;
            }

            EnsureSearchDebounceTimer();
            _searchDebounceTimer.Start();
        }

        private void TextBox_SearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                RunSearchNow();
                e.Handled = true;
            }
        }

        private void EnsureSearchDebounceTimer()
        {
            if (_searchDebounceTimer != null) return;
            _searchDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(0.5) };
            _searchDebounceTimer.Tick += (s, ev) =>
            {
                _searchDebounceTimer.Stop();
                string keyword = TextBox_SearchBox.Text?.Trim() ?? string.Empty;
                if (keyword.Length > 0) _ = RunSearchAsync(keyword);
            };
        }

        private void RunSearchNow()
        {
            EnsureSearchDebounceTimer();
            _searchDebounceTimer.Stop();
            string keyword = TextBox_SearchBox.Text?.Trim() ?? string.Empty;
            if (keyword.Length == 0)
            {
                _searchSeq++;
                try { _searchCts?.Cancel(); } catch { }
                Search_ListView.ItemsSource = null;
                TextBlock_NoSearchResults.Visibility = Visibility.Collapsed;
                return;
            }
            _ = RunSearchAsync(keyword);
        }

        private async Task RunSearchAsync(string keyword)
        {
            keyword = keyword?.Trim() ?? string.Empty;
            if (keyword.Length == 0 || string.IsNullOrEmpty(_groupId)) return;

            var messagesSnap = _allMessages;
            var deletedSnap = new HashSet<string>(_locallyDeletedIds, StringComparer.OrdinalIgnoreCase);
            string groupId = _groupId;

            _searchCts?.Dispose();
            var cts = new CancellationTokenSource();
            _searchCts = cts;
            int seq = ++_searchSeq;

            try
            {
                var matched = await Task.Run(() =>
                {
                    var list = new List<Class_ChatMessage>();
                    foreach (var m in messagesSnap)
                    {
                        if (m == null || m.IsSpacer || m.IsStaged || m.IsFailedHint) continue;
                        if (!string.IsNullOrEmpty(m.ToChatGroupId) &&
                            !string.Equals(m.ToChatGroupId, groupId, StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (!LocalChatSearchEngine.IsMessageVisible(m.MessageStatus, m.MessageId, groupId, deletedSnap)) continue;
                        if (LocalChatSearchEngine.TryMatchTextOrFile(m.MessageType, m.MessageContentJson, keyword, out _, out _))
                            list.Add(m);
                    }
                    // 最新命中的在前（与文件 Tab 的上新下旧一致）
                    return list.OrderByDescending(m => m.MessageSentUtc)
                               .ThenByDescending(m => m.MessageId ?? string.Empty, StringComparer.Ordinal)
                               .ToList();
                }, cts.Token);

                if (seq != _searchSeq || cts.IsCancellationRequested) return;

                var displayItems = matched.Select(BuildDisplayCopy).ToList();
                Search_ListView.ItemsSource = displayItems;
                TextBlock_NoSearchResults.Visibility = displayItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                //_ = Dispatcher.RunAsync(CoreDispatcherPriority.Low, () => Search_ListView.SelectedIndex = -1);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Debug.WriteLine("SearchChatHistoryView RunSearchAsync error: " + ex);
            }
        }

        // 构造独立的 Class_ChatMessage 展示副本（绝不改动缓存/聊天页共享的实例字段）
        private Class_ChatMessage BuildDisplayCopy(Class_ChatMessage src)
        {
            var copy = new Class_ChatMessage
            {
                MessageId = src.MessageId,
                MessageSentUtc = src.MessageSentUtc,
                FromUserId = src.FromUserId,
                ToChatGroupId = string.IsNullOrEmpty(src.ToChatGroupId) ? _groupId : src.ToChatGroupId,
                MessageType = src.MessageType,
                MessageContentJson = src.MessageContentJson,
                MessageQuoteMessageId = src.MessageQuoteMessageId,
                MessageStatus = src.MessageStatus,
                ReadMembers = src.ReadMembers,
                FromUserNickName = src.FromUserNickName
            };

            string senderName = src.FromUserId;
            try { senderName = _senderNameResolver?.Invoke(src.FromUserId, src.FromUserNickName) ?? src.FromUserId; } catch { }
            copy.IsFromSelf = string.Equals(src.FromUserId, _currentUserId, StringComparison.OrdinalIgnoreCase);
            if (copy.IsFromSelf && !string.IsNullOrEmpty(_currentUserName))
                senderName = _currentUserName;
            copy.SenderName = senderName;
            copy.ShowAvatar = true;
            copy.ShowTime = true;
            // 自己的消息始终显示 DisplayName（不受单聊/群聊影响）；他人按群聊显示
            copy.ShowSenderName = copy.IsFromSelf || (!_isContactType && copy.ShowAvatar);
            copy.DisplayTime = FormatBubbleTime(src.MessageSentUtc);
            if (!string.IsNullOrEmpty(src.FromUserId) && _userImageMap.TryGetValue(src.FromUserId, out var img))
                copy.SenderImage = img;

            switch (src.MessageType)
            {
                case "Text":
                    copy.DisplayContent = src.MessageContentJson ?? string.Empty;
                    break;
                case "DynamicFontSizeText":
                    try
                    {
                        var parts = JsonSerializer.Deserialize<List<Class_DynamicFontSizeText>>(src.MessageContentJson ?? "[]");
                        copy.DisplayContent = parts != null ? string.Join("\n", parts.Select(p => p.Text)) : (src.MessageContentJson ?? string.Empty);
                    }
                    catch { copy.DisplayContent = src.MessageContentJson ?? string.Empty; }
                    break;
                case "Photo":
                    copy.DisplayContent = "[图片]";
                    break;
                case "ChatHistory":
                    var nested = ChatHistoryHelper.Parse(src.MessageContentJson);
                    copy.ChatHistoryTitle = ChatHistoryHelper.BuildTitle(nested, id => _senderNameResolver?.Invoke(id, null) ?? id, src.ToChatGroupId);
                    copy.ChatHistoryPreview = ChatHistoryHelper.BuildPreview(nested, id => _senderNameResolver?.Invoke(id, null) ?? id);
                    copy.DisplayContent = ChatHistoryHelper.DisplayPlaceholder;
                    break;
                default:
                    if (IsFileMessageForTab(src))
                    {
                        var entries = CloudFileService.ParseEntries(src.MessageContentJson);
                        copy.FileEntries = entries ?? new List<Class_FileInMessage>();
                        var first = copy.FileEntries.FirstOrDefault();
                        if (first == null)
                        {
                            copy.FileId = string.Empty;
                            copy.FileName = "[文件]";
                            copy.FileSizeText = string.Empty;
                            copy.FileTypeText = string.Empty;
                            copy.FileIcon = CloudFileService.GetFileIcon(string.Empty, string.Empty);
                        }
                        else
                        {
                            copy.FileId = first.FileId;
                            copy.FileName = copy.FileEntries.Count > 1 ? $"{first.FileName} 等 {copy.FileEntries.Count} 个文件" : first.FileName;
                            copy.FileSizeText = CloudFileService.FormatFileSize(first.FileSize);
                            var ext = CloudFileService.GetExtension(first.FileName, first.FileType);
                            copy.FileTypeText = string.IsNullOrEmpty(ext) ? string.Empty : "." + ext;
                            copy.FileIcon = CloudFileService.GetFileIcon(first.FileName, first.FileType);
                        }
                        copy.DisplayContent = "[" + (src.MessageType ?? "File") + "]";
                    }
                    else
                    {
                        copy.DisplayContent = src.MessageContentJson ?? string.Empty;
                    }
                    break;
            }

            copy.ShowQuote = !string.IsNullOrEmpty(src.MessageQuoteMessageId);
            copy.QuoteDisplayText = copy.ShowQuote ? BuildQuoteDisplayTextForId(src.MessageQuoteMessageId) : string.Empty;

            return copy;
        }

        private string BuildQuoteDisplayTextForId(string quoteMessageId)
        {
            if (string.IsNullOrEmpty(quoteMessageId) || !_messageById.TryGetValue(quoteMessageId, out var target) || target == null)
                return "原消息不可用";

            string sender = target.FromUserId;
            try { sender = _senderNameResolver?.Invoke(target.FromUserId, target.FromUserNickName) ?? target.FromUserId; } catch { }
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

        private static string FormatBubbleTime(long utcSeconds)
        {
            try
            {
                var dt = DateTimeOffset.FromUnixTimeSeconds(utcSeconds).ToLocalTime();
                var now = DateTimeOffset.Now;
                if (dt.Date == now.Date) return dt.ToString("HH:mm");
                if (dt.Date == now.Date.AddDays(-1)) return "昨天 " + dt.ToString("HH:mm");
                return dt.ToString("MM/dd HH:mm");
            }
            catch { return string.Empty; }
        }

        // ===== 文件 Tab 菜单与下载（作用于 FilesPanel_ListView 的展示副本） =====

        // 索引就绪后按 FileId 初始化展示副本的「已下载」状态，口径同 ChatContentView.SetupFileDisplay
        private static async Task InitializeFilesDownloadStateAsync(List<Class_ChatMessage> copies)
        {
            try
            {
                await CloudFileService.EnsureIndexLoadedAsync();
                foreach (var copy in copies)
                {
                    if (copy == null || string.IsNullOrEmpty(copy.FileId)) continue;
                    copy.IsFileDownloaded = CloudFileService.HasDownloadRecord(copy.FileId);
                }
            }
            catch (Exception ex) { Debug.WriteLine("InitializeFilesDownloadStateAsync error: " + ex); }
        }

        private Class_ChatMessage FindFilesDisplayCopy(string messageId)
        {
            if (string.IsNullOrEmpty(messageId)) return null;
            if (FilesPanel_ListView?.ItemsSource is IEnumerable<Class_ChatMessage> items)
                return items.FirstOrDefault(m => m != null && string.Equals(m.MessageId, messageId, StringComparison.OrdinalIgnoreCase));
            return null;
        }

        private static string GetFirstFileId(Class_ChatMessage msg)
        {
            if (msg == null) return null;
            var entries = msg.FileEntries;
            if (entries == null || entries.Count == 0)
                entries = CloudFileService.ParseEntries(msg.MessageContentJson);
            return entries?.FirstOrDefault()?.FileId;
        }

        // 左键 Flyout / 右键 ContextFlyout 打开时校准副本状态并清除列表选中态
        private void FilesMenuFlyout_Opening(object sender, object e)
        {
            try
            {
                //FilesPanel_ListView.SelectedIndex = -1;
                if (!(sender is MenuFlyout menu)) return;
                string msgId = null;
                foreach (var item in menu.Items)
                {
                    if (item is MenuFlyoutItem mfi && mfi.Tag is string tag && !string.IsNullOrEmpty(tag))
                    {
                        msgId = tag;
                        break;
                    }
                }
                if (string.IsNullOrEmpty(msgId) && menu.Target is FrameworkElement targetEl)
                    msgId = targetEl.Tag as string ?? (targetEl.DataContext as Class_ChatMessage)?.MessageId;
                var msg = FindFilesDisplayCopy(msgId);
                var fileId = GetFirstFileId(msg);
                if (!string.IsNullOrEmpty(fileId))
                    msg.IsFileDownloaded = CloudFileService.HasDownloadRecord(fileId);
            }
            catch (Exception ex) { Debug.WriteLine("FilesMenuFlyout_Opening error: " + ex); }
        }

        // 文件 Tab 菜单动作（与 ChatContentView.Button_FileBubble_Click 对齐，操作展示副本）
        private async void Button_FileBubble_Click(object sender, RoutedEventArgs e)
        {
            Class_ChatMessage msg = null;
            try
            {
                string action = (sender as MenuFlyoutItem)?.Text;
                var msgId = (sender as FrameworkElement)?.Tag as string;
                msg = FindFilesDisplayCopy(msgId);
                if (msg == null) return;

                if (action == "另存为")
                {
                    await FileSaveAsHelper.SaveAsync(msg);
                    // 另存为无缓存时会回补缓存，同步刷新本副本的「已下载」状态
                    var savedFileId = GetFirstFileId(msg);
                    if (!string.IsNullOrEmpty(savedFileId))
                        msg.IsFileDownloaded = CloudFileService.HasDownloadRecord(savedFileId);
                    return;
                }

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
            catch (Exception ex) { Debug.WriteLine("SearchChatHistoryView.Button_FileBubble_Click error: " + ex); }
            finally { if (msg != null) msg.IsDownloading = false; }
        }

        // 文件 Tab 右键「复制」：优先复制本地文件（图片附带位图），无本地副本时回退占位文本
        private async void MenuFlyout_Copy_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var msgId = (sender as MenuFlyoutItem)?.Tag as string;
                var msg = FindFilesDisplayCopy(msgId);
                if (msg == null) return;

                var entries = msg.FileEntries;
                if (entries == null || entries.Count == 0)
                    entries = CloudFileService.ParseEntries(msg.MessageContentJson);
                var entry = entries?.FirstOrDefault();
                var fileId = entry?.FileId;
                if (!string.IsNullOrEmpty(fileId))
                {
                    var file = CloudFileService.GetLocalFile(fileId) ?? await CloudFileService.GetDownloadedFileAsync(fileId);
                    if (file != null)
                    {
                        var dp = new DataPackage();
                        dp.SetStorageItems(new IStorageItem[] { file });
                        if (CloudFileService.IsImageFile(file.Name, entry?.FileType))
                        {
                            try { dp.SetBitmap(RandomAccessStreamReference.CreateFromFile(file)); } catch { }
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
            catch (Exception ex) { Debug.WriteLine("SearchChatHistoryView.MenuFlyout_Copy_Click error: " + ex); }
        }

        // ===== 点击跳转定位（复用 ChatContentView 与“引用·定位”相同逻辑） =====

        private void Search_ListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is Class_ChatMessage msg && !string.IsNullOrEmpty(msg.MessageId))
            {
                if (msg.MessageType == "ChatHistory" && Sheet.IsInSheet())
                {
                    var nested = ChatHistoryHelper.Parse(msg.MessageContentJson);
                    if (nested.Count > 0)
                    {
                        Sheet.Navigate(typeof(CombinedChatContentView), new CombinedChatContentViewArgs
                        {
                            Title = msg.ChatHistoryTitle,
                            Messages = nested,
                            Depth = 0
                        }, new SlideNavigationTransitionInfo { Effect = SlideNavigationTransitionEffect.FromRight });
                        return;
                    }
                }
                _ = JumpToMessageAsync(msg.MessageId);
            }

            /*_ = Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
            {
                //if (!ReferenceEquals(sender, FilesPanel_ListView)) Search_ListView.SelectedIndex = -1;
                //if (!ReferenceEquals(sender, Search_ListView)) FilesPanel_ListView.SelectedIndex = -1;
            });*/
        }

        private static Class_ChatMessage GetMessageOf(PhotoGridItem item) => item?.MessageInternal;

        private void GridView_Photos_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is PhotoGridItem item)
            {
                _ = OpenPhotoPreviewFromGridAsync(item);
            }
            _ = Dispatcher.RunAsync(CoreDispatcherPriority.Low, () => GridView_Photos.SelectedIndex = -1);
        }

        // 图片 Tab 单击：按默认预览方式打开（主窗口走 PhotoPreviewPage + ConnectedAnimation，新窗口/系统同理）；
        // 右键菜单“定位到此消息”仍保留原 JumpToMessageAsync 跳转逻辑。
        private async Task OpenPhotoPreviewFromGridAsync(PhotoGridItem clickedItem)
        {
            try
            {
                if (clickedItem == null || string.IsNullOrEmpty(clickedItem.MessageId)) return;
                var nav = GetNavPage();
                if (nav == null)
                {
                    // Trace.WriteLine("[PhotoPreview] [SearchGrid] nav is null");
                    return;
                }

                int startIndex = _allPhotoItems.FindIndex(p => p != null && string.Equals(p.MessageId, clickedItem.MessageId, StringComparison.OrdinalIgnoreCase));
                if (startIndex < 0)
                {
                    // Trace.WriteLine("[PhotoPreview] [SearchGrid] clicked item not found in _allPhotoItems");
                    return;
                }

                // 点击时重新识别本地文件是否已被手动删除；缺失则重新下载并等待完成后再打开预览
                var clickedMessage = clickedItem.MessageInternal;
                if (clickedMessage == null) return;
                bool ready = await PhotoCacheHelper.LoadPhotoAsync(clickedMessage, PhotoLoadMode.EnsureForOpen);
                if (!ready || clickedMessage.PhotoImage == null) return;
                clickedItem.NotifyPhotoImageChanged();
                GridView_Photos.UpdateLayout();

                var photos = _allPhotoItems.Where(p => p?.MessageInternal != null).Select(p => p.MessageInternal).ToList();
                if (startIndex >= photos.Count) startIndex = 0;

                var container = GridView_Photos.ContainerFromItem(clickedItem) as DependencyObject;
                Image sourceImage = container != null ? FindFirstVisibleImage(container) : null;
                // Trace.WriteLine($"[PhotoPreview] [SearchGrid] click msgId={clickedItem.MessageId}, startIndex={startIndex}, total={photos.Count}, sourceFound={sourceImage != null}, sourceSize={sourceImage?.ActualWidth ?? 0:F0}x{sourceImage?.ActualHeight ?? 0:F0}");
                FrameworkElement animationSource = (FrameworkElement)sourceImage ?? container as FrameworkElement;
                if (animationSource == null) return;

                await nav.ShowPhotoPreviewAsync(animationSource, photos, startIndex, ResolvePhotoGridImageAsync);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("OpenPhotoPreviewFromGridAsync error: " + ex);
            }
        }

        // 返回动画目标：把对应图片格子滚到完整可见且位置稳定后，返回它的 Image；不可达时返回 null 安全跳过动画
        private async Task<Image> ResolvePhotoGridImageAsync(string messageId)
        {
            if (string.IsNullOrEmpty(messageId)) return null;
            var item = _allPhotoItems.FirstOrDefault(p => p != null && string.Equals(p.MessageId, messageId, StringComparison.OrdinalIgnoreCase));
            if (item == null || Grid_PhotosPanel.Visibility != Visibility.Visible)
            {
                // Trace.WriteLine($"[PhotoPreview] ResolvePhotoGridImage abort: itemNull={item == null}, panelVis={Grid_PhotosPanel.Visibility}, id={messageId}");
                return null;
            }

            if (item.MessageInternal != null)
            {
                if (!PhotoCacheHelper.IsPhotoAvailableLocally(item.MessageInternal))
                {
                    // 返回动画目标只读缓存，缺失说明本地文件已被删除，不再触发下载，直接跳过动画
                    item.MessageInternal.PhotoImage = null;
                    item.NotifyPhotoImageChanged();
                    return null;
                }
                if (item.PhotoImage == null)
                {
                    try
                    {
                        await PhotoCacheHelper.LoadPhotoAsync(item.MessageInternal, PhotoLoadMode.CacheOnly);
                        item.NotifyPhotoImageChanged();
                    }
                    catch (Exception ex) { /* Trace.WriteLine("[PhotoPreview] ResolvePhotoGridImage load error: " + ex.Message); */ }
                }
            }
            if (item.PhotoImage == null) return null;

            // 预览页横滑时可能已把共享消息的 PhotoImage 重新下载解码（例如本地文件曾被删除），
            // 格子这里的 PhotoImage 是计算属性，不通知绑定则模板里的 Image.Source 仍是旧 null，动画目标找不到
            item.NotifyPhotoImageChanged();
            GridView_Photos.UpdateLayout();

            var sv = FindDescendant<ScrollViewer>(GridView_Photos);
            Windows.Foundation.Point? lastPos = null;
            double lastIy = 0, lastIh = 0, lastSvy = 0, lastSvh = 0;

            for (int attempt = 0; attempt < 40; attempt++)
            {
                GridView_Photos.UpdateLayout();
                var container = GridView_Photos.ContainerFromItem(item) as DependencyObject;
                var image = container != null ? FindFirstVisibleImage(container) : null;

                double svx = 0, svy = 0;
                bool hasSvBounds = sv != null && sv.ActualHeight > 10
                    && TryGetWindowPoint(sv, out svx, out svy);

                if (image != null && image.Source != null && image.ActualWidth > 2 && image.ActualHeight > 2
                    && TryGetWindowPoint(image, out double ix, out double iy))
                {
                    double iw = image.ActualWidth, ih = image.ActualHeight;
                    lastIy = iy; lastIh = ih; lastSvy = hasSvBounds ? svy : 0; lastSvh = hasSvBounds ? sv.ActualHeight : 0;

                    // ScrollViewer 顶边 svy 本身已在顶部栏下方（如 svy=60），GridView 原生 Padding 60 正好让首行落在 svy+60；
                    // 可见区判断按 ScrollViewer 自身视口上下边界即可，不要重复叠加 64px 顶栏偏移（否则首行永远差几像素不达标）。
                    double topBound = hasSvBounds ? svy + 2 : 0;
                    double bottomBound = hasSvBounds ? svy + sv.ActualHeight - 2 : double.MaxValue;
                    double minTop = topBound + 4;
                    double maxBottom = bottomBound - 8;
                    // 目标图像高于可见区时无法完整落入；按与可见区的有效交集判定，
                    // 避免上下边界互相冲突来回滚动、或顶部被顶栏挡住且已到滚动极限时超时返回 null 变成无动画。
                    bool tallerThanViewport = hasSvBounds && ih > (bottomBound - topBound + 2);
                    bool fullyVisible;
                    if (!hasSvBounds)
                    {
                        fullyVisible = true;
                    }
                    else if (tallerThanViewport)
                    {
                        double overlap = Math.Max(0, Math.Min(iy + ih, bottomBound) - Math.Max(iy, topBound));
                        fullyVisible = overlap >= Math.Min(ih, bottomBound - topBound) * 0.6;
                    }
                    else
                    {
                        fullyVisible = iy >= topBound - 1 && iy + ih <= bottomBound + 1;
                    }

                    if (fullyVisible)
                    {
                        if (lastPos.HasValue && Math.Abs(lastPos.Value.X - ix) < 0.5 && Math.Abs(lastPos.Value.Y - iy) < 0.5)
                            return image;

                        lastPos = new Windows.Foundation.Point(ix, iy);
                        await Task.Delay(40);
                        continue;
                    }

                    lastPos = null;
                    // 关键修复：不再每 30ms 反复 ScrollIntoView（既会被判定“已可见”而不动，也会不断重启平滑滚动动画）。
                    // 直接对内部 ScrollViewer 做无动画 ChangeView，把格子精确移到可见清晰区。
                    if (hasSvBounds)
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
                            {
                                sv.ChangeView(null, newOffset, null, true);
                            }
                            else
                            {
                                // 已到滚动极限（如首行处 VerticalOffset=0），不再重复发无效 ChangeView，下一帧确认位置稳定后返回
                                lastPos = new Windows.Foundation.Point(ix, iy);
                            }
                        }
                    }
                    else
                    {
                        GridView_Photos.ScrollIntoView(item, ScrollIntoViewAlignment.Leading);
                    }
                }
                else
                {
                    lastPos = null;
                    if (container == null)
                    {
                        // 虚拟化容器尚未实例化时才用 ScrollIntoView 把它拉出来
                        GridView_Photos.ScrollIntoView(item);
                    }
                }
                await Task.Delay(40);
            }

            // Trace.WriteLine($"[PhotoPreview] ResolvePhotoGridImage timeout id={messageId}, hasSv={sv != null}, iy={lastIy:F1}, ih={lastIh:F1}, svy={lastSvy:F1}, svh={lastSvh:F1}");
            return null;
        }

        private static Image FindFirstVisibleImage(DependencyObject root)
        {
            if (root == null) return null;
            if (root is FrameworkElement fe && fe.Visibility != Visibility.Visible) return null;
            if (root is Image image) return image;
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var found = FindFirstVisibleImage(VisualTreeHelper.GetChild(root, i));
                if (found != null) return found;
            }
            return null;
        }

        private static T FindDescendant<T>(DependencyObject root) where T : DependencyObject
        {
            if (root == null) return null;
            if (root is T match) return match;
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var found = FindDescendant<T>(VisualTreeHelper.GetChild(root, i));
                if (found != null) return found;
            }
            return null;
        }

        private static bool TryGetWindowPoint(FrameworkElement element, out double x, out double y)
        {
            x = y = 0;
            if (element == null || Window.Current?.Content == null) return false;
            try
            {
                var p = element.TransformToVisual(Window.Current.Content).TransformPoint(new Windows.Foundation.Point(0, 0));
                x = p.X; y = p.Y;
                return true;
            }
            catch { return false; }
        }

        private void PhotoMenu_Locate_Click(object sender, RoutedEventArgs e)
        {
            string messageId = (sender as MenuFlyoutItem)?.Tag as string;
            if (string.IsNullOrEmpty(messageId) && sender is FrameworkElement fe)
            {
                // 兜底：通过 MenuFlyout.Target（ContextFlyout 依附的元素）的 DataContext / Tag 取消息
                var flyout = (fe as MenuFlyoutItem)?.Parent as MenuFlyout;
                if (flyout?.Target is FrameworkElement targetEl)
                {
                    messageId = (targetEl.DataContext as PhotoGridItem)?.MessageId
                        ?? (targetEl.DataContext as Class_ChatMessage)?.MessageId
                        ?? targetEl.Tag as string
                        ?? messageId;
                }
            }
            if (!string.IsNullOrEmpty(messageId))
                _ = JumpToMessageAsync(messageId);

            _ = Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
            {
                GridView_Photos.SelectedIndex = -1;
                //FilesPanel_ListView.SelectedIndex = -1;
            });
        }

        private async Task JumpToMessageAsync(string messageId)
        {
            if (_isJumping || string.IsNullOrEmpty(messageId) || string.IsNullOrEmpty(_groupId)) return;
            _isJumping = true;
            try
            {
                var nav = GetNavPage();
                Task closeTask = this.IsInSheet() ? Sheet.Close() : Task.CompletedTask;

                if (nav != null)
                    await nav.OpenChatAndLocateMessageAsync(_groupId, messageId);

                await closeTask;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("SearchChatHistoryView JumpToMessageAsync error: " + ex);
            }
            finally
            {
                _isJumping = false;
            }
        }

        private NavPage GetNavPage()
        {
            var rootFrame = Window.Current?.Content as Frame;
            var mainPage = rootFrame?.Content as MainPage;
            var mainFrame = mainPage?.FindName("MainFrame") as Frame;
            return mainFrame?.Content as NavPage;
        }
    }
}

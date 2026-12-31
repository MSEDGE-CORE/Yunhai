using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;
using YunhaiUWP.Helpers;
using YunhaiUWP.Pages;
using Windows.UI.Xaml.Input;

#nullable enable

namespace YunhaiUWP.FluentSheet
{
    /// <summary>Serializable snapshot of one photo for the standalone photo window.</summary>
    public sealed class PhotoWindowSeed
    {
        public string MessageId { get; set; } = string.Empty;
        public string MessageContentJson { get; set; } = string.Empty;
        public StorageFile? StagedLocalFile { get; set; }
        public StorageFile? LocalFile { get; set; }
        public byte[]? ImageBytes { get; set; }
    }

    /// <summary>Data passed from the in-app preview to the detached window.</summary>
    public sealed class PhotoWindowLaunchArgs
    {
        public int StartIndex { get; set; }
        public List<PhotoWindowSeed> Items { get; } = new List<PhotoWindowSeed>();
    }

    /// <summary>One item displayed in the detached window's FlipView.</summary>
    public sealed class PhotoWindowItem : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        private BitmapImage? _source;

        public PhotoWindowSeed Seed { get; set; } = new PhotoWindowSeed();

        public BitmapImage? Source
        {
            get => _source;
            set
            {
                if (ReferenceEquals(_source, value)) return;
                _source = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Source)));
            }
        }

        public bool IsLoading { get; set; }
        public bool LoadingWithDownload { get; set; }
        public bool AllowDownloadRequested { get; set; }
    }

    /// <summary>
    /// 独立窗口中的图片查看页：在当前窗口之外用新的 CoreApplicationView 显示照片，
    /// 支持缩放拖动、左右翻页、Esc/向下滑动关闭。
    /// </summary>
    public sealed partial class PhotoWindowPage : Page
    {
        private const int FirstPhotoIndex = 2;

        private readonly ObservableCollection<PhotoWindowItem> _items = new ObservableCollection<PhotoWindowItem>();
        private int _startIndex = FirstPhotoIndex;
        private int _currentIndex = FirstPhotoIndex;
        private bool _argsApplied;
        private bool _isSyncingSelection;

        private PhotoWindowItem? CurrentItem =>
            _currentIndex >= FirstPhotoIndex && _currentIndex < _items.Count
                ? _items[_currentIndex]
                : null;

        private bool IsDarkBackgroundNow
        {
            get
            {
                var requested = this.RequestedTheme;
                if (requested == ElementTheme.Dark) return true;
                if (requested == ElementTheme.Light) return false;
                return this.ActualTheme == ElementTheme.Dark;
            }
        }

        public PhotoWindowPage()
        {
            this.InitializeComponent();
            PhotoFlipView.ItemsSource = _items;
            Loaded += PhotoWindowPage_Loaded;
            Unloaded += PhotoWindowPage_Unloaded;
        }

        public PhotoWindowPage(PhotoWindowLaunchArgs args) : this()
        {
            ApplyArgs(args);
        }

        private void ApplyArgs(PhotoWindowLaunchArgs? args)
        {
            if (_argsApplied || args == null || args.Items.Count == 0) return;
            _argsApplied = true;

            for (int p = 0; p < FirstPhotoIndex; p++)
            {
                _items.Add(new PhotoWindowItem { Source = PhotoPlaceholderImage.Create() });
            }
            foreach (var seed in args.Items)
            {
                _items.Add(new PhotoWindowItem { Seed = seed });
            }
            _startIndex = Math.Clamp(args.StartIndex, 0, args.Items.Count - 1) + FirstPhotoIndex;
            _currentIndex = _startIndex;
        }

        private void SetupTitleBar()
        {
            try
            {
                var coreTitleBar = CoreApplication.GetCurrentView().TitleBar;
                if (coreTitleBar != null)
                {
                    coreTitleBar.ExtendViewIntoTitleBar = true;
                }

                // 每次进入新窗口按 General 中设定的预览默认背景主题应用；菜单切换仅作用于本次窗口，不写入设置
                this.RequestedTheme = GeneralSettings.PhotoPreviewElementTheme;
                this.ActualThemeChanged += PhotoWindowPage_ActualThemeChanged;
                ApplyTitleBarTheme(this);
                UpdateBackgroundMenuText();

                Window.Current.SetTitleBar(AppTitleBar);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("PhotoWindowPage.SetupTitleBar error: " + ex);
            }
        }

        private void PhotoWindowPage_ActualThemeChanged(FrameworkElement sender, object args)
        {
            ApplyTitleBarTheme(sender);
            UpdateBackgroundMenuText();
        }

        private static void ApplyTitleBarTheme(FrameworkElement root)
        {
            try
            {
                var titleBar = ApplicationView.GetForCurrentView().TitleBar;
                if (titleBar == null) return;

                titleBar.ButtonBackgroundColor = Colors.Transparent;
                titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;

                bool isLight = root.ActualTheme != ElementTheme.Dark;
                if (isLight)
                {
                    titleBar.ButtonForegroundColor = Colors.Black;
                    titleBar.ButtonHoverForegroundColor = Colors.Black;
                    titleBar.ButtonPressedForegroundColor = Colors.Black;
                    titleBar.ButtonInactiveForegroundColor = Colors.Gray;
                    titleBar.ButtonHoverBackgroundColor = Colors.White;
                    titleBar.ButtonPressedBackgroundColor = Colors.LightGray;
                }
                else
                {
                    titleBar.ButtonForegroundColor = Colors.White;
                    titleBar.ButtonHoverForegroundColor = Colors.White;
                    titleBar.ButtonPressedForegroundColor = Colors.White;
                    titleBar.ButtonInactiveForegroundColor = Colors.DarkGray;
                    titleBar.ButtonHoverBackgroundColor = Colors.Black;
                    titleBar.ButtonPressedBackgroundColor = Colors.Gray;
                }
            }
            catch { }
        }

        public static async Task<bool> OpenAsync(PhotoWindowLaunchArgs args)
        {
            if (args == null || args.Items.Count == 0) return false;

            try
            {
                int mainViewId = ApplicationView.GetForCurrentView().Id;
                var newView = CoreApplication.CreateNewView();
                int newViewId = 0;
                int appViewId = 0;

                await newView.Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    // CsWinRT 2.x 的 ASTA 调用控制只识别 Windows.System.DispatcherQueueSynchronizationContext；
                    // 装自定义 CoreDispatcherSynchronizationContext 会导致 WinRT 调用被拦截抛 0x80070057。
                    var queue = DispatcherQueue.GetForCurrentThread();
                    if (queue != null)
                    {
                        SynchronizationContext.SetSynchronizationContext(
                            new DispatcherQueueSynchronizationContext(queue));
                    }

                    var frame = new Frame();
                    try { frame.Navigate(typeof(PhotoWindowPage), args); }
                    catch (Exception navEx) { Trace.WriteLine("[PhotoWindow] OpenAsync navigate error: " + navEx); }
                    Window.Current.Content = frame;
                    // 必须先激活新窗口，再取视图 Id；否则未激活视图可能拿到主视图 Id 或 0。
                    Window.Current.Activate();

                    var applicationView = ApplicationView.GetForCurrentView();
                    appViewId = applicationView.Id;
                    try
                    {
                        var coreWindow = CoreWindow.GetForCurrentThread();
                        if (coreWindow != null)
                            newViewId = ApplicationView.GetApplicationViewIdForWindow(coreWindow);
                    }
                    catch (Exception idEx)
                    {
                        Trace.WriteLine("[PhotoWindow] GetApplicationViewIdForWindow error: " + idEx);
                    }
                    if (newViewId == 0) newViewId = appViewId;
                    applicationView.Title = "照片";
                    // 用户点 X 关闭独立窗口时，显式结束新视图的消息循环，避免内容被并回主窗口。
                    applicationView.Consolidated += (view, e) =>
                    {
                        try { CoreWindow.GetForCurrentThread()?.Close(); } catch { }
                    };
                    Trace.WriteLine("[PhotoWindow] OpenAsync newViewId=" + newViewId
                        + ", appViewId=" + appViewId + ", mainViewId=" + mainViewId);
                });

                // 注意：ApplicationView.Id 允许为负数（本机主视图 -1312565、新视图 -1902155），
                // 不能按 <= 0 判无效；0 只是尚未取到 Id 的哨兵值。
                if (newViewId == 0 || newViewId == mainViewId)
                {
                    Trace.WriteLine("[PhotoWindow] OpenAsync invalid newViewId=" + newViewId
                        + ", mainViewId=" + mainViewId);
                    await CloseNewViewAsync(newView);
                    return false;
                }

                // TryShowAsStandaloneAsync 只能在主 ASTA 线程调用；不要在两次尝试之间 await Task.Delay，
                // 否则续体会落到线程池而失去 ASTA 上下文。
                bool shown = await ApplicationViewSwitcher.TryShowAsStandaloneAsync(newViewId);
                if (!shown && appViewId != 0 && appViewId != newViewId && appViewId != mainViewId)
                    shown = await ApplicationViewSwitcher.TryShowAsStandaloneAsync(appViewId, ViewSizePreference.Default);
                if (!shown)
                    shown = await ApplicationViewSwitcher.TryShowAsStandaloneAsync(newViewId, ViewSizePreference.Default);
                Trace.WriteLine("[PhotoWindow] OpenAsync TryShowAsStandaloneAsync(" + newViewId
                    + ", appViewId=" + appViewId + ")=" + shown);
                if (!shown)
                {
                    await CloseNewViewAsync(newView);
                }
                return shown;
            }
            catch (Exception ex)
            {
                Trace.WriteLine("[PhotoWindow] OpenAsync error: " + ex);
                return false;
            }
        }

        private static async Task CloseNewViewAsync(CoreApplicationView newView)
        {
            try
            {
                if (newView?.Dispatcher != null)
                {
                    await newView.Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                    {
                        try { Window.Current?.Close(); } catch { }
                    });
                }
            }
            catch { }
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            ApplyArgs(e.Parameter as PhotoWindowLaunchArgs);
        }

        private void PhotoWindowPage_Loaded(object sender, RoutedEventArgs e)
        {
            EnsureViewSynchronizationContext();
            SetupTitleBar();

            // 标题栏返回按钮在这个独立窗口中无意义，隐藏之。
            try
            {
                SystemNavigationManager.GetForCurrentView().AppViewBackButtonVisibility = AppViewBackButtonVisibility.Collapsed;
                if (Window.Current.CoreWindow?.Dispatcher != null)
                {
                    Window.Current.CoreWindow.Dispatcher.AcceleratorKeyActivated += CoreDispatcher_AcceleratorKeyActivated;
                }
            }
            catch { }

            // 隐藏 FlipView 原生左右按钮（模板可能在首次布局后生成，需要持续监听）。
            PhotoFlipView.ApplyTemplate();
            HideNativeFlipViewButtons();
            PhotoFlipView.LayoutUpdated += PhotoFlipView_LayoutUpdated;

            // FlipView 在 Loaded 后设置选中项，确保容器真正生成并显示照片。
            if (_items.Count > FirstPhotoIndex)
            {
                int index = Math.Clamp(_startIndex, FirstPhotoIndex, _items.Count - 1);
                _currentIndex = index;
                _isSyncingSelection = true;
                try
                {
                    PhotoFlipView.SelectedIndex = index;
                }
                finally
                {
                    _isSyncingSelection = false;
                }
                PhotoFlipView.UpdateLayout();
                _ = EnsureItemLoadedAsync(_items[index]);
                PreloadNeighbors(index);
                RefreshVisiblePhotoView(index);
            }
            // 已经在独立窗口中，「在新窗口中打开」无意义，隐藏之。
            if (MenuButton_OpenInNewWindow != null)
                MenuButton_OpenInNewWindow.Visibility = Visibility.Collapsed;
            UpdateToolbarActions();
        }

        private bool _nativeFlipButtonsHidden;

        /// <summary>
        /// 独立视图的 UI 线程没有安装 CoreDispatcherSynchronizationContext 时，
        /// await 之后的续体会落到线程池，导致 BitmapImage 等 UI 对象构造抛 0x8001010E。
        /// 在页面自己的 UI 线程（非主视图 ASTA 调用链）上补装本视图的上下文。
        /// </summary>
        private CoreDispatcher? _viewDispatcher;
        private DispatcherTimer? _copyResetTimer;

        private void EnsureViewSynchronizationContext()
        {
            try
            {
                _viewDispatcher = CoreWindow.GetForCurrentThread()?.Dispatcher;
                // CsWinRT 2.x 对 CreateNewView 创建的次级视图不会安装 SynchronizationContext，
                // 且 ASTA 调用控制只识别 Windows.System.DispatcherQueueSynchronizationContext
                // （主窗口默认就是它）。装 CoreDispatcherSynchronizationContext 会导致
                // PhotoFlipView.SelectedIndex 等 WinRT 调用被拦截并抛 0x80070057。
                var queue = DispatcherQueue.GetForCurrentThread();
                if (queue != null)
                {
                    // 无条件覆盖，防止 OpenAsync 或其他地方残留不被 CsWinRT 识别的旧上下文。
                    SynchronizationContext.SetSynchronizationContext(
                        new DispatcherQueueSynchronizationContext(queue));
                }
                Trace.WriteLine("[PhotoWindow] Loaded syncCtx=" + (SynchronizationContext.Current?.GetType().Name ?? "null")
                    + ", hasDispatcher=" + (_viewDispatcher != null));
            }
            catch (Exception ex)
            {
                Trace.WriteLine("[PhotoWindow] EnsureViewSynchronizationContext error: " + ex);
            }
        }

        private async Task RunOnViewUiThreadAsync(Func<Task> action)
        {
            var dispatcher = _viewDispatcher;
            if (dispatcher == null || dispatcher.HasThreadAccess)
            {
                await action();
                return;
            }

            var tcs = new TaskCompletionSource<bool>();
            async Task RunCoreAsync()
            {
                try { await action(); tcs.TrySetResult(true); }
                catch (Exception ex) { tcs.TrySetException(ex); }
            }

            // RunAsync 回调必须保持同步（非 async），否则 CsWinRT 会在异步回调返回时清掉
            // 次级视图的 SynchronizationContext，后续 await 又落回线程池。
            await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                var queue = DispatcherQueue.GetForCurrentThread();
                if (queue != null)
                {
                    SynchronizationContext.SetSynchronizationContext(
                        new DispatcherQueueSynchronizationContext(queue));
                }
                _ = RunCoreAsync();
            });
            await tcs.Task;
        }

        private void PhotoFlipView_LayoutUpdated(object sender, object e)
        {
            if (!_nativeFlipButtonsHidden)
            {
                HideNativeFlipViewButtons();
            }
        }

        private void HideNativeFlipViewButtons()
        {
            var buttons = new List<ButtonBase>();
            CollectFlipViewChromeButtons(PhotoFlipView, buttons);
            if (buttons.Count == 0) return;

            foreach (var button in buttons)
            {
                button.Visibility = Visibility.Collapsed;
                button.Width = 0;
                button.Height = 0;
                button.MinWidth = 0;
                button.MinHeight = 0;
                button.Opacity = 0;
                button.IsHitTestVisible = false;
                button.IsTabStop = false;
            }
            _nativeFlipButtonsHidden = true;
        }

        private static void CollectFlipViewChromeButtons(DependencyObject root, List<ButtonBase> results)
        {
            if (root == null) return;

            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is PhotoView) continue;
                if (child is ButtonBase button)
                {
                    results.Add(button);
                }
                CollectFlipViewChromeButtons(child, results);
            }
        }

        private void RefreshVisiblePhotoView(int index)
        {
            if (index < FirstPhotoIndex || index >= _items.Count) return;
            if (PhotoFlipView.ContainerFromIndex(index) is DependencyObject container)
            {
                var view = FindDescendant<PhotoView>(container);
                view?.RefreshPhoto();
            }
        }

        private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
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

        private void PhotoWindowPage_Unloaded(object sender, RoutedEventArgs e)
        {
            this.ActualThemeChanged -= PhotoWindowPage_ActualThemeChanged;
            PhotoFlipView.LayoutUpdated -= PhotoFlipView_LayoutUpdated;
            _copyResetTimer?.Stop();
            if (Button_Copy != null) Button_Copy.IsChecked = false;
            try
            {
                if (Window.Current.CoreWindow?.Dispatcher != null)
                {
                    Window.Current.CoreWindow.Dispatcher.AcceleratorKeyActivated -= CoreDispatcher_AcceleratorKeyActivated;
                }
            }
            catch { }
        }

        /// <summary>
        /// 用 AcceleratorKeyActivated（隧道路由，早于 XAML 控件）统一处理窗口按键，
        /// 避免 FlipView 自己再响应左右键导致一次按键翻两张。
        /// </summary>
        private void CoreDispatcher_AcceleratorKeyActivated(Windows.UI.Core.CoreDispatcher sender, Windows.UI.Core.AcceleratorKeyEventArgs args)
        {
            if (args.Handled) return;
            if (!args.EventType.ToString().Contains("KeyDown")) return;

            switch (args.VirtualKey)
            {
                case VirtualKey.Escape:
                    CloseWindow();
                    args.Handled = true;
                    break;
                case VirtualKey.Space:
                    // 工具栏按钮聚焦时把空格留给按钮本身，避免误关窗口。
                    if (FocusManager.GetFocusedElement() is ButtonBase) break;
                    if (!GeneralSettings.ExitOnSpace) break;
                    CloseWindow();
                    args.Handled = true;
                    break;
                case VirtualKey.Left:
                case VirtualKey.PageUp:
                    if (_currentIndex > FirstPhotoIndex)
                    {
                        SelectIndex(_currentIndex - 1);
                    }
                    args.Handled = true;
                    break;
                case VirtualKey.Right:
                case VirtualKey.PageDown:
                    if (_currentIndex >= FirstPhotoIndex && _currentIndex < _items.Count - 1)
                    {
                        SelectIndex(_currentIndex + 1);
                    }
                    args.Handled = true;
                    break;
                case VirtualKey.Home:
                    if (_items.Count > FirstPhotoIndex)
                    {
                        SelectIndex(FirstPhotoIndex);
                    }
                    args.Handled = true;
                    break;
                case VirtualKey.End:
                    if (_items.Count > FirstPhotoIndex)
                    {
                        SelectIndex(_items.Count - 1);
                    }
                    args.Handled = true;
                    break;
            }
        }

        private void PhotoFlipView_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isSyncingSelection) return;

            int index = PhotoFlipView.SelectedIndex;
            if (index < FirstPhotoIndex)
            {
                // 第 0、1 项是透明占位，不可翻到；弹回当前有效图片。
                if (_items.Count > FirstPhotoIndex)
                {
                    int fallback = _currentIndex >= FirstPhotoIndex
                        ? Math.Min(_currentIndex, _items.Count - 1)
                        : FirstPhotoIndex;
                    _isSyncingSelection = true;
                    try
                    {
                        PhotoFlipView.SelectedIndex = fallback;
                    }
                    catch (Exception ex)
                    {
                        Trace.WriteLine("[PhotoWindow] SelectionChanged rollback error: " + ex);
                    }
                    finally
                    {
                        _isSyncingSelection = false;
                    }
                }
                return;
            }
            if (index >= _items.Count) return;

            _currentIndex = index;
            UpdateToolbarActions();
            _ = EnsureItemLoadedAsync(_items[index]);
            PreloadNeighbors(index);
        }

        private void PhotoView_SwipeAvailabilityRequested(object sender, PhotoSwipeQueryEventArgs e)
        {
            int index = _currentIndex;
            e.CanSwipe = e.Direction > 0
                ? index >= FirstPhotoIndex && index < _items.Count - 1
                : index > FirstPhotoIndex;
        }

        private void PhotoView_SwipeRequested(object sender, PhotoSwipeEventArgs e)
        {
            int index = _currentIndex;
            int target = e.Direction > 0 ? index + 1 : index - 1;
            if (target >= FirstPhotoIndex && target < _items.Count)
            {
                // 滚轮翻页复位图片缩放与位置；触摸手势翻页不复位，保留松手后的平滑归位动画
                SelectIndex(target, resetTransform: e.IsWheelNavigation);
                e.Accepted = true;
            }
            else
            {
                e.Accepted = false;
            }
        }

        private void PhotoView_DismissAvailabilityRequested(object sender, PhotoDismissQueryEventArgs e)
        {
            e.CanDismiss = GeneralSettings.ExitOnSwipeDown;
        }

        private void PhotoView_DismissRequested(object sender, PhotoDismissEventArgs e)
        {
            if (!GeneralSettings.ExitOnSwipeDown)
            {
                e.Accepted = false;
                return;
            }
            e.Accepted = true;
            CloseWindow();
        }

        private void PhotoView_SingleTapped(object sender, EventArgs e)
        {
            // 独立窗口始终禁用「单击返回」，不受 General 设置里的「单击」开关影响；
            // 主窗口预览页 PhotoPreviewPage 仍按 GeneralSettings.ExitOnTap 处理。
            return;
        }

        private static void CloseWindow()
        {
            try
            {
                Window.Current.Close();
            }
            catch { }
        }

        private async Task EnsureItemLoadedAsync(PhotoWindowItem item, bool allowDownload = true)
        {
            if (item == null || item.Source != null) return;
            if (item.IsLoading)
            {
                if (allowDownload && !item.LoadingWithDownload) item.AllowDownloadRequested = true;
                return;
            }
            item.IsLoading = true;
            item.LoadingWithDownload = allowDownload;
            bool retryWithDownload = false;
            try
            {
                var seed = item.Seed;
                // BitmapImage / InMemoryRandomAccessStream / item.Source 全部必须在新视图自己的
                // ASTA UI 线程上创建和赋值；否则 await 续体落到线程池会抛 RPC_E_WRONG_THREAD (0x8001010E)。
                await RunOnViewUiThreadAsync(async () =>
                {
                    BitmapImage? bitmap = null;

                    if (seed.ImageBytes != null && seed.ImageBytes.Length > 0)
                    {
                        using var memoryStream = new InMemoryRandomAccessStream();
                        await memoryStream.WriteAsync(seed.ImageBytes.AsBuffer());
                        memoryStream.Seek(0);
                        var bmp = new BitmapImage();
                        await bmp.SetSourceAsync(memoryStream);
                        bitmap = bmp;
                    }
                    else
                    {
                        var sourceFile = seed.LocalFile;
                        if (sourceFile != null && !PhotoCacheHelper.IsStorageFilePresent(sourceFile))
                        {
                            // 缓存文件被手动删除：丢弃失效引用，后续按 FileId 下载恢复
                            seed.LocalFile = null;
                            sourceFile = null;
                        }
                        if (sourceFile == null) sourceFile = seed.StagedLocalFile;
                        if (sourceFile != null && !PhotoCacheHelper.IsStorageFilePresent(sourceFile))
                            sourceFile = null;

                        if (sourceFile != null)
                        {
                            using (var stream = await sourceFile.OpenReadAsync())
                            {
                                var bmp = new BitmapImage();
                                await bmp.SetSourceAsync(stream);
                                bitmap = bmp;
                            }
                        }
                        else if (!string.IsNullOrEmpty(seed.MessageContentJson))
                        {
                            // 每个窗口有独立 UI 线程，不能复用主窗口线程上的 BitmapImage，
                            // 这里用消息数据的深拷贝重新加载；预览横滑到缺失图片时 EnsureForOpen 会下载并恢复缓存。
                            var msg = new Class_ChatMessage
                            {
                                MessageId = seed.MessageId,
                                MessageType = "Photo",
                                MessageContentJson = seed.MessageContentJson
                            };
                            await PhotoCacheHelper.LoadPhotoAsync(msg, allowDownload ? PhotoLoadMode.EnsureForOpen : PhotoLoadMode.CacheOnly);
                            bitmap = msg.PhotoImage;

                            if (bitmap != null && seed.LocalFile == null)
                            {
                                var fileId = PhotoCacheHelper.GetFileId(msg);
                                if (!string.IsNullOrEmpty(fileId))
                                {
                                    try
                                    {
                                        seed.LocalFile = CloudFileService.GetLocalFile(fileId)
                                            ?? await CloudFileService.GetDownloadedFileAsync(fileId);
                                    }
                                    catch { }
                                }
                            }
                        }
                    }

                    if (bitmap != null)
                    {
                        item.Source = bitmap;
                    }
                });
            }
            catch (Exception ex)
            {
                Trace.WriteLine("[PhotoWindow] EnsureItemLoadedAsync error: " + ex);
            }
            finally
            {
                item.IsLoading = false;
                item.LoadingWithDownload = false;
                if (item.AllowDownloadRequested)
                {
                    retryWithDownload = true;
                    item.AllowDownloadRequested = false;
                }
            }
            if (retryWithDownload && item.Source == null)
                _ = EnsureItemLoadedAsync(item, allowDownload: true);
        }

        private void PreloadNeighbors(int index)
        {
            if (index > FirstPhotoIndex && index - 1 < _items.Count)
            {
                // 邻图只预热已有缓存，不主动下载缺失图片；横滑切换到该图时再由 SelectionChanged 触发下载
                _ = EnsureItemLoadedAsync(_items[index - 1], allowDownload: false);
            }
            if (index >= FirstPhotoIndex && index + 1 < _items.Count)
            {
                _ = EnsureItemLoadedAsync(_items[index + 1], allowDownload: false);
            }
        }

        // ------------------------------------------------------------------
        // Toolbar
        // ------------------------------------------------------------------

        private void UpdateToolbarActions()
        {
            int index = _currentIndex;
            if (Button_Left != null) Button_Left.IsEnabled = _items.Count > FirstPhotoIndex + 1 && index > FirstPhotoIndex;
            if (Button_Right != null) Button_Right.IsEnabled = _items.Count > FirstPhotoIndex + 1 && index >= FirstPhotoIndex && index < _items.Count - 1;

            var seed = CurrentItem?.Seed;
            bool canAct = seed != null
                && ((seed.ImageBytes != null && seed.ImageBytes.Length > 0)
                    || seed.LocalFile != null
                    || seed.StagedLocalFile != null
                    || !string.IsNullOrEmpty(seed.MessageContentJson));
            if (Button_Copy != null)
            {
                Button_Copy.IsEnabled = canAct;
                if (!canAct)
                {
                    _copyResetTimer?.Stop();
                    Button_Copy.IsChecked = false;
                }
            }
            if (Button_SaveAs != null) Button_SaveAs.IsEnabled = canAct;
            if (Button_More != null) Button_More.IsEnabled = canAct;
        }

        private void UpdateBackgroundMenuText()
        {
            if (MenuButton_SwitchLightDarkTheme == null) return;
            MenuButton_SwitchLightDarkTheme.Text = IsDarkBackgroundNow ? "切换至浅色背景" : "切换至深色背景";
        }

        private void SelectIndex(int index, bool resetTransform = true)
        {
            if (index < FirstPhotoIndex || index >= _items.Count) return;

            // 按钮 / 键盘（左右、Home/End）与滚轮横滑翻页立刻复位当前图片的缩放、平移与手势位移；
            // 触摸手势滑动翻页传 false，保留 PhotoView 松手后的平滑归位动画。
            if (resetTransform)
            {
                ResetPhotoViewTransform(_currentIndex);
            }

            _currentIndex = index;
            _isSyncingSelection = true;
            try
            {
                PhotoFlipView.SelectedIndex = index;
            }
            finally
            {
                _isSyncingSelection = false;
            }
            UpdateToolbarActions();
            _ = EnsureItemLoadedAsync(_items[index]);
            PreloadNeighbors(index);
            RefreshVisiblePhotoView(index);
            if (resetTransform)
            {
                ResetPhotoViewTransform(index);
            }
        }

        /// <summary>立刻复位指定索引图片的缩放/平移/下拉位移等变换。</summary>
        private void ResetPhotoViewTransform(int index)
        {
            if (index < FirstPhotoIndex || index >= _items.Count) return;
            if (PhotoFlipView.ContainerFromIndex(index) is DependencyObject container)
            {
                FindDescendant<PhotoView>(container)?.ResetView();
            }
        }

        private void GoPrevious()
        {
            if (_currentIndex > FirstPhotoIndex)
            {
                SelectIndex(_currentIndex - 1);
            }
        }

        private void GoNext()
        {
            if (_currentIndex >= FirstPhotoIndex && _currentIndex < _items.Count - 1)
            {
                SelectIndex(_currentIndex + 1);
            }
        }

        private void Button_Left_Click(object sender, RoutedEventArgs e) => GoPrevious();

        private void Button_Right_Click(object sender, RoutedEventArgs e) => GoNext();

        private void MenuButton_SwitchLightDarkTheme_Click(object sender, RoutedEventArgs e)
        {
            bool targetDark = !IsDarkBackgroundNow;
            this.RequestedTheme = targetDark ? ElementTheme.Dark : ElementTheme.Light;
            UpdateBackgroundMenuText();
            ApplyTitleBarTheme(this);
        }

        // 独立窗口本身已是新窗口，XAML 中的「在新窗口中打开」在 Loaded 中隐藏；保留处理器避免事件绑定缺失。
        private void MenuButton_OpenInNewWindow_Click(object sender, RoutedEventArgs e)
        {
        }

        /// <summary>点击复制后立即勾选，0.5 秒后自动恢复未勾选；连续点击只延长最后一次计时。</summary>
        private void FlashCopyButtonChecked()
        {
            if (Button_Copy == null) return;
            Button_Copy.IsChecked = false;
            Button_Copy.IsChecked = true;
            if (_copyResetTimer == null)
            {
                // 次级视图 ASTA：在点击事件所在 UI 线程创建，保证 Tick 回到同一 Dispatcher
                _copyResetTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
                _copyResetTimer.Tick += (_, _) =>
                {
                    _copyResetTimer?.Stop();
                    if (Button_Copy != null) Button_Copy.IsChecked = false;
                };
            }
            //_copyResetTimer.Stop();
            _copyResetTimer.Start();
        }

        private async void Button_Copy_Click(object sender, RoutedEventArgs e)
        {
            FlashCopyButtonChecked();
            var seed = CurrentItem?.Seed;
            if (seed == null) return;
            try
            {
                await RunOnViewUiThreadAsync(async () =>
                {
                    var file = await TryResolveLocalFileAsync(seed);
                    if (file != null)
                    {
                        var dp = new DataPackage();
                        dp.SetStorageItems(new IStorageItem[] { file });
                        try { dp.SetBitmap(RandomAccessStreamReference.CreateFromFile(file)); } catch { }
                        Clipboard.SetContent(dp);
                        Clipboard.Flush();
                        return;
                    }

                    var bytes = await ReadSeedBytesAsync(seed);
                    if (bytes == null || bytes.Length == 0) return;
                    using var stream = new InMemoryRandomAccessStream();
                    await stream.WriteAsync(bytes.AsBuffer());
                    stream.Seek(0);
                    var bitmapDp = new DataPackage();
                    bitmapDp.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
                    Clipboard.SetContent(bitmapDp);
                    Clipboard.Flush();
                });
            }
            catch (Exception ex)
            {
                Trace.WriteLine("[PhotoWindow] Button_Copy_Click error: " + ex);
            }
        }

        private async void Button_SaveAs_Click(object sender, RoutedEventArgs e)
        {
            var seed = CurrentItem?.Seed;
            if (seed == null) return;
            try
            {
                await RunOnViewUiThreadAsync(async () =>
                {
                    if (!string.IsNullOrEmpty(seed.MessageContentJson))
                    {
                        await FileSaveAsHelper.SaveAsync(new Class_ChatMessage
                        {
                            MessageId = seed.MessageId,
                            MessageContentJson = seed.MessageContentJson,
                            StagedLocalFile = seed.StagedLocalFile
                        });
                        return;
                    }

                    var bytes = await ReadSeedBytesAsync(seed);
                    if (bytes == null || bytes.Length == 0) return;
                    await FileSaveAsHelper.SaveBytesAsync(bytes, "avatar", DetectImageExtension(bytes));
                });
            }
            catch (Exception ex)
            {
                Trace.WriteLine("[PhotoWindow] Button_SaveAs_Click error: " + ex);
            }
        }

        private static async Task<StorageFile?> TryResolveLocalFileAsync(PhotoWindowSeed seed)
        {
            if (seed == null) return null;
            var file = seed.StagedLocalFile ?? seed.LocalFile;
            if (file != null && PhotoCacheHelper.IsStorageFilePresent(file)) return file;
            if (seed.LocalFile != null && !PhotoCacheHelper.IsStorageFilePresent(seed.LocalFile))
                seed.LocalFile = null;
            if (string.IsNullOrEmpty(seed.MessageContentJson)) return null;
            try
            {
                var entries = CloudFileService.ParseEntries(seed.MessageContentJson);
                var fileId = entries?.FirstOrDefault()?.FileId;
                if (string.IsNullOrEmpty(fileId)) return null;
                return CloudFileService.GetLocalFile(fileId)
                    ?? await CloudFileService.GetDownloadedFileAsync(fileId);
            }
            catch { return null; }
        }

        private static async Task<byte[]?> ReadSeedBytesAsync(PhotoWindowSeed seed)
        {
            if (seed == null) return null;
            if (seed.ImageBytes != null && seed.ImageBytes.Length > 0) return seed.ImageBytes;

            var file = await TryResolveLocalFileAsync(seed);
            if (file != null)
            {
                try
                {
                    var buffer = await FileIO.ReadBufferAsync(file);
                    if (buffer == null || buffer.Length == 0 || buffer.Length > int.MaxValue) return null;
                    var bytes = new byte[(int)buffer.Length];
                    using var reader = DataReader.FromBuffer(buffer);
                    reader.ReadBytes(bytes);
                    return bytes;
                }
                catch { return null; }
            }

            if (!string.IsNullOrEmpty(seed.MessageContentJson) && CloudFileService.IsLegacyBase64(seed.MessageContentJson))
            {
                try { return await Task.Run(() => Convert.FromBase64String(seed.MessageContentJson)); }
                catch { return null; }
            }
            return null;
        }

        private static string DetectImageExtension(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 4) return "png";
            if (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47) return "png";
            if (bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF) return "jpg";
            if (bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46) return "gif";
            if (bytes[0] == 0x42 && bytes[1] == 0x4D) return "bmp";
            if (bytes.Length >= 12 && bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46
                && bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50) return "webp";
            return "png";
        }
    }
}

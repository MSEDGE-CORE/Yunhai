using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;
using YunhaiUWP.Controls;
using YunhaiUWP.Helpers;

#nullable enable

namespace YunhaiUWP.Pages
{
    /// <summary>One photo shown in the preview FlipView.</summary>
    public sealed class PhotoPreviewItem : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        private ImageSource? _source;

        public string MessageId { get; set; } = string.Empty;
        public Class_ChatMessage? Message { get; set; }
        public string ImageBase64 { get; set; } = string.Empty;

        public ImageSource? Source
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
    }

    /// <summary>
    /// 照片预览层：放在 NavPage 最上层，支持当前会话内图片翻页、缩放拖动、
    /// 单次切换背景色以及和聊天气泡之间的 ConnectedAnimation。
    /// </summary>
    public sealed partial class PhotoPreview : Page
    {
        private const string EnterAnimationKey = "ChatToPhotoPreview";
        private const string ExitAnimationKey = "PhotoPreviewToChat";
        private const int WaitTargetAttempts = 30;
        private const int WaitTargetDelayMs = 20;

        private readonly ObservableCollection<PhotoPreviewItem> _items = new ObservableCollection<PhotoPreviewItem>();
        private ChatContentView? _ownerView;
        private FrameworkElement? _singleImageAnimationSource;
        private int _currentIndex = -1;
        private int _openGeneration;
        private bool _isOpen;
        private bool _isClosing;
        private bool _isSyncingSelection;
        private bool _hasHiddenNativeFlipButtons;
        private Storyboard? _toolbarSlideStoryboard;

        public PhotoPreview()
        {
            this.InitializeComponent();
            PhotoFlipView.ItemsSource = _items;
            ActualThemeChanged += PhotoPreview_ActualThemeChanged;
            PhotoPreviewRoot.ActualThemeChanged += PhotoPreview_ActualThemeChanged;
        }

        public bool IsOpen => _isOpen;

        private PhotoPreviewItem? CurrentItem =>
            _currentIndex >= 0 && _currentIndex < _items.Count ? _items[_currentIndex] : null;

        // ------------------------------------------------------------------
        // Open / close
        // ------------------------------------------------------------------

        public async Task OpenAsync(ChatContentView owner, IReadOnlyList<Class_ChatMessage> messages, int startIndex)
        {
            if (owner == null || messages == null || messages.Count == 0) return;
            if (startIndex < 0 || startIndex >= messages.Count) startIndex = 0;

            // 返回动画还在播放时忽略/等待，避免和进入动画同时操作同一个气泡 Image。
            while (_isClosing)
            {
                await Task.Delay(16);
            }

            if (_isOpen)
            {
                await CloseAsync(animated: false);
            }

            int generation = ++_openGeneration;
            _ownerView = owner;
            _singleImageAnimationSource = null;
            _isClosing = false;

            _isSyncingSelection = true;
            try
            {
                _items.Clear();
                for (int i = 0; i < messages.Count; i++)
                {
                    var msg = messages[i];
                    if (msg == null) continue;
                    _items.Add(new PhotoPreviewItem
                    {
                        MessageId = msg.MessageId ?? string.Empty,
                        Message = msg,
                        Source = msg.PhotoImage
                    });
                }
            }
            finally
            {
                _isSyncingSelection = false;
            }

            if (_items.Count == 0)
            {
                _ownerView = null;
                return;
            }

            startIndex = Math.Clamp(startIndex, 0, _items.Count - 1);
            _currentIndex = startIndex;
            UpdateNavigationButtons();

            // 进入动画必须在预览层显示之前从聊天气泡取源元素并准备快照。
            ConnectedAnimation? animation = null;
            var startItem = _items[startIndex];
            if (!string.IsNullOrEmpty(startItem.MessageId))
            {
                var source = owner.FindPhotoBubbleImage(startItem.MessageId);
                if (source != null)
                {
                    animation = PrepareAnimation(EnterAnimationKey, source);
                    if (animation != null)
                    {
                        animation.Configuration = new BasicConnectedAnimationConfiguration();
                    }
                }
            }

            ResetBackgroundOverride();
            _isOpen = true;
            SetSystemBackButtonVisibility(true);
            UpdateNavigationButtons();
            UpdateToolbarActions();

            Grid_PhotoStage.Visibility = Visibility.Visible;
            Grid_PhotoBackground.Visibility = Visibility.Visible;
            Grid_PhotoBackground.Opacity = 1;
            PhotoPreviewRoot.Visibility = Visibility.Visible;
            StartToolbarSlideIn();
            PhotoPreviewRoot.UpdateLayout();

            // 先把 FlipView 内部滚动位置复位，再设置选中项，避免复用容器时仍停留在旧偏移。
            if (FindDescendant<ScrollViewer>(PhotoFlipView) is { } flipScrollViewer)
            {
                flipScrollViewer.ChangeView(0, null, null, true);
            }

            _isSyncingSelection = true;
            try
            {
                PhotoFlipView.SelectedIndex = startIndex;
            }
            finally
            {
                _isSyncingSelection = false;
            }
            PhotoPreviewRoot.UpdateLayout();
            if (animation == null && FindPhotoViewForIndex(startIndex) is { } initialView)
            {
                initialView.RefreshPhoto();
                PhotoPreviewRoot.UpdateLayout();
            }

            FocusPreview();

            _ = EnsureItemLoadedAsync(startItem);
            PreloadNeighbors(startIndex);

            if (animation != null)
            {
                var view = await WaitForPhotoViewAsync(startIndex, generation);
                if (view == null || generation != _openGeneration || !_isOpen)
                {
                    return;
                }
                StartAnimation(animation, view.ConnectedTarget);
            }
        }

        /// <summary>打开单张图片预览（如联系人头像），不关联聊天消息，也不启用翻页。</summary>
        public async Task OpenSingleImageAsync(ImageSource source, string? imageBase64 = null, FrameworkElement? animationSource = null)
        {
            if (source == null) return;

            while (_isClosing)
            {
                await Task.Delay(16);
            }

            if (_isOpen)
            {
                await CloseAsync(animated: false);
            }

            int generation = ++_openGeneration;
            _ownerView = null;
            _singleImageAnimationSource = animationSource;
            _isClosing = false;

            // 进入动画必须在预览层显示之前从源元素（如头像 Image）准备快照。
            ConnectedAnimation? animation = null;
            if (animationSource != null)
            {
                animation = PrepareAnimation(EnterAnimationKey, animationSource);
                if (animation != null)
                {
                    animation.Configuration = new BasicConnectedAnimationConfiguration();
                }
            }

            _isSyncingSelection = true;
            try
            {
                _items.Clear();
                _items.Add(new PhotoPreviewItem
                {
                    Source = source,
                    ImageBase64 = imageBase64 ?? string.Empty
                });
            }
            finally
            {
                _isSyncingSelection = false;
            }

            _currentIndex = 0;
            ResetBackgroundOverride();
            _isOpen = true;
            SetSystemBackButtonVisibility(true);
            UpdateNavigationButtons();
            UpdateToolbarActions();

            Grid_PhotoStage.Visibility = Visibility.Visible;
            Grid_PhotoBackground.Visibility = Visibility.Visible;
            Grid_PhotoBackground.Opacity = 1;
            PhotoPreviewRoot.Visibility = Visibility.Visible;
            StartToolbarSlideIn();
            PhotoPreviewRoot.UpdateLayout();

            if (FindDescendant<ScrollViewer>(PhotoFlipView) is { } flipScrollViewer)
            {
                flipScrollViewer.ChangeView(0, null, null, true);
            }

            _isSyncingSelection = true;
            try
            {
                PhotoFlipView.SelectedIndex = 0;
            }
            finally
            {
                _isSyncingSelection = false;
            }
            PhotoPreviewRoot.UpdateLayout();

            if (FindPhotoViewForIndex(0) is { } initialView)
            {
                initialView.RefreshPhoto();
                PhotoPreviewRoot.UpdateLayout();
            }

            FocusPreview();

            if (animation != null)
            {
                var view = await WaitForPhotoViewAsync(0, generation);
                if (view == null || generation != _openGeneration || !_isOpen)
                {
                    return;
                }
                StartAnimation(animation, view.ConnectedTarget);
            }

            if (generation != _openGeneration || !_isOpen)
            {
                return;
            }
        }

        public async Task CloseAsync(bool animated = true)
        {
            if (!_isOpen || _isClosing) return;
            _isClosing = true;

            int generation = ++_openGeneration;
            var item = CurrentItem;
            var owner = _ownerView;
            var singleAnimationSource = _singleImageAnimationSource;
            _singleImageAnimationSource = null;

            ConnectedAnimation? animation = null;
            if (animated && item != null && (owner != null || singleAnimationSource != null))
            {
                var view = FindPhotoViewForIndex(_currentIndex);
                if (view != null && view.IsImageReady)
                {
                    animation = PrepareAnimation(ExitAnimationKey, view.ConnectedTarget);
                    if (animation != null)
                    {
                        animation.Configuration = new DirectConnectedAnimationConfiguration();
                    }
                }
            }

            _isOpen = false;
            SetSystemBackButtonVisibility(false);
            UpdateNavigationButtons();
            // 延迟折叠舞台，等待返回 ConnectedAnimation 启动后再隐藏；generation 校验避免延迟期间重新打开被误折叠。
            _ = CollapsePhotoStageAfterDelayAsync(generation);
            Grid_PhotoBackground.Opacity = 0;

            Task toolbarSlideTask = Task.CompletedTask;
            if (animated)
            {
                toolbarSlideTask = PlayToolbarSlideOutAsync();
            }
            else
            {
                StopToolbarSlide();
                PhotoToolbarTranslate.Y = 0;
            }

            // 返回 ConnectedAnimation 与工具栏滑出同时开始。
            if (animation != null && item != null)
            {
                if (owner != null)
                {
                    var target = await owner.EnsurePhotoBubbleImageVisibleAsync(item.MessageId);
                    if (generation != _openGeneration)
                    {
                        return;
                    }
                    if (target != null)
                    {
                        StartAnimation(animation, target);
                    }
                }
                else if (singleAnimationSource != null)
                {
                    StartAnimation(animation, singleAnimationSource);
                }
            }

            if (animated)
            {
                await toolbarSlideTask;
                if (generation != _openGeneration)
                {
                    return;
                }
            }

            PhotoPreviewRoot.Visibility = Visibility.Collapsed;

            if (generation != _openGeneration)
            {
                return;
            }

            _isSyncingSelection = true;
            try
            {
                PhotoFlipView.SelectedIndex = -1;
            }
            finally
            {
                _isSyncingSelection = false;
            }

            if (FindDescendant<ScrollViewer>(PhotoFlipView) is { } scrollViewer)
            {
                scrollViewer.ChangeView(0, null, null, true);
            }

            ResetBackgroundOverride();
            _items.Clear();
            _currentIndex = -1;
            _ownerView = null;
            _isClosing = false;
            UpdateToolbarActions();
        }

        private async Task CollapsePhotoStageAfterDelayAsync(int generation)
        {
            await Task.Delay(100);
            if (generation != _openGeneration) return;
            Grid_PhotoStage.Visibility = Visibility.Collapsed;
        }

        private static void SetSystemBackButtonVisibility(bool visible)
        {
            try
            {
                var navigation = SystemNavigationManager.GetForCurrentView();
                if (navigation != null)
                {
                    navigation.AppViewBackButtonVisibility = visible
                        ? AppViewBackButtonVisibility.Visible
                        : AppViewBackButtonVisibility.Collapsed;
                }
            }
            catch { }
        }

        private void FocusPreview()
        {
            try
            {
                PhotoFlipView.Focus(FocusState.Programmatic);
            }
            catch { }
        }

        // ------------------------------------------------------------------
        // Connected animation helpers
        // ------------------------------------------------------------------

        private static ConnectedAnimation? PrepareAnimation(string key, UIElement source)
        {
            try
            {
                var service = ConnectedAnimationService.GetForCurrentView();
                return service?.PrepareToAnimate(key, source);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("PhotoPreview.PrepareAnimation error: " + ex);
                return null;
            }
        }

        private static bool StartAnimation(ConnectedAnimation animation, UIElement target)
        {
            try
            {
                return animation.TryStart(target);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("PhotoPreview.StartAnimation error: " + ex);
                return false;
            }
        }

        private async Task<PhotoView?> WaitForPhotoViewAsync(int index, int generation)
        {
            bool refreshed = false;
            for (int attempt = 0; attempt < WaitTargetAttempts; attempt++)
            {
                if (generation != _openGeneration || !_isOpen)
                {
                    return null;
                }

                PhotoFlipView.UpdateLayout();
                var view = FindPhotoViewForIndex(index);
                if (view != null && !refreshed)
                {
                    // FlipView 会复用容器；同一 BitmapImage 再次绑定不会触发 Source 变更回调，
                    // 这里强制重新应用一次来源，恢复被返回动画/折叠影响的状态。
                    view.RefreshPhoto();
                    refreshed = true;
                    PhotoFlipView.UpdateLayout();
                }
                if (view != null && view.IsImageReady)
                {
                    return view;
                }
                await Task.Delay(WaitTargetDelayMs);
            }

            if (generation != _openGeneration || !_isOpen)
            {
                return null;
            }
            PhotoFlipView.UpdateLayout();
            var lastView = FindPhotoViewForIndex(index);
            return lastView != null && lastView.IsImageReady ? lastView : null;
        }

        private PhotoView? FindPhotoViewForIndex(int index)
        {
            if (index < 0 || index >= _items.Count) return null;
            return PhotoFlipView.ContainerFromIndex(index) is DependencyObject container
                ? FindDescendant<PhotoView>(container)
                : null;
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

        // ------------------------------------------------------------------
        // Photo loading
        // ------------------------------------------------------------------

        private async Task EnsureItemLoadedAsync(PhotoPreviewItem item)
        {
            if (item == null || item.Source != null || item.IsLoading) return;
            item.IsLoading = true;
            try
            {
                var msg = item.Message;
                if (msg == null) return;

                BitmapImage? bitmap = null;
                if (msg.StagedLocalFile != null)
                {
                    using (var stream = await msg.StagedLocalFile.OpenReadAsync())
                    {
                        var bmp = new BitmapImage();
                        await bmp.SetSourceAsync(stream);
                        bitmap = bmp;
                    }
                }
                else
                {
                    await ChatContentView.LoadPhotoImageAsync(msg);
                    bitmap = msg.PhotoImage;
                }

                if (bitmap != null)
                {
                    item.Source = bitmap;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("PhotoPreview.EnsureItemLoadedAsync error: " + ex);
            }
            finally
            {
                item.IsLoading = false;
            }
        }

        private void PreloadNeighbors(int index)
        {
            if (index > 0 && index - 1 < _items.Count)
            {
                _ = EnsureItemLoadedAsync(_items[index - 1]);
            }
            if (index >= 0 && index + 1 < _items.Count)
            {
                _ = EnsureItemLoadedAsync(_items[index + 1]);
            }
        }

        // ------------------------------------------------------------------
        // FlipView / PhotoView events
        // ------------------------------------------------------------------

        private void PhotoFlipView_Loaded(object sender, RoutedEventArgs e)
        {
            PhotoFlipView.ApplyTemplate();
            HideNativeFlipViewButtons();
            PhotoFlipView.LayoutUpdated += (_, _) => HideNativeFlipViewButtons();
        }

        private void PhotoFlipView_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isOpen || _isSyncingSelection) return;

            int index = PhotoFlipView.SelectedIndex;
            if (index < 0 || index >= _items.Count) return;

            _currentIndex = index;
            UpdateNavigationButtons();
            UpdateToolbarActions();
            _ = EnsureItemLoadedAsync(_items[index]);
            PreloadNeighbors(index);
        }

        private void SelectIndex(int index)
        {
            if (!_isOpen || index < 0 || index >= _items.Count) return;
            if (index == _currentIndex && PhotoFlipView.SelectedIndex == index) return;

            _currentIndex = index;
            if (PhotoFlipView.SelectedIndex != index)
            {
                PhotoFlipView.SelectedIndex = index;
            }
            UpdateNavigationButtons();
            UpdateToolbarActions();
            _ = EnsureItemLoadedAsync(_items[index]);
            PreloadNeighbors(index);
        }

        private void GoPrevious()
        {
            if (_currentIndex > 0)
            {
                SelectIndex(_currentIndex - 1);
            }
        }

        private void GoNext()
        {
            if (_currentIndex >= 0 && _currentIndex < _items.Count - 1)
            {
                SelectIndex(_currentIndex + 1);
            }
        }

        private void PhotoView_SwipeAvailabilityRequested(object sender, PhotoSwipeQueryEventArgs e)
        {
            e.CanSwipe = e.Direction > 0
                ? _currentIndex >= 0 && _currentIndex < _items.Count - 1
                : _currentIndex > 0;
        }

        private void PhotoView_SwipeRequested(object sender, PhotoSwipeEventArgs e)
        {
            if (!_isOpen)
            {
                e.Accepted = false;
                return;
            }

            int before = _currentIndex;
            if (e.Direction > 0)
            {
                GoNext();
            }
            else if (e.Direction < 0)
            {
                GoPrevious();
            }
            e.Accepted = _currentIndex != before;
        }

        private void PhotoView_DismissAvailabilityRequested(object sender, PhotoDismissQueryEventArgs e)
        {
            e.CanDismiss = GeneralSettings.ExitOnSwipeDown;
        }

        private void PhotoView_DismissRequested(object sender, PhotoDismissEventArgs e)
        {
            if (!_isOpen || _isClosing || !GeneralSettings.ExitOnSwipeDown)
            {
                e.Accepted = false;
                return;
            }

            e.Accepted = true;
            _ = CloseAsync(animated: true);
        }

        private void PhotoView_SingleTapped(object sender, EventArgs e)
        {
            if (!_isOpen || _isClosing || !GeneralSettings.ExitOnTap) return;
            _ = CloseAsync(animated: true);
        }

        private void HideNativeFlipViewButtons()
        {
            if (_hasHiddenNativeFlipButtons) return;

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
            _hasHiddenNativeFlipButtons = true;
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

        // ------------------------------------------------------------------
        // Keyboard
        // ------------------------------------------------------------------

        /// <summary>由 NavPage 的 AcceleratorKeyActivated 统一转发键盘事件，避免和页面返回逻辑重复处理。</summary>
        public bool HandlePreviewKey(VirtualKey key)
        {
            if (!_isOpen) return false;

            switch (key)
            {
                case VirtualKey.Escape:
                    _ = CloseAsync(animated: true);
                    return true;
                case VirtualKey.Space:
                    if (FocusManager.GetFocusedElement() is ButtonBase) return false;
                    if (!GeneralSettings.ExitOnSpace) return false;
                    _ = CloseAsync(animated: true);
                    return true;
                case VirtualKey.Left:
                case VirtualKey.PageUp:
                    GoPrevious();
                    return true;
                case VirtualKey.Right:
                case VirtualKey.PageDown:
                    GoNext();
                    return true;
                case VirtualKey.Home:
                    SelectIndex(0);
                    return true;
                case VirtualKey.End:
                    SelectIndex(_items.Count - 1);
                    return true;
            }
            return false;
        }

        // ------------------------------------------------------------------
        // Background layer
        // ------------------------------------------------------------------

        private bool IsDarkBackgroundNow
        {
            get
            {
                var requested = PhotoPreviewRoot.RequestedTheme;
                if (requested == ElementTheme.Dark) return true;
                if (requested == ElementTheme.Light) return false;
                return PhotoPreviewRoot.ActualTheme == ElementTheme.Dark;
            }
        }

        private void PhotoPreview_ActualThemeChanged(FrameworkElement sender, object args)
        {
            UpdateBackgroundMenuText();
        }

        private void ResetBackgroundOverride()
        {
            PhotoPreviewRoot.RequestedTheme = ElementTheme.Default;
            UpdateBackgroundMenuText();
        }

        private void StopToolbarSlide()
        {
            if (_toolbarSlideStoryboard != null)
            {
                _toolbarSlideStoryboard.Stop();
                _toolbarSlideStoryboard = null;
            }
        }

        private void AddToolbarTranslateAnimation(Storyboard storyboard, double fromY, double toY, double beginSeconds = 0)
        {
            var animation = new DoubleAnimationUsingKeyFrames
            {
                BeginTime = TimeSpan.FromSeconds(beginSeconds),
                Duration = new Duration(TimeSpan.FromSeconds(0.5)),
                EnableDependentAnimation = true
            };
            animation.KeyFrames.Add(new EasingDoubleKeyFrame
            {
                KeyTime = KeyTime.FromTimeSpan(TimeSpan.Zero),
                Value = fromY
            });
            animation.KeyFrames.Add(new EasingDoubleKeyFrame
            {
                KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(0.5)),
                Value = toY,
                EasingFunction = new PowerEase { EasingMode = EasingMode.EaseOut, Power = 6 }
            });

            Storyboard.SetTarget(animation, PhotoToolbarTranslate);
            Storyboard.SetTargetProperty(animation, "Y");
            storyboard.Children.Add(animation);
        }

        private void StartToolbarSlideIn()
        {
            StopToolbarSlide();
            PhotoToolbarTranslate.Y = 72;

            var storyboard = new Storyboard();
            AddToolbarTranslateAnimation(storyboard, 72, 0, beginSeconds: 0.3);
            _toolbarSlideStoryboard = storyboard;
            storyboard.Begin();
        }

        private Task PlayToolbarSlideOutAsync()
        {
            StopToolbarSlide();
            // 向下移出时长 0s：立即移到隐藏位置，不使用零时长 Storyboard（避免 Completed 不触发导致 CloseAsync 卡住）。
            PhotoToolbarTranslate.Y = 72;
            return Task.CompletedTask;
        }

        private void UpdateBackgroundMenuText()
        {
            if (MenuButton_SwitchLightDarkTheme == null) return;
            MenuButton_SwitchLightDarkTheme.Text = IsDarkBackgroundNow ? "切换至浅色背景" : "切换至深色背景";
        }

        private void MenuButton_SwitchLightDarkTheme_Click(object sender, RoutedEventArgs e)
        {
            bool targetDark = !IsDarkBackgroundNow;
            PhotoPreviewRoot.RequestedTheme = targetDark ? ElementTheme.Dark : ElementTheme.Light;
            UpdateBackgroundMenuText();
        }


        private static async Task<byte[]?> ReadFileBytesAsync(StorageFile file)
        {
            try
            {
                var buffer = await FileIO.ReadBufferAsync(file);
                if (buffer == null || buffer.Length == 0 || buffer.Length > int.MaxValue) return null;
                var bytes = new byte[(int)buffer.Length];
                using (var reader = DataReader.FromBuffer(buffer))
                {
                    reader.ReadBytes(bytes);
                }
                return bytes;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>尽量拿到当前消息已落盘的本地图片文件，供新窗口直接读取，避免重复下载/解析失败。</summary>
        private static async Task<StorageFile?> ResolvePhotoLocalFileAsync(Class_ChatMessage msg)
        {
            if (msg.StagedLocalFile != null) return msg.StagedLocalFile;
            if (string.IsNullOrEmpty(msg.MessageContentJson)) return null;
            try
            {
                var entries = CloudFileService.ParseEntries(msg.MessageContentJson);
                var fileId = entries?.FirstOrDefault()?.FileId;
                if (string.IsNullOrEmpty(fileId)) return null;
                return CloudFileService.GetLocalFile(fileId)
                    ?? await CloudFileService.GetDownloadedFileAsync(fileId);
            }
            catch
            {
                return null;
            }
        }

        private async void MenuButton_OpenInNewWindow_Click(object sender, RoutedEventArgs e)
        {
            if (_items.Count == 0) return;

            var args = new PhotoWindowLaunchArgs();
            int startSeedIndex = 0;
            for (int i = 0; i < _items.Count; i++)
            {
                var item = _items[i];
                var msg = item.Message;
                if (msg == null)
                {
                    var bytes = await GetItemImageBytesAsync(item);
                    if (bytes == null || bytes.Length == 0) continue;
                    args.Items.Add(new PhotoWindowSeed
                    {
                        MessageId = item.MessageId ?? string.Empty,
                        ImageBytes = bytes
                    });
                }
                else
                {
                    var localFile = await ResolvePhotoLocalFileAsync(msg);
                    args.Items.Add(new PhotoWindowSeed
                    {
                        MessageId = msg.MessageId ?? string.Empty,
                        MessageContentJson = msg.MessageContentJson ?? string.Empty,
                        StagedLocalFile = msg.StagedLocalFile,
                        LocalFile = localFile
                    });
                }

                if (i == _currentIndex)
                {
                    startSeedIndex = args.Items.Count - 1;
                }
            }

            if (args.Items.Count == 0) return;
            args.StartIndex = Math.Clamp(startSeedIndex, 0, args.Items.Count - 1);

            // 当前照片在主窗口已解码，直接把文件字节带到新窗口，避免新 UI 线程重新下载/解析失败导致空白。
            var startSeed = args.Items[args.StartIndex];
            if (startSeed.ImageBytes == null && startSeed.LocalFile != null)
            {
                startSeed.ImageBytes = await ReadFileBytesAsync(startSeed.LocalFile);
            }

            await PhotoWindowPage.OpenAsync(args);
            await CloseAsync(animated: false);
        }

        // ------------------------------------------------------------------
        // Toolbar actions
        // ------------------------------------------------------------------

        private async void Button_Copy_Click(object sender, RoutedEventArgs e)
        {
            var item = CurrentItem;
            if (item == null) return;
            if (item.Message != null)
            {
                await CopyMessageToClipboardAsync(item.Message);
                return;
            }
            await CopySingleImageToClipboardAsync(item);
        }

        private async void Button_SaveAs_Click(object sender, RoutedEventArgs e)
        {
            var item = CurrentItem;
            if (item == null) return;
            if (item.Message != null)
            {
                await FileSaveAsHelper.SaveAsync(item.Message);
                return;
            }

            var bytes = await GetItemImageBytesAsync(item);
            if (bytes == null || bytes.Length == 0) return;
            await FileSaveAsHelper.SaveBytesAsync(bytes, "avatar", DetectImageExtension(bytes));
        }

        private static async Task<byte[]?> GetItemImageBytesAsync(PhotoPreviewItem item)
        {
            if (item == null || string.IsNullOrEmpty(item.ImageBase64)) return null;
            try
            {
                var base64 = item.ImageBase64;
                return await Task.Run(() => Convert.FromBase64String(base64));
            }
            catch
            {
                return null;
            }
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

        private static async Task CopySingleImageToClipboardAsync(PhotoPreviewItem item)
        {
            try
            {
                var bytes = await GetItemImageBytesAsync(item);
                if (bytes == null || bytes.Length == 0) return;

                var stream = new InMemoryRandomAccessStream();
                await stream.WriteAsync(bytes.AsBuffer());
                stream.Seek(0);

                var dp = new DataPackage();
                dp.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
                Clipboard.SetContent(dp);
                Clipboard.Flush();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("PhotoPreview.CopySingleImageToClipboardAsync error: " + ex);
            }
        }

        private static async Task CopyMessageToClipboardAsync(Class_ChatMessage msg)
        {
            try
            {
                if (msg.StagedLocalFile != null)
                {
                    var stagedFile = msg.StagedLocalFile;
                    var stagedDp = new DataPackage();
                    stagedDp.SetStorageItems(new IStorageItem[] { stagedFile });
                    try { stagedDp.SetBitmap(RandomAccessStreamReference.CreateFromFile(stagedFile)); } catch { }
                    Clipboard.SetContent(stagedDp);
                    Clipboard.Flush();
                    return;
                }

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
                        try { dp.SetBitmap(RandomAccessStreamReference.CreateFromFile(file)); } catch { }
                        Clipboard.SetContent(dp);
                        Clipboard.Flush();
                        return;
                    }
                }

                var text = msg.DisplayContent;
                if (string.IsNullOrEmpty(text)) return;
                var dataPackage = new DataPackage();
                dataPackage.SetText(text);
                Clipboard.SetContent(dataPackage);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("PhotoPreview.CopyMessageToClipboardAsync error: " + ex);
            }
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            // 主窗口场景由 NavPage 承载为覆盖层；返回、空格、Esc 均为返回操作。
        }

        private void Button_Left_Click(object sender, RoutedEventArgs e)
        {
            if (!_isOpen || _isClosing) return;
            GoPrevious();
        }

        private void Button_Right_Click(object sender, RoutedEventArgs e)
        {
            if (!_isOpen || _isClosing) return;
            GoNext();
        }

        private void UpdateNavigationButtons()
        {
            if (Button_Left == null || Button_Right == null) return;
            Button_Left.IsEnabled = _isOpen && _currentIndex > 0;
            Button_Right.IsEnabled = _isOpen && _currentIndex >= 0 && _currentIndex < _items.Count - 1;
        }

        private void UpdateToolbarActions()
        {
            var item = CurrentItem;
            bool canAct = item != null
                && (item.Message != null || !string.IsNullOrEmpty(item.ImageBase64));
            if (Button_Copy != null) Button_Copy.IsEnabled = canAct;
            if (Button_SaveAs != null) Button_SaveAs.IsEnabled = canAct;
            if (MenuButton_OpenInNewWindow != null) MenuButton_OpenInNewWindow.IsEnabled = canAct;
        }
    }
}

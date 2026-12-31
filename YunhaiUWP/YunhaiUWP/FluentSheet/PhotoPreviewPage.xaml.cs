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
using YunhaiUWP.Helpers;
using YunhaiUWP.Pages;

#nullable enable

namespace YunhaiUWP.FluentSheet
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
        public bool LoadingWithDownload { get; set; }
        public bool AllowDownloadRequested { get; set; }
    }

    /// <summary>FlipView 第 0、1 项占位：1x1 全透明 PNG，图片项从索引 2 开始，占位项不可翻到。</summary>
    internal static class PhotoPlaceholderImage
    {
        private const string Transparent1x1PngBase64 =
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAAC0lEQVR4nGNgAAIAAAUAAXpeqz8AAAAASUVORK5CYII=";

        public static BitmapImage Create()
        {
            var bitmap = new BitmapImage();
            try
            {
                byte[] bytes = Convert.FromBase64String(Transparent1x1PngBase64);
                _ = LoadAsync(bitmap, bytes);
            }
            catch { }
            return bitmap;
        }

        private static async Task LoadAsync(BitmapImage bitmap, byte[] bytes)
        {
            try
            {
                var stream = new InMemoryRandomAccessStream();
                await stream.WriteAsync(bytes.AsBuffer());
                stream.Seek(0);
                await bitmap.SetSourceAsync(stream);
            }
            catch { }
        }
    }

    /// <summary>
    /// 照片预览层：放在 NavPage 最上层，支持当前会话内图片翻页、缩放拖动、
    /// 单次切换背景色以及和聊天气泡之间的 ConnectedAnimation。
    /// </summary>
    public sealed partial class PhotoPreviewPage : Page
    {
        private const int FirstPhotoIndex = 2;
        private const string EnterAnimationKeyBase = "ChatToPhotoPreview";
        private const string ExitAnimationKeyBase = "PhotoPreviewToChat";
        // 首次解码大图或按需下载图片常超过 600ms，放宽到约 3s，避免无谓放弃进入衔接
        private const int WaitTargetAttempts = 150;
        private const int WaitTargetDelayMs = 20;

        private readonly ObservableCollection<PhotoPreviewItem> _items = new ObservableCollection<PhotoPreviewItem>();
        private ChatContentView? _ownerView;
        private Func<string, Task<Image>>? _externalTargetResolver;
        private FrameworkElement? _singleImageAnimationSource;
        private int _animSeq;
        private Task? _enterAnimationCompletedTask;
        private int _currentIndex = -1;
        private int _openGeneration;
        private bool _isOpen;
        private bool _isClosing;
        private bool _isSyncingSelection;
        private bool _hasHiddenNativeFlipButtons;
        private Storyboard? _toolbarSlideStoryboard;
        private Storyboard? _backgroundFadeStoryboard;
        private DispatcherTimer? _copyResetTimer;

        public PhotoPreviewPage()
        {
            this.InitializeComponent();
            PhotoFlipView.ItemsSource = _items;
            ActualThemeChanged += PhotoPreview_ActualThemeChanged;
            PhotoPreviewRoot.ActualThemeChanged += PhotoPreview_ActualThemeChanged;
        }

        public bool IsOpen => _isOpen;

        private PhotoPreviewItem? CurrentItem =>
            _currentIndex >= FirstPhotoIndex && _currentIndex < _items.Count ? _items[_currentIndex] : null;

        // ------------------------------------------------------------------
        // Open / close
        // ------------------------------------------------------------------

        public Task OpenAsync(ChatContentView owner, IReadOnlyList<Class_ChatMessage> messages, int startIndex)
        {
            if (owner == null || messages == null || messages.Count == 0) return Task.CompletedTask;
            return OpenCoreAsync(messages, startIndex, owner, null, null);
        }

        /// <summary>
        /// 供非聊天气泡来源（如“查找聊天内容”图片 Tab 的格子 Image）打开预览：
        /// 主窗口模式下进入/返回都使用该来源与 targetResolver 做 ConnectedAnimation。
        /// </summary>
        public Task OpenFromElementAsync(FrameworkElement sourceElement, IReadOnlyList<Class_ChatMessage> messages, int startIndex, Func<string, Task<Image>> targetResolver)
        {
            if (sourceElement == null || messages == null || messages.Count == 0) return Task.CompletedTask;
            return OpenCoreAsync(messages, startIndex, null, sourceElement, targetResolver);
        }

        private async Task OpenCoreAsync(IReadOnlyList<Class_ChatMessage> messages, int startIndex, ChatContentView? owner, FrameworkElement? explicitSourceElement, Func<string, Task<Image>>? targetResolver)
        {
            if (messages == null || messages.Count == 0) return;
            if (startIndex < 0 || startIndex >= messages.Count) startIndex = 0;

            // 返回动画还在播放时等待，但设上限防止旧版 CloseAsync 中断后把这里永久卡死。
            int waitCloseTicks = 0;
            while (_isClosing)
            {
                if (++waitCloseTicks > 20) //改成0.2s
                {
                    Log("OpenCore: _isClosing stuck >1.4s, force reset");
                    _isClosing = false;
                    break;
                }
                await Task.Delay(16);
            }

            if (_isOpen)
            {
                await CloseAsync(animated: false);
            }

            int generation = ++_openGeneration;
            _ownerView = owner;
            _externalTargetResolver = targetResolver;
            _singleImageAnimationSource = null;
            _isClosing = false;

            _isSyncingSelection = true;
            try
            {
                _items.Clear();
                for (int p = 0; p < FirstPhotoIndex; p++)
                {
                    _items.Add(new PhotoPreviewItem { Source = PhotoPlaceholderImage.Create() });
                }
                for (int i = 0; i < messages.Count; i++)
                {
                    var msg = messages[i];
                    if (msg == null) continue;
                    // 缓存文件已被手动删除时 Source 置空（保持空白），避免沿用内存中失效的旧位图
                    bool localAvailable = PhotoCacheHelper.IsPhotoAvailableLocally(msg);
                    _items.Add(new PhotoPreviewItem
                    {
                        MessageId = msg.MessageId ?? string.Empty,
                        Message = msg,
                        Source = localAvailable ? msg.PhotoImage : null
                    });
                }
            }
            finally
            {
                _isSyncingSelection = false;
            }

            Log($"OpenCore enter: total={messages.Count}, items={_items.Count}, startIndex={startIndex}, explicitSource={(explicitSourceElement != null)}");

            if (_items.Count <= FirstPhotoIndex)
            {
                _items.Clear();
                _ownerView = null;
                _externalTargetResolver = null;
                return;
            }

            startIndex = Math.Clamp(startIndex, 0, _items.Count - FirstPhotoIndex - 1);
            _currentIndex = startIndex + FirstPhotoIndex;
            UpdateNavigationButtons();

            // 进入动画必须在预览层显示之前从源元素取源并准备快照。
            ConnectedAnimation? animation = null;
            var startItem = _items[_currentIndex];
            UIElement? source = explicitSourceElement
                ?? (owner != null && !string.IsNullOrEmpty(startItem.MessageId) ? owner.FindPhotoBubbleImage(startItem.MessageId) : null);

            if (source != null)
            {
                if (IsUsableAnimationElement(source, out string sourceDiag))
                {
                    // 每次用唯一 key：未启动的动画若占用固定 key 残留，会导致后续同 key Prepare 失败
                    string enterKey = $"{EnterAnimationKeyBase}_{++_animSeq}";
                    animation = PrepareAnimation(enterKey, source);
                    Log($"OpenCore prepare enter key={enterKey}, prepared={animation != null}, source={sourceDiag}");
                    if (animation != null)
                    {
                        animation.Configuration = new BasicConnectedAnimationConfiguration();
                    }
                }
                else
                {
                    Log($"OpenCore enter skipped: source not usable ({sourceDiag}), msgId={startItem.MessageId}");
                }
            }
            else
            {
                Log($"OpenCore enter skipped: source element null, msgId={startItem.MessageId}, itemSourceNull={startItem.Source == null}");
            }

            ResetBackgroundOverride();
            _isOpen = true;
            SetSystemBackButtonVisibility(true);
            UpdateNavigationButtons();
            UpdateToolbarActions();

            Grid_PhotoStage.Visibility = Visibility.Visible;
            Grid_PhotoBackground.Visibility = Visibility.Visible;
            StartBackgroundFadeIn();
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
                PhotoFlipView.SelectedIndex = _currentIndex;
            }
            finally
            {
                _isSyncingSelection = false;
            }
            PhotoPreviewRoot.UpdateLayout();
            if (animation == null && FindPhotoViewForIndex(_currentIndex) is { } initialView)
            {
                initialView.RefreshPhoto();
                PhotoPreviewRoot.UpdateLayout();
            }

            FocusPreview();

            _ = EnsureItemLoadedAsync(startItem);
            PreloadNeighbors(_currentIndex);

            if (animation != null)
            {
                var view = await WaitForPhotoViewAsync(_currentIndex, generation);
                if (view == null || generation != _openGeneration || !_isOpen)
                {
                    Log($"OpenCore enter aborted after wait: viewNull={view == null}, genMatch={generation == _openGeneration}, isOpen={_isOpen}, msgId={startItem.MessageId}");
                    return;
                }
                bool started = StartAnimation(animation, view.ConnectedTarget);
                TrackEnterAnimation(animation, started);
                Log($"OpenCore enter TryStart={started}, target={(view.ConnectedTarget is FrameworkElement tw ? tw.ActualWidth.ToString("F1") + "x" + tw.ActualHeight.ToString("F1") : "?")}, msgId={startItem.MessageId}");
                if (!started)
                {
                    // 动画没起来时兜底刷新一次目标图，避免源/目标状态残留
                    view.RefreshPhoto();
                }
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
            _externalTargetResolver = null;
            _singleImageAnimationSource = animationSource;
            _isClosing = false;

            // 进入动画必须在预览层显示之前从源元素（如头像 Image）准备快照。
            ConnectedAnimation? animation = null;
            if (animationSource != null && IsUsableAnimationElement(animationSource, out string singleSrcDiag))
            {
                string enterKey = $"{EnterAnimationKeyBase}_{++_animSeq}";
                animation = PrepareAnimation(enterKey, animationSource);
                Log($"OpenSingleImage prepare enter key={enterKey}, prepared={animation != null}");
                if (animation != null)
                {
                    animation.Configuration = new BasicConnectedAnimationConfiguration();
                }
            }

            _isSyncingSelection = true;
            try
            {
                _items.Clear();
                for (int p = 0; p < FirstPhotoIndex; p++)
                {
                    _items.Add(new PhotoPreviewItem { Source = PhotoPlaceholderImage.Create() });
                }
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

            _currentIndex = FirstPhotoIndex;
            ResetBackgroundOverride();
            _isOpen = true;
            SetSystemBackButtonVisibility(true);
            UpdateNavigationButtons();
            UpdateToolbarActions();

            Grid_PhotoStage.Visibility = Visibility.Visible;
            Grid_PhotoBackground.Visibility = Visibility.Visible;
            StartBackgroundFadeIn();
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
                PhotoFlipView.SelectedIndex = FirstPhotoIndex;
            }
            finally
            {
                _isSyncingSelection = false;
            }
            PhotoPreviewRoot.UpdateLayout();

            if (FindPhotoViewForIndex(FirstPhotoIndex) is { } initialView)
            {
                initialView.RefreshPhoto();
                PhotoPreviewRoot.UpdateLayout();
            }

            FocusPreview();

            if (animation != null)
            {
                var view = await WaitForPhotoViewAsync(FirstPhotoIndex, generation);
                if (view == null || generation != _openGeneration || !_isOpen)
                {
                    return;
                }
                TrackEnterAnimation(animation, StartAnimation(animation, view.ConnectedTarget));
            }

            if (generation != _openGeneration || !_isOpen)
            {
                return;
            }
        }

        private void TrackEnterAnimation(ConnectedAnimation animation, bool started)
        {
            if (!started)
            {
                _enterAnimationCompletedTask = null;
                return;
            }
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            animation.Completed += (_, _) => tcs.TrySetResult(true);
            _enterAnimationCompletedTask = tcs.Task;
        }

        public async Task CloseAsync(bool animated = true, bool preserveSwipeY = false)
        {
            if (!_isOpen || _isClosing) return;
            _isClosing = true;

            int generation = ++_openGeneration;
            try
            {
                var item = CurrentItem;
                var owner = _ownerView;
                var externalResolver = _externalTargetResolver;
                var singleAnimationSource = _singleImageAnimationSource;
                _singleImageAnimationSource = null;
                var enterTask = _enterAnimationCompletedTask;
                _enterAnimationCompletedTask = null;

                ConnectedAnimation? animation = null;
                Task<Image?>? targetTask = null;
                PhotoView? exitView = null;
                string exitKey = string.Empty;

                if (animated && item != null && (owner != null || externalResolver != null || singleAnimationSource != null))
                {
                    // 目标定位（含滚入可视区域）先并行开始，动画一拿到目标就立刻启动
                    if (externalResolver != null)
                        targetTask = ResolveExternalTargetSafelyAsync(externalResolver, item.MessageId);
                    else if (owner != null)
                        targetTask = ResolveOwnerTargetSafelyAsync(owner, item.MessageId);

                    var view = FindPhotoViewForIndex(_currentIndex);
                    Log($"CloseAsync exit check: msgId={item.MessageId}, viewNull={view == null}, ready={view?.IsImageReady ?? false}, preserveSwipeY={preserveSwipeY}, hasOwner={owner != null}, hasExternal={externalResolver != null}");
                    if (view != null && view.IsImageReady)
                    {
                        // 进入动画尚未播完就关闭时，同一目标上的退出动画 TryStart 会直接返回 false；先等它收尾（上限 500ms）
                        if (enterTask != null && !enterTask.IsCompleted)
                        {
                            Log("CloseAsync waiting pending enter animation before exit...");
                            await Task.WhenAny(enterTask, Task.Delay(500));
                            if (generation != _openGeneration)
                            {
                                Log("CloseAsync aborted after waiting enter: generation changed");
                                return;
                            }
                        }

                        // 返回时保持当前缩放、位置和下拉位移（烘焙进布局，不闪回适应尺寸/居中）
                        if (preserveSwipeY)
                            view.ResetForDismissTransition();
                        else
                            view.ResetForTransition();
                        PhotoFlipView.UpdateLayout();
                        if (view.IsImageReady)
                        {
                            exitView = view;
                            exitKey = $"{ExitAnimationKeyBase}_{++_animSeq}";
                            animation = PrepareAnimation(exitKey, view.ConnectedTarget);
                            if (animation != null)
                            {
                                animation.Configuration = new DirectConnectedAnimationConfiguration();
                            }
                            Log($"CloseAsync prepare exit key={exitKey}, prepared={animation != null}");
                        }
                    }
                }
                else if (animated && item != null)
                {
                    Log($"CloseAsync exit skipped: no target provider for msgId={item.MessageId}");
                }

                _isOpen = false;
                SetSystemBackButtonVisibility(false);
                UpdateNavigationButtons();

                // 重要：不再在 100ms 后折叠 Grid_PhotoStage。原逻辑会在返回动画尚未结束时折叠掉目标 Image，
                // 直接把衔接动画截断/弄丢；改为等整个返回过程结束统一折叠舞台。
                Task backgroundFadeTask = Task.CompletedTask;
                Task toolbarSlideTask = Task.CompletedTask;
                if (animated)
                {
                    backgroundFadeTask = PlayBackgroundFadeOutAsync();
                    toolbarSlideTask = PlayToolbarSlideOutAsync();
                }
                else
                {
                    StopBackgroundFade();
                    Grid_PhotoBackground.Opacity = 0;
                    StopToolbarSlide();
                    PhotoToolbarTranslate.Y = 0;
                    Grid_PhotoStage.Visibility = Visibility.Collapsed;
                }

                if (animation != null && item != null)
                {
                    if (targetTask != null)
                    {
                        var target = await targetTask;
                        if (generation != _openGeneration)
                        {
                            Log("CloseAsync aborted before StartAnimation: generation changed");
                            return;
                        }
                        string targetDiag = "target is null";
                        if (target != null && IsUsableAnimationElement(target, out targetDiag))
                        {
                            bool started = StartAnimation(animation, target);
                            Log($"CloseAsync exit TryStart={started}, target={targetDiag}, msgId={item.MessageId}");
                            if (!started && exitView != null)
                            {
                                // 偶发第一次 TryStart 被进行中的动画/状态抢占，稍候换唯一 key 重试一次
                                await Task.Delay(80);
                                if (generation != _openGeneration) return;
                                exitKey = $"{ExitAnimationKeyBase}_{++_animSeq}";
                                var retryAnimation = PrepareAnimation(exitKey, exitView.ConnectedTarget);
                                if (retryAnimation != null)
                                {
                                    retryAnimation.Configuration = new DirectConnectedAnimationConfiguration();
                                    bool retryStarted = StartAnimation(retryAnimation, target);
                                    Log($"CloseAsync exit retry TryStart={retryStarted}, key={exitKey}, msgId={item.MessageId}");
                                }
                            }
                        }
                        else
                        {
                            Log($"CloseAsync exit target unusable ({(target == null ? "null" : targetDiag)}), msgId={item.MessageId}");
                        }
                    }
                    else if (singleAnimationSource != null)
                    {
                        bool started = StartAnimation(animation, singleAnimationSource);
                        Log($"CloseAsync exit singleSource TryStart={started}");
                    }
                }

                if (animated)
                {
                    await Task.WhenAll(backgroundFadeTask, toolbarSlideTask);
                    if (generation != _openGeneration)
                    {
                        Log("CloseAsync aborted after fade/slide: generation changed");
                        return;
                    }
                }

                PhotoPreviewRoot.Visibility = Visibility.Collapsed;
                Grid_PhotoStage.Visibility = Visibility.Collapsed;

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
                _externalTargetResolver = null;
                UpdateToolbarActions();
            }
            catch (Exception ex)
            {
                Log("CloseAsync exception: " + ex);
            }
            finally
            {
                // 无论中途是否被 generation 抢占/异常返回，都必须释放 _isClosing，否则下次 OpenAsync 会死等。
                _isClosing = false;
            }
        }

        private static async Task<Image?> ResolveExternalTargetSafelyAsync(Func<string, Task<Image>> resolver, string messageId)
        {
            try { return await resolver(messageId); }
            catch (Exception ex) { Log("ResolveExternalTarget error: " + ex); return null; }
        }

        private static async Task<Image?> ResolveOwnerTargetSafelyAsync(ChatContentView owner, string messageId)
        {
            try { return await owner.EnsurePhotoBubbleImageVisibleAsync(messageId); }
            catch (Exception ex) { Log("EnsurePhotoBubbleImageVisibleAsync error: " + ex); return null; }
        }

        private static bool IsUsableAnimationElement(UIElement element, out string diag)
        {
            if (element is not FrameworkElement fe)
            {
                diag = "not FrameworkElement";
                return false;
            }
            for (var cur = (DependencyObject)fe; cur != null; cur = VisualTreeHelper.GetParent(cur))
            {
                if (cur is FrameworkElement cfe && cfe.Visibility != Visibility.Visible)
                {
                    diag = $"ancestor Visibility={cfe.Visibility}";
                    return false;
                }
            }
            double w = fe.ActualWidth, h = fe.ActualHeight;
            string srcInfo = element is Image img ? (img.Source != null ? "src=ok" : "src=null") : "notImage";
            diag = $"size={w:F1}x{h:F1}, {srcInfo}";
            if (w < 2 || h < 2) return false;
            if (element is Image img2 && img2.Source == null) return false;
            return true;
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

        private static void Log(string message)
        {
            // Trace.WriteLine("[PhotoPreview] " + message);
        }

        private static ConnectedAnimation? PrepareAnimation(string key, UIElement source)
        {
            try
            {
                var service = ConnectedAnimationService.GetForCurrentView();
                var anim = service?.PrepareToAnimate(key, source);
                if (anim == null) Log($"PrepareToAnimate returned null: key={key}");
                return anim;
            }
            catch (Exception ex)
            {
                Log($"PrepareAnimation error key={key}: {ex}");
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
                Log("StartAnimation error: " + ex);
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
            if (index < FirstPhotoIndex || index >= _items.Count) return null;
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

        private async Task EnsureItemLoadedAsync(PhotoPreviewItem item, bool allowDownload = true)
        {
            if (item == null) return;
            var msg = item.Message;
            if (msg == null) return;

            bool localAvailable = PhotoCacheHelper.IsPhotoAvailableLocally(msg);
            if (item.IsLoading)
            {
                // 预加载（仅缓存）尚未结束时切换到该图：记录需要下载升级，加载结束再按允许下载重试
                if (allowDownload && !item.LoadingWithDownload) item.AllowDownloadRequested = true;
                return;
            }
            if (item.Source != null && localAvailable) return;
            if (item.Source != null && !localAvailable)
            {
                // 本地文件已失效（例如预览期间被手动删除）：先清空旧图，需要时重新下载
                item.Source = null;
            }

            item.IsLoading = true;
            item.LoadingWithDownload = allowDownload;
            bool retryWithDownload = false;
            try
            {
                if (msg.StagedLocalFile != null)
                {
                    if (!PhotoCacheHelper.IsStorageFilePresent(msg.StagedLocalFile)) return;
                    using (var stream = await msg.StagedLocalFile.OpenReadAsync())
                    {
                        var bmp = new BitmapImage();
                        await bmp.SetSourceAsync(stream);
                        item.Source = bmp;
                    }
                    return;
                }

                var mode = allowDownload ? PhotoLoadMode.EnsureForOpen : PhotoLoadMode.CacheOnly;
                bool ok = await PhotoCacheHelper.LoadPhotoAsync(msg, mode);
                if (ok && msg.PhotoImage != null)
                {
                    item.Source = msg.PhotoImage;
                }
                else if (!allowDownload)
                {
                    item.Source = null; // 仅预加载缓存时保持空白，等切换到该图再下载
                }
            }
            catch (Exception ex)
            {
                // Debug.WriteLine("PhotoPreview.EnsureItemLoadedAsync error: " + ex);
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
                // 邻图只预热已有缓存，不主动下载缺失图片；真正横滑切换时再由 SelectionChanged 触发下载
                _ = EnsureItemLoadedAsync(_items[index - 1], allowDownload: false);
            }
            if (index >= FirstPhotoIndex && index + 1 < _items.Count)
            {
                _ = EnsureItemLoadedAsync(_items[index + 1], allowDownload: false);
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
            if (index < FirstPhotoIndex)
            {
                // 第 0、1 项是透明占位，禁止翻到；任何原生翻页/选中都弹回当前有效图片。
                _isSyncingSelection = true;
                try
                {
                    PhotoFlipView.SelectedIndex = _currentIndex >= FirstPhotoIndex ? _currentIndex : FirstPhotoIndex;
                }
                finally
                {
                    _isSyncingSelection = false;
                }
                return;
            }
            if (index >= _items.Count) return;

            int previousIndex = _currentIndex;
            _currentIndex = index;
            if (previousIndex != index)
            {
                ResetPhotoViewTransform(previousIndex);
                ResetPhotoViewTransform(index);
            }
            UpdateNavigationButtons();
            UpdateToolbarActions();
            _ = EnsureItemLoadedAsync(_items[index]);
            PreloadNeighbors(index);
        }

        /// <summary>立刻复位指定索引图片的缩放/平移/下拉位移等变换（切图时调用）。</summary>
        private void ResetPhotoViewTransform(int index)
        {
            if (index < FirstPhotoIndex || index >= _items.Count) return;
            FindPhotoViewForIndex(index)?.ResetView();
        }

        private void SelectIndex(int index, bool resetTransform = true)
        {
            if (!_isOpen || index < FirstPhotoIndex || index >= _items.Count) return;
            if (index == _currentIndex && PhotoFlipView.SelectedIndex == index) return;

            // 按钮 / 键盘（左右、PageUp/PageDown、Home/End）与滚轮横滑翻页立刻复位当前图片的缩放、平移与手势位移；
            // 触摸手势滑动翻页传 false，保留 PhotoView 松手后的平滑归位动画（AnimateSwipeBack）。
            if (resetTransform)
            {
                ResetPhotoViewTransform(_currentIndex);
            }

            _currentIndex = index;
            if (PhotoFlipView.SelectedIndex != index)
            {
                PhotoFlipView.SelectedIndex = index;
            }
            if (resetTransform)
            {
                ResetPhotoViewTransform(index);
            }
            UpdateNavigationButtons();
            UpdateToolbarActions();
            _ = EnsureItemLoadedAsync(_items[index]);
            PreloadNeighbors(index);
        }

        private void GoPrevious(bool resetTransform = true)
        {
            if (_currentIndex > FirstPhotoIndex)
            {
                SelectIndex(_currentIndex - 1, resetTransform);
            }
        }

        private void GoNext(bool resetTransform = true)
        {
            if (_currentIndex >= FirstPhotoIndex && _currentIndex < _items.Count - 1)
            {
                SelectIndex(_currentIndex + 1, resetTransform);
            }
        }

        private void PhotoView_SwipeAvailabilityRequested(object sender, PhotoSwipeQueryEventArgs e)
        {
            e.CanSwipe = e.Direction > 0
                ? _currentIndex >= FirstPhotoIndex && _currentIndex < _items.Count - 1
                : _currentIndex > FirstPhotoIndex;
        }

        private void PhotoView_SwipeRequested(object sender, PhotoSwipeEventArgs e)
        {
            if (!_isOpen)
            {
                e.Accepted = false;
                return;
            }

            int before = _currentIndex;
            // 滚轮翻页复位图片缩放与位置；触摸手势翻页不复位，保留松手后的平滑归位动画
            var resetTransform = e.IsWheelNavigation;
            if (e.Direction > 0)
            {
                GoNext(resetTransform);
            }
            else if (e.Direction < 0)
            {
                GoPrevious(resetTransform);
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
            _ = CloseAsync(animated: true, preserveSwipeY: true);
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
                    SelectIndex(FirstPhotoIndex);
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

        /// <summary>每次进入/退出预览时应用 General 中设定的默认背景主题；菜单里的临时切换不写入设置。</summary>
        private void ResetBackgroundOverride()
        {
            PhotoPreviewRoot.RequestedTheme = GeneralSettings.PhotoPreviewElementTheme;
            UpdateBackgroundMenuText();
        }

        private void StopBackgroundFade()
        {
            if (_backgroundFadeStoryboard != null)
            {
                _backgroundFadeStoryboard.Stop();
                _backgroundFadeStoryboard = null;
            }
        }

        /// <summary>与 ToolBar 滑入同源的 0.5s 关键帧动画（PowerEase=6，BeginTime=0），驱动 Grid_PhotoBackground.Opacity。</summary>
        private void AddBackgroundOpacityAnimation(Storyboard storyboard, double from, double to)
        {
            var animation = new DoubleAnimationUsingKeyFrames
            {
                BeginTime = TimeSpan.Zero,
                Duration = new Duration(TimeSpan.FromSeconds(0.15)),
                EnableDependentAnimation = true
            };
            animation.KeyFrames.Add(new EasingDoubleKeyFrame
            {
                KeyTime = KeyTime.FromTimeSpan(TimeSpan.Zero),
                Value = from
            });
            animation.KeyFrames.Add(new EasingDoubleKeyFrame
            {
                KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(0.15)),
                Value = to,
                EasingFunction = new PowerEase { EasingMode = EasingMode.EaseOut, Power = 2 }
            });

            Storyboard.SetTarget(animation, Grid_PhotoBackground);
            Storyboard.SetTargetProperty(animation, "Opacity");
            storyboard.Children.Add(animation);
        }

        private void StartBackgroundFadeIn()
        {
            StopBackgroundFade();
            Grid_PhotoBackground.Opacity = 0;
            var storyboard = new Storyboard();
            AddBackgroundOpacityAnimation(storyboard, 0, 1);
            _backgroundFadeStoryboard = storyboard;
            storyboard.Begin();
        }

        private Task PlayBackgroundFadeOutAsync()
        {
            StopBackgroundFade();
            var storyboard = new Storyboard();
            AddBackgroundOpacityAnimation(storyboard, 1, 0);
            _backgroundFadeStoryboard = storyboard;

            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            storyboard.Completed += (s, e) =>
            {
                if (ReferenceEquals(_backgroundFadeStoryboard, storyboard))
                    _backgroundFadeStoryboard = null;
                tcs.TrySetResult(true);
            };
            storyboard.Begin();
            return tcs.Task;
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
            AddToolbarTranslateAnimation(storyboard, 72, 0, beginSeconds: 0.4);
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
            if (_items.Count <= FirstPhotoIndex) return;

            var args = new PhotoWindowLaunchArgs();
            int startSeedIndex = 0;
            for (int i = FirstPhotoIndex; i < _items.Count; i++)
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

            if (await PhotoWindowPage.OpenAsync(args))
                await CloseAsync(animated: false);
        }

        // ------------------------------------------------------------------
        // Toolbar actions
        // ------------------------------------------------------------------

        /// <summary>点击复制后立即勾选，0.5 秒后自动恢复未勾选；连续点击只延长最后一次计时。</summary>
        private void FlashCopyButtonChecked()
        {
            if (Button_Copy == null) return;
            Button_Copy.IsChecked = false;
            Button_Copy.IsChecked = true;
            if (_copyResetTimer == null)
            {
                // 在点击事件所在 UI 线程创建，保证 Tick 回到同一 Dispatcher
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
                // Debug.WriteLine("PhotoPreview.CopySingleImageToClipboardAsync error: " + ex);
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
                // Debug.WriteLine("PhotoPreview.CopyMessageToClipboardAsync error: " + ex);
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
            Button_Left.IsEnabled = _isOpen && _currentIndex > FirstPhotoIndex;
            Button_Right.IsEnabled = _isOpen && _currentIndex >= FirstPhotoIndex && _currentIndex < _items.Count - 1;
        }

        private void UpdateToolbarActions()
        {
            var item = CurrentItem;
            bool canAct = item != null
                && (item.Message != null || !string.IsNullOrEmpty(item.ImageBase64));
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
            if (MenuButton_OpenInNewWindow != null) MenuButton_OpenInNewWindow.IsEnabled = canAct;
        }
    }
}

using System;
using System.Runtime.CompilerServices;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Media.Imaging;

namespace YunhaiUWP.FluentSheet
{
    /// <summary>Raised when a fit-size swipe wants to move to the previous or next photo.</summary>
    public sealed class PhotoSwipeEventArgs : EventArgs
    {
        public PhotoSwipeEventArgs(int direction, bool isWheelNavigation = false)
        {
            Direction = direction;
            IsWheelNavigation = isWheelNavigation;
        }

        /// <summary>-1 for the previous photo, +1 for the next one.</summary>
        public int Direction { get; }

        /// <summary>True when paging was triggered by horizontal wheel / touchpad scroll rather than a touch drag.</summary>
        public bool IsWheelNavigation { get; }

        /// <summary>Set by the owner when the navigation actually happened.</summary>
        public bool Accepted { get; set; }
    }

    /// <summary>Raised during a fit-size horizontal drag to ask whether paging in that direction is possible.</summary>
    public sealed class PhotoSwipeQueryEventArgs : EventArgs
    {
        public PhotoSwipeQueryEventArgs(int direction)
        {
            Direction = direction;
        }

        /// <summary>-1 for the previous photo, +1 for the next one.</summary>
        public int Direction { get; }

        /// <summary>Set by the owner when a photo exists in that direction.</summary>
        public bool CanSwipe { get; set; }
    }

    /// <summary>Raised during a fit-size vertical drag to ask whether downward dismissal is enabled.</summary>
    public sealed class PhotoDismissQueryEventArgs : EventArgs
    {
        /// <summary>Set by the owner to false to keep the photo pinned at Y=0 during a downward drag.</summary>
        public bool CanDismiss { get; set; } = true;
    }

    /// <summary>Raised when a downward swipe at fit size wants to return to the gallery.</summary>
    public sealed class PhotoDismissEventArgs : EventArgs
    {
        /// <summary>Set by the owner when the gallery transition actually started.</summary>
        public bool Accepted { get; set; }
    }

    /// <summary>
    /// A lightweight photo canvas that keeps the image fitted to the viewport and adds
    /// cursor-anchored zooming, panning, pinch-to-zoom, double-tap zoom and touch swipe navigation.
    /// Ported from App1's PhotoView for UWP.
    /// </summary>
    public sealed partial class PhotoView : UserControl
    {
        public const double MinZoom = 1.0;
        public const double MaxZoom = 8.0;

        private double _fallbackNaturalWidth;
        private double _fallbackNaturalHeight;
        private double _rotatedWidth;
        private double _rotatedHeight;
        private bool _suppressZoomLink;
        private bool _isManipulating;
        private bool _pinchGesture;
        private double _swipeOffsetX;
        private double _swipeRawOffsetX;
        private double _wheelNavAccumulator;
        private bool _swipePagingTriggered;
        private bool _swipePagingAccepted;
        private Storyboard _snapBackStoryboard;
        private DispatcherTimer _tapTimer;
        private uint _tapPointerId;
        private bool _hasTapPointer;
        private bool _isTapCandidate;
        private Point _tapStartPoint;

        private enum FitSwipeAxis { None, Horizontal, Vertical }
        private FitSwipeAxis _fitSwipeAxis;
        private double _gestureTotalX;
        private double _gestureTotalY;
        private double _dismissRawOffsetY;
        private double _dismissOffsetY;
        private bool _dismissSwipeAllowed = true;
        private bool _dismissHandled;
        private bool _dismissAccepted;
        // 转场前把缩放/位移烘焙进布局尺寸后，记录原始适应尺寸，ResetView/ApplyBaseLayout 时还原
        private bool _isVisualBakedIntoLayout;
        private double _bakedBaseWidth;
        private double _bakedBaseHeight;

        private const double SwipeInertiaDeceleration = 0.006;
        private const double DismissThresholdRatio = 0.25;
        private const double FitGestureAxisLock = 4.0;

        /// <summary>
        /// Decode state remembered per bitmap. FlipView recycles its containers and a cached
        /// BitmapImage does not raise ImageOpened again when it is attached to another Image,
        /// so the viewer tracks readiness on the bitmap itself instead of on the Image control.
        /// </summary>
        private sealed class BitmapLoadState
        {
            public bool Opened;
            public bool Failed;
            public event EventHandler Changed;

            public BitmapLoadState(BitmapImage bitmap)
            {
                bitmap.ImageOpened += (_, _) =>
                {
                    if (Opened) return;
                    Opened = true;
                    Changed?.Invoke(this, EventArgs.Empty);
                };
                bitmap.ImageFailed += (_, _) =>
                {
                    if (Failed) return;
                    Failed = true;
                    Changed?.Invoke(this, EventArgs.Empty);
                };
            }
        }

        private static readonly ConditionalWeakTable<BitmapImage, BitmapLoadState> BitmapStates = new();
        private BitmapLoadState _loadState;
        private BitmapImage _loadStateBitmap;

        public PhotoView()
        {
            InitializeComponent();
            // All manipulations are handled on Root (ManipulationMode=All) so two-finger
            // pinch zoom works at any zoom level and the FlipView's own touch paging never
            // sees the gesture. At fit size a one-finger horizontal drag accumulates travel
            // and releases into navigation.
            Loaded += PhotoView_Loaded;
            Unloaded += PhotoView_Unloaded;
        }

        public event EventHandler ZoomChanged;

        /// <summary>Raised at the end of a fit-size swipe; set Accepted when navigation ran.</summary>
        public event EventHandler<PhotoSwipeEventArgs> SwipeRequested;

        /// <summary>Raised during a fit-size horizontal drag to query whether an adjacent photo exists.</summary>
        public event EventHandler<PhotoSwipeQueryEventArgs> SwipeAvailabilityRequested;

        /// <summary>Raised during a fit-size vertical drag to query whether downward dismissal is enabled.</summary>
        public event EventHandler<PhotoDismissQueryEventArgs> DismissAvailabilityRequested;

        /// <summary>Raised at the end of a downward fit-size swipe; set Accepted when leaving the viewer.</summary>
        public event EventHandler<PhotoDismissEventArgs> DismissRequested;

        /// <summary>Raised at the end of a single tap when <see cref="IsTapToDismissEnabled"/> is true.</summary>
        public event EventHandler SingleTapped;

        /// <summary>When true, a single tap on the gesture layer raises <see cref="SingleTapped"/>.</summary>
        public bool IsTapToDismissEnabled
        {
            get => (bool)GetValue(IsTapToDismissEnabledProperty);
            set => SetValue(IsTapToDismissEnabledProperty, value);
        }

        public static readonly DependencyProperty IsTapToDismissEnabledProperty = DependencyProperty.Register(
            nameof(IsTapToDismissEnabled), typeof(bool), typeof(PhotoView), new PropertyMetadata(false));

        /// <summary>Visual used as the destination of the connected animation.</summary>
        public UIElement ConnectedTarget => PhotoImage;

        /// <summary>True when the decoded photo is actually on screen and can be animated to/from.</summary>
        public bool IsImageReady => PhotoImage.Opacity > 0.99 && PhotoImage.ActualWidth > 1 && PhotoImage.ActualHeight > 1;

        public ImageSource Source
        {
            get => (ImageSource)GetValue(SourceProperty);
            set => SetValue(SourceProperty, value);
        }

        public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
            nameof(Source), typeof(ImageSource), typeof(PhotoView), new PropertyMetadata(null, OnSourceChanged));

        public double ImageRotation
        {
            get => (double)GetValue(ImageRotationProperty);
            set => SetValue(ImageRotationProperty, value);
        }

        public static readonly DependencyProperty ImageRotationProperty = DependencyProperty.Register(
            nameof(ImageRotation), typeof(double), typeof(PhotoView), new PropertyMetadata(0.0, OnRotationChanged));

        public double Zoom
        {
            get => (double)GetValue(ZoomProperty);
            set => SetValue(ZoomProperty, value);
        }

        public static readonly DependencyProperty ZoomProperty = DependencyProperty.Register(
            nameof(Zoom), typeof(double), typeof(PhotoView), new PropertyMetadata(1.0, OnZoomChanged));

        public double OffsetX
        {
            get => (double)GetValue(OffsetXProperty);
            set => SetValue(OffsetXProperty, value);
        }

        public static readonly DependencyProperty OffsetXProperty = DependencyProperty.Register(
            nameof(OffsetX), typeof(double), typeof(PhotoView), new PropertyMetadata(0.0, OnOffsetChanged));

        public double OffsetY
        {
            get => (double)GetValue(OffsetYProperty);
            set => SetValue(OffsetYProperty, value);
        }

        public static readonly DependencyProperty OffsetYProperty = DependencyProperty.Register(
            nameof(OffsetY), typeof(double), typeof(PhotoView), new PropertyMetadata(0.0, OnOffsetChanged));

        public double NaturalWidth
        {
            get => (double)GetValue(NaturalWidthProperty);
            set => SetValue(NaturalWidthProperty, value);
        }

        public static readonly DependencyProperty NaturalWidthProperty = DependencyProperty.Register(
            nameof(NaturalWidth), typeof(double), typeof(PhotoView), new PropertyMetadata(0.0, OnNaturalSizeChanged));

        public double NaturalHeight
        {
            get => (double)GetValue(NaturalHeightProperty);
            set => SetValue(NaturalHeightProperty, value);
        }

        public static readonly DependencyProperty NaturalHeightProperty = DependencyProperty.Register(
            nameof(NaturalHeight), typeof(double), typeof(PhotoView), new PropertyMetadata(0.0, OnNaturalSizeChanged));

        private static void OnSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((PhotoView)d).ApplySource(e.NewValue as ImageSource);
        }

        private static void OnRotationChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var view = (PhotoView)d;
            view.ResetView();
            view.ApplyBaseLayout();
        }

        private static void OnZoomChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var view = (PhotoView)d;
            var oldZoom = (double)e.OldValue;
            var newZoom = (double)e.NewValue;

            if (!view._suppressZoomLink)
            {
                if (newZoom <= MinZoom + 0.0001)
                {
                    view.SetOffsetsInternal(0, 0, newZoom);
                }
                else
                {
                    var ratio = oldZoom > 0 ? newZoom / oldZoom : 1;
                    view.SetOffsetsInternal(view.OffsetX * ratio, view.OffsetY * ratio, newZoom);
                }
                view.ZoomChanged?.Invoke(view, EventArgs.Empty);
            }

            view.UpdateTransforms();
        }

        private static void OnOffsetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((PhotoView)d).UpdateTransforms();
        }

        private static void OnNaturalSizeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var view = (PhotoView)d;
            view.ApplyBaseLayout();
        }

        private void PhotoView_Loaded(object sender, RoutedEventArgs e)
        {
            RefreshPhoto();
        }

        /// <summary>
        /// FlipView 可能复用同一个 PhotoView 容器；同一 BitmapImage 再次绑定不会触发
        /// Source 的变更回调，因此需要显式重新应用来源并复位缩放/变换。
        /// </summary>
        public void RefreshPhoto()
        {
            PhotoImage.Margin = new Thickness(0);
            ApplySource(Source);
            ApplyBaseLayout();
            UpdateTransforms();
        }

        private void PhotoView_Unloaded(object sender, RoutedEventArgs e)
        {
            CancelPendingTap();
            _isManipulating = false;
            _pinchGesture = false;
            SnapSwipeBackImmediately();
        }

        private void DetachBitmapState()
        {
            if (_loadState != null)
            {
                _loadState.Changed -= LoadState_Changed;
            }
            _loadState = null;
            _loadStateBitmap = null;
        }

        private void LoadState_Changed(object sender, EventArgs e)
        {
            if (!ReferenceEquals(sender, _loadState) || _loadState == null)
            {
                return;
            }
            if (_loadState.Failed)
            {
                ApplyLoadFailure();
            }
            else if (_loadState.Opened)
            {
                ApplyLoadSuccess(_loadStateBitmap);
            }
        }

        private void ApplySource(ImageSource source)
        {
            DetachBitmapState();
            SnapSwipeBackImmediately();
            _fallbackNaturalWidth = 0;
            _fallbackNaturalHeight = 0;
            ErrorPanel.Visibility = Visibility.Collapsed;
            PhotoImage.Source = source;

            if (source == null)
            {
                PhotoImage.Opacity = 0;
                LoadingRing.IsActive = false;
                LoadingRing.Visibility = Visibility.Collapsed;
            }
            else if (source is BitmapImage bitmap)
            {
                var state = BitmapStates.GetValue(bitmap, key => new BitmapLoadState(key));
                _loadState = state;
                _loadStateBitmap = bitmap;
                state.Changed += LoadState_Changed;

                if (state.Failed)
                {
                    ApplyLoadFailure();
                }
                else if (state.Opened || (bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0))
                {
                    ApplyLoadSuccess(bitmap);
                }
                else
                {
                    ShowLoading();
                }
            }
            else
            {
                ShowLoading();
            }

            ResetView();
            ApplyBaseLayout();
        }

        private void ShowLoading()
        {
            PhotoImage.Opacity = 0;
            ErrorPanel.Visibility = Visibility.Collapsed;
            LoadingRing.IsActive = true;
            LoadingRing.Visibility = Visibility.Visible;
        }

        private void ApplyLoadSuccess(BitmapImage bitmap)
        {
            LoadingRing.IsActive = false;
            LoadingRing.Visibility = Visibility.Collapsed;
            ErrorPanel.Visibility = Visibility.Collapsed;
            PhotoImage.Opacity = 1;

            if ((NaturalWidth <= 0 || NaturalHeight <= 0) && bitmap != null && bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0)
            {
                _fallbackNaturalWidth = bitmap.PixelWidth;
                _fallbackNaturalHeight = bitmap.PixelHeight;
            }

            ApplyBaseLayout();
        }

        private void ApplyLoadFailure()
        {
            LoadingRing.IsActive = false;
            LoadingRing.Visibility = Visibility.Collapsed;
            PhotoImage.Opacity = 0;
            ErrorPanel.Visibility = Visibility.Visible;
        }

        private void PhotoImage_ImageOpened(object sender, RoutedEventArgs e)
        {
            ApplyLoadSuccess(PhotoImage.Source as BitmapImage);
        }

        private void PhotoImage_ImageFailed(object sender, ExceptionRoutedEventArgs e)
        {
            if (_loadState != null)
            {
                _loadState.Failed = true;
            }
            ApplyLoadFailure();
        }

        private void ApplyBaseLayout()
        {
            // 返回转场中（缩放/平移已烘焙进布局）若再触发布局重算（Root_SizeChanged / ImageOpened / NaturalSizeChanged），
            // 不要用适应尺寸覆盖掉烘焙后的宽高与位置，否则画面会突然缩回适应尺寸并错位；等 ResetView/RefreshPhoto 还原。
            if (_isVisualBakedIntoLayout)
            {
                return;
            }

            var viewportWidth = Root.ActualWidth;
            var viewportHeight = Root.ActualHeight;
            if (viewportWidth <= 1 || viewportHeight <= 1)
            {
                return;
            }

            var naturalWidth = NaturalWidth > 0 ? NaturalWidth : _fallbackNaturalWidth;
            var naturalHeight = NaturalHeight > 0 ? NaturalHeight : _fallbackNaturalHeight;
            if (naturalWidth <= 0 || naturalHeight <= 0)
            {
                naturalWidth = 1600;
                naturalHeight = 900;
            }

            // For quarter turns the available area effectively swaps width and height, so the
            // rotated picture still fits the stage at 100% instead of overflowing the viewport.
            var quarterTurn = IsQuarterTurn(ImageRotation);
            var availableWidth = quarterTurn ? viewportHeight : viewportWidth;
            var availableHeight = quarterTurn ? viewportWidth : viewportHeight;

            var fit = Math.Min(availableWidth / naturalWidth, availableHeight / naturalHeight);
            if (double.IsNaN(fit) || double.IsInfinity(fit) || fit <= 0)
            {
                fit = 1;
            }

            var layoutWidth = naturalWidth * fit;
            var layoutHeight = naturalHeight * fit;

            PhotoImage.Width = layoutWidth;
            PhotoImage.Height = layoutHeight;
            _isVisualBakedIntoLayout = false;
            _rotatedWidth = quarterTurn ? layoutHeight : layoutWidth;
            _rotatedHeight = quarterTurn ? layoutWidth : layoutHeight;

            SetOffsetsInternal(OffsetX, OffsetY, Zoom);
            UpdateTransforms();
        }

        private static bool IsQuarterTurn(double angle)
        {
            var normalized = NormalizeAngle(angle);
            var quarter = (int)Math.Round(normalized / 90.0);
            return quarter % 2 != 0;
        }

        private static double NormalizeAngle(double angle)
        {
            angle %= 360.0;
            if (angle < 0)
            {
                angle += 360.0;
            }
            return angle;
        }

        private void Root_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            ApplyBaseLayout();
        }

        public void ResetView()
        {
            if (_isVisualBakedIntoLayout)
            {
                PhotoImage.Width = _bakedBaseWidth;
                PhotoImage.Height = _bakedBaseHeight;
                _isVisualBakedIntoLayout = false;
            }
            PhotoImage.Margin = new Thickness(0);
            SnapSwipeBackImmediately();
            _suppressZoomLink = true;
            try
            {
                if (Math.Abs(Zoom - 1.0) > 0.0001)
                {
                    SetValue(ZoomProperty, 1.0);
                }
            }
            finally
            {
                _suppressZoomLink = false;
            }

            SetOffsetsInternal(0, 0, 1.0);
            UpdateTransforms();
            ZoomChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// 转场前不要直接清掉缩放/位置：把当前视觉变换（放大 Scale、平移 Offset、下拉位移）
        /// 烘焙进 PhotoImage 的布局尺寸（Width/Height = 适应尺寸 × zoom）和 Margin 平移，
        /// 再把 RenderTransform 归零。画面原地完全不动，且 ConnectedAnimation 按布局矩形起跳时
        /// 起点就是当前的放大比例与位置（UWP ConnectedAnimation 会忽略 RenderTransform）。
        /// </summary>
        private void BakeTransformIntoLayout()
        {
            double zoom = Math.Clamp(Zoom, MinZoom, MaxZoom);
            double translateX = PhotoTranslate != null ? PhotoTranslate.X : 0;
            double translateY = PhotoTranslate != null ? PhotoTranslate.Y : 0;

            double baseW = PhotoImage.Width > 1 ? PhotoImage.Width : PhotoImage.ActualWidth;
            double baseH = PhotoImage.Height > 1 ? PhotoImage.Height : PhotoImage.ActualHeight;
            if (baseW <= 1 || baseH <= 1)
            {
                return;
            }
            if (_isVisualBakedIntoLayout)
            {
                // 已经烘焙过（例如重复调用），避免在已放大尺寸上再次乘 zoom
                baseW = _bakedBaseWidth;
                baseH = _bakedBaseHeight;
            }

            _bakedBaseWidth = baseW;
            _bakedBaseHeight = baseH;

            // 停掉回弹动画并清掉手势位移/缩放/Offset（旋转保留，不影响缩放与位置）
            SnapSwipeBackImmediately();
            _suppressZoomLink = true;
            try
            {
                if (Math.Abs(Zoom - 1.0) > 0.0001)
                {
                    SetValue(ZoomProperty, 1.0);
                }
            }
            finally
            {
                _suppressZoomLink = false;
            }
            SetOffsetsInternal(0, 0, 1.0);

            // 缩放 → 布局宽高；平移 → Margin（Top/Bottom、Left/Right 正负相抵，中心平移而尺寸不变）
            PhotoImage.Width = baseW * zoom;
            PhotoImage.Height = baseH * zoom;
            PhotoImage.Margin = Math.Abs(translateX) > 0.01 || Math.Abs(translateY) > 0.01
                ? new Thickness(translateX, translateY, -translateX, -translateY)
                : new Thickness(0);
            _isVisualBakedIntoLayout = true;

            UpdateTransforms();
            PhotoImage.UpdateLayout();
        }

        /// <summary>
        /// 普通返回（Esc / 返回按钮 / 点击 / 单击）转场前调用：不改动任何属性，
        /// 直接保留当前的 RenderTransform（缩放/平移/下拉位移），不闪回适应尺寸居中态。
        /// </summary>
        public void ResetForTransition()
        {
        }

        /// <summary>下滑达到阈值松手关闭时调用：仅此路径把当前缩放/位置/松手 Y 烘焙进布局，避免闪回。</summary>
        public void ResetForDismissTransition()
        {
            BakeTransformIntoLayout();
        }

        public void SetZoomAt(Point viewportPoint, double targetZoom)
        {
            var newZoom = Math.Clamp(targetZoom, MinZoom, MaxZoom);
            var currentZoom = Math.Clamp(Zoom, MinZoom, MaxZoom);
            var width = Root.ActualWidth;
            var height = Root.ActualHeight;
            if (width <= 1 || height <= 1)
            {
                return;
            }

            var ratio = newZoom / currentZoom;
            var centerX = width / 2.0;
            var centerY = height / 2.0;

            // Keep the picture point under the cursor fixed while the scale changes.
            var newOffsetX = (viewportPoint.X - centerX) - ratio * (viewportPoint.X - centerX - OffsetX);
            var newOffsetY = (viewportPoint.Y - centerY) - ratio * (viewportPoint.Y - centerY - OffsetY);

            if (newZoom <= MinZoom + 0.0001)
            {
                newZoom = MinZoom;
                newOffsetX = 0;
                newOffsetY = 0;
            }

            _suppressZoomLink = true;
            try
            {
                SetValue(ZoomProperty, newZoom);
            }
            finally
            {
                _suppressZoomLink = false;
            }

            SetOffsetsInternal(newOffsetX, newOffsetY, newZoom);
            UpdateTransforms();
            ZoomChanged?.Invoke(this, EventArgs.Empty);
        }

        private void SetOffsetsInternal(double x, double y, double? zoomOverride = null)
        {
            var zoom = zoomOverride ?? Zoom;
            var viewportWidth = Root.ActualWidth;
            var viewportHeight = Root.ActualHeight;

            var maxX = Math.Max(0, (_rotatedWidth * zoom - viewportWidth) / 2.0);
            var maxY = Math.Max(0, (_rotatedHeight * zoom - viewportHeight) / 2.0);

            if (double.IsNaN(x) || double.IsInfinity(x)) x = 0;
            if (double.IsNaN(y) || double.IsInfinity(y)) y = 0;

            x = Math.Clamp(x, -maxX, maxX);
            y = Math.Clamp(y, -maxY, maxY);

            if (Math.Abs(OffsetX - x) > 0.01)
            {
                SetValue(OffsetXProperty, x);
            }
            if (Math.Abs(OffsetY - y) > 0.01)
            {
                SetValue(OffsetYProperty, y);
            }
        }

        private void UpdateTransforms()
        {
            if (PhotoScale == null || PhotoRotate == null || PhotoTranslate == null)
            {
                return;
            }

            var zoom = Math.Clamp(Zoom, MinZoom, MaxZoom);
            var atFitScale = zoom <= 1.001;
            PhotoScale.ScaleX = zoom;
            PhotoScale.ScaleY = zoom;
            PhotoRotate.Angle = NormalizeAngle(ImageRotation);
            // 缩放状态下取 Offset；适应尺寸时保留拖拽阻尼位移。
            PhotoTranslate.X = (atFitScale ? 0 : OffsetX) + _swipeOffsetX;
            PhotoTranslate.Y = (atFitScale ? 0 : OffsetY) + _dismissOffsetY;
        }

        private void Root_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
        {
            var point = e.GetCurrentPoint(this);
            var delta = point.Properties.MouseWheelDelta;
            if (delta == 0)
            {
                return;
            }

            // Horizontal scroll: touchpad horizontal wheel, or Shift + vertical mouse wheel.
            var isHorizontalWheel = point.Properties.IsHorizontalMouseWheel;
            var shiftDown = e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift);
            if (isHorizontalWheel || shiftDown)
            {
                // Positive horizontal delta scrolls right -> next photo; negative -> previous.
                var horizontalDelta = isHorizontalWheel ? delta : -delta;
                HandleHorizontalWheelNavigation(horizontalDelta);
                e.Handled = true;
                return;
            }

            var factor = Math.Pow(1.18, delta / 120.0);
            SetZoomAt(point.Position, Zoom * factor);
            e.Handled = true;
        }

        private void HandleHorizontalWheelNavigation(double horizontalDelta)
        {
            if (horizontalDelta == 0)
            {
                return;
            }

            if (Math.Sign(horizontalDelta) != Math.Sign(_wheelNavAccumulator))
            {
                _wheelNavAccumulator = 0;
            }
            _wheelNavAccumulator += horizontalDelta;

            // 触控板横滑阈值取实际窗口宽度的一半
            var wheelStep = Math.Max(Root.ActualWidth, 1) * 0.8;
            if (Math.Abs(_wheelNavAccumulator) < wheelStep)
            {
                return;
            }

            var direction = _wheelNavAccumulator > 0 ? 1 : -1;
            _wheelNavAccumulator = 0;
            RequestSwipe(direction, isWheelNavigation: true);
        }

        private void Root_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            if (!IsTapToDismissEnabled)
            {
                return;
            }

            var point = e.GetCurrentPoint(Root);
            if (point.Properties.IsRightButtonPressed)
            {
                CancelPendingTap();
                return;
            }

            // 多指按下（即将捏合）时不再当作单击。
            if (_hasTapPointer && _tapPointerId != e.Pointer.PointerId)
            {
                CancelPendingTap();
                return;
            }

            StopTapTimer();
            _tapPointerId = e.Pointer.PointerId;
            _hasTapPointer = true;
            _isTapCandidate = true;
            _tapStartPoint = point.Position;
        }

        private void Root_PointerMoved(object sender, PointerRoutedEventArgs e)
        {
            if (!_hasTapPointer || !_isTapCandidate || e.Pointer.PointerId != _tapPointerId)
            {
                return;
            }

            var position = e.GetCurrentPoint(Root).Position;
            var dx = position.X - _tapStartPoint.X;
            var dy = position.Y - _tapStartPoint.Y;
            if (dx * dx + dy * dy > 10.0 * 10.0)
            {
                _isTapCandidate = false;
            }
        }

        private void Root_PointerReleased(object sender, PointerRoutedEventArgs e)
        {
            if (!_hasTapPointer || e.Pointer.PointerId != _tapPointerId)
            {
                return;
            }

            bool candidate = _isTapCandidate && IsTapToDismissEnabled && !_pinchGesture;
            _hasTapPointer = false;
            _isTapCandidate = false;

            if (candidate)
            {
                // 延迟一点等待第二次点击，避免双击缩放时误触发单击退出。
                _tapTimer ??= CreateTapTimer();
                _tapTimer.Stop();
                _tapTimer.Start();
            }
        }

        private void Root_PointerCanceled(object sender, PointerRoutedEventArgs e)
        {
            if (_hasTapPointer && e.Pointer.PointerId == _tapPointerId)
            {
                CancelPendingTap();
            }
        }

        private void Root_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
        {
            if (_hasTapPointer && e.Pointer.PointerId == _tapPointerId)
            {
                CancelPendingTap();
            }
        }

        private DispatcherTimer CreateTapTimer()
        {
            var timer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(120)
            };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                if (IsTapToDismissEnabled)
                {
                    SingleTapped?.Invoke(this, EventArgs.Empty);
                }
            };
            return timer;
        }

        private void StopTapTimer()
        {
            _tapTimer?.Stop();
        }

        private void CancelPendingTap()
        {
            _hasTapPointer = false;
            _isTapCandidate = false;
            StopTapTimer();
        }

        private void Root_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            CancelPendingTap();
            var position = e.GetPosition(this);
            if (Zoom > 1.01)
            {
                ResetView();
            }
            else
            {
                SetZoomAt(position, 2.4);
            }
            e.Handled = true;
        }

        // ------------------------------------------------------------------
        // Manipulations: pinch zoom, zoomed panning, fit-size swipe
        // ------------------------------------------------------------------

        private void StopSnapBack()
        {
            if (_snapBackStoryboard != null)
            {
                _snapBackStoryboard.Stop();
                _snapBackStoryboard = null;
            }
        }

        private void SnapSwipeBackImmediately()
        {
            StopSnapBack();
            bool changed = false;
            if (_swipeRawOffsetX != 0)
            {
                _swipeRawOffsetX = 0;
                changed = true;
            }
            if (_swipeOffsetX != 0)
            {
                _swipeOffsetX = 0;
                changed = true;
            }
            if (_dismissRawOffsetY != 0)
            {
                _dismissRawOffsetY = 0;
                changed = true;
            }
            if (_dismissOffsetY != 0)
            {
                _dismissOffsetY = 0;
                changed = true;
            }
            if (changed)
            {
                UpdateTransforms();
            }
        }

        /// <summary>Horizontal swipe distance needed to switch photos.</summary>
        private double SwipePageDistance()
        {
            var width = Math.Max(Root.ActualWidth, 1);
            return Math.Min(110.0, width * 0.18);
        }

        /// <summary>
        /// Signed distance an inertial fling is projected to travel under the given deceleration
        /// (pixels/ms²), based on the release velocity in pixels/ms.
        /// </summary>
        private static double ProjectInertiaDeltaX(double velocityX, double deceleration)
        {
            if (deceleration <= 0)
            {
                return 0;
            }
            return velocityX * Math.Abs(velocityX) / (2.0 * deceleration);
        }

        private double SwipeProjectedDeltaX(double velocityX)
        {
            return _swipeRawOffsetX + ProjectInertiaDeltaX(velocityX, SwipeInertiaDeceleration);
        }

        private bool TryTriggerSwipeFromProjectedDelta(double projectedDeltaX)
        {
            if (Math.Abs(projectedDeltaX) < SwipePageDistance())
            {
                return false;
            }

            var direction = projectedDeltaX < 0 ? 1 : -1;
            // 归位动画与切图同时启动：先让原图以动画滑回中心，再请求翻页，
            // 不再用 ResetSwipeOffsetNow 瞬间归位。
            AnimateSwipeBack();
            _swipePagingAccepted = RequestSwipe(direction);
            _swipePagingTriggered = true;
            return true;
        }

        private void EvaluateDismiss(double velocityY)
        {
            if (!_dismissSwipeAllowed)
            {
                _dismissRawOffsetY = 0;
                _dismissOffsetY = 0;
                return;
            }
            _dismissHandled = true;
            _dismissAccepted = false;
            if (_dismissRawOffsetY <= 0.5)
            {
                return;
            }

            var height = Math.Max(Root.ActualHeight, 1.0);
            var projected = _dismissRawOffsetY
                + ProjectInertiaDeltaX(velocityY, SwipeInertiaDeceleration);
            if (projected >= height * DismissThresholdRatio)
            {
                var args = new PhotoDismissEventArgs();
                DismissRequested?.Invoke(this, args);
                _dismissAccepted = args.Accepted;
            }
        }

        private void ResetSwipeOffsetNow()
        {
            StopSnapBack();
            _swipeOffsetX = 0;
            _swipeRawOffsetX = 0;
            _dismissOffsetY = 0;
            _dismissRawOffsetY = 0;
            UpdateTransforms();
        }

        private bool RequestSwipe(int direction, bool isWheelNavigation = false)
        {
            var args = new PhotoSwipeEventArgs(direction, isWheelNavigation);
            SwipeRequested?.Invoke(this, args);
            return args.Accepted;
        }

        private bool CanSwipe(int direction)
        {
            var args = new PhotoSwipeQueryEventArgs(direction);
            SwipeAvailabilityRequested?.Invoke(this, args);
            return args.CanSwipe;
        }

        /// <summary>
        /// 水平拖动时用阻尼位移表示跟手：趋近于 a = 高度 * ratio 但不会超过，
        /// 即 mH = -(a * (-1 / (|mH| / a + 1) + 1))，保留滑动方向。
        /// </summary>
        private double ApplySwipeResistance(double rawOffsetX, double ratio)
        {
            if (Math.Abs(rawOffsetX) < 0.001)
            {
                return 0;
            }

            double a = Math.Max(Root.ActualHeight * ratio, 1.0);
            double distance = Math.Abs(rawOffsetX);
            double resisted = -(a * (-1.0 / (distance / a + 1.0) + 1.0));
            return Math.Sign(rawOffsetX) * Math.Abs(resisted);
        }

        private double ComputeHorizontalSwipeOffset(double rawOffsetX)
        {
            if (Math.Abs(rawOffsetX) < 0.001)
            {
                return 0;
            }

            // 向左拖动（raw < 0）请求下一张；向右拖动（raw > 0）请求上一张。
            int direction = rawOffsetX < 0 ? 1 : -1;
            // 首尾到达尽头时阻尼更大（0.2），中间照片用 0.4。
            double ratio = CanSwipe(direction) ? 0.1 : 0.4;
            return ApplySwipeResistance(rawOffsetX, ratio);
        }

        /// <summary>Eases the photo back to the centre when a swipe did not switch photos.</summary>
        private void AnimateSwipeBack()
        {
            StopSnapBack();
            _swipeOffsetX = 0;
            _swipeRawOffsetX = 0;
            var from = PhotoTranslate.X;
            if (Math.Abs(from - OffsetX) < 0.5)
            {
                UpdateTransforms();
                return;
            }

            var animation = new DoubleAnimation
            {
                From = from,
                To = OffsetX,
                Duration = new Duration(TimeSpan.FromMilliseconds(200)),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(animation, PhotoTranslate);
            Storyboard.SetTargetProperty(animation, "X");

            var storyboard = new Storyboard();
            storyboard.Children.Add(animation);
            storyboard.Completed += (_, _) =>
            {
                if (ReferenceEquals(_snapBackStoryboard, storyboard))
                {
                    storyboard.Stop();
                    _snapBackStoryboard = null;
                }
                UpdateTransforms();
            };
            _snapBackStoryboard = storyboard;
            storyboard.Begin();
        }

        /// <summary>Eases the photo back to the centre when a downward swipe did not dismiss.</summary>
        private void AnimateDismissBack()
        {
            StopSnapBack();
            _dismissOffsetY = 0;
            _dismissRawOffsetY = 0;
            var from = PhotoTranslate.Y;
            var to = OffsetY;
            if (Math.Abs(from - to) < 0.5)
            {
                UpdateTransforms();
                return;
            }

            var animation = new DoubleAnimation
            {
                From = from,
                To = to,
                Duration = new Duration(TimeSpan.FromMilliseconds(200)),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(animation, PhotoTranslate);
            Storyboard.SetTargetProperty(animation, "Y");

            var storyboard = new Storyboard();
            storyboard.Children.Add(animation);
            storyboard.Completed += (_, _) =>
            {
                if (ReferenceEquals(_snapBackStoryboard, storyboard))
                {
                    storyboard.Stop();
                    _snapBackStoryboard = null;
                }
                UpdateTransforms();
            };
            _snapBackStoryboard = storyboard;
            storyboard.Begin();
        }

        private void Root_ManipulationStarted(object sender, ManipulationStartedRoutedEventArgs e)
        {
            _isManipulating = true;
            _pinchGesture = false;
            _swipePagingTriggered = false;
            _swipePagingAccepted = false;
            _swipeOffsetX = 0;
            _swipeRawOffsetX = 0;
            _fitSwipeAxis = FitSwipeAxis.None;
            _gestureTotalX = 0;
            _gestureTotalY = 0;
            _dismissRawOffsetY = 0;
            _dismissOffsetY = 0;
            _dismissSwipeAllowed = true;
            _dismissHandled = false;
            _dismissAccepted = false;
            if (_snapBackStoryboard != null)
            {
                StopSnapBack();
                UpdateTransforms();
            }
        }

        private void Root_ManipulationInertiaStarting(object sender, ManipulationInertiaStartingRoutedEventArgs e)
        {
            var swipingAtFit = Zoom <= 1.001 && !_pinchGesture;
            if (swipingAtFit)
            {
                if (_fitSwipeAxis == FitSwipeAxis.Vertical)
                {
                    if (!_dismissHandled)
                    {
                        EvaluateDismiss(e.Velocities.Linear.Y);
                    }
                }
                else if (_fitSwipeAxis == FitSwipeAxis.Horizontal && !_swipePagingTriggered)
                {
                    // The finger has just lifted. The threshold uses the total finger travel plus
                    // the distance inertia is projected to carry the swipe.
                    var projected = SwipeProjectedDeltaX(e.Velocities.Linear.X);
                    TryTriggerSwipeFromProjectedDelta(projected);
                }
            }
            if (e.TranslationBehavior != null)
            {
                // Flinging a fit-size photo settles quickly; panning a zoomed photo glides.
                e.TranslationBehavior.DesiredDeceleration = swipingAtFit ? SwipeInertiaDeceleration : 0.0016;
            }
            if (e.ExpansionBehavior != null)
            {
                // Pinch zoom ends crisply where the fingers left it.
                e.ExpansionBehavior.DesiredDeceleration = 1.0;
            }
            e.Handled = true;
        }

        private void Root_ManipulationCompleted(object sender, ManipulationCompletedRoutedEventArgs e)
        {
            var swipingAtFit = Zoom <= 1.001 && !_pinchGesture;
            if (swipingAtFit && _fitSwipeAxis == FitSwipeAxis.Vertical)
            {
                if (!_dismissHandled)
                {
                    EvaluateDismiss(e.Velocities.Linear.Y);
                }
                if (!_dismissAccepted)
                {
                    if (Math.Abs(_dismissOffsetY) > 0.5)
                    {
                        AnimateDismissBack();
                    }
                    else
                    {
                        ResetSwipeOffsetNow();
                    }
                }
            }
            else if (swipingAtFit && _swipePagingTriggered)
            {
                // 归位动画在松手时已启动，切图同时发生；不要在 Completed 里瞬间归位打断动画。
                if (_snapBackStoryboard == null && Math.Abs(_swipeOffsetX) > 0.5)
                {
                    AnimateSwipeBack();
                }
            }
            else if (swipingAtFit && _fitSwipeAxis == FitSwipeAxis.Horizontal)
            {
                // Fallback for releases without an inertia phase: include any remaining
                // velocity-based inertia and the accumulated finger travel.
                var projected = SwipeProjectedDeltaX(e.Velocities.Linear.X);
                if (!TryTriggerSwipeFromProjectedDelta(projected))
                {
                    if (Math.Abs(_swipeOffsetX) > 0.5)
                    {
                        AnimateSwipeBack();
                    }
                    else
                    {
                        ResetSwipeOffsetNow();
                    }
                }
            }
            else if (Zoom <= 1.001)
            {
                SnapSwipeBackImmediately();
            }

            _pinchGesture = false;
            _isManipulating = false;
        }

        private void Root_ManipulationDelta(object sender, ManipulationDeltaRoutedEventArgs e)
        {
            var scaleDelta = e.Delta.Scale;
            var hasScale = Math.Abs(scaleDelta - 1.0) > 0.0005;
            var translation = e.Delta.Translation;

            if (hasScale || Math.Abs(translation.X) > 0.5 || Math.Abs(translation.Y) > 0.5)
            {
                _isTapCandidate = false;
                StopTapTimer();
            }

            if (hasScale)
            {
                _pinchGesture = true;
                StopSnapBack();
                _swipeOffsetX = 0;
                _swipeRawOffsetX = 0;
                _fitSwipeAxis = FitSwipeAxis.None;
                _dismissRawOffsetY = 0;
                _dismissHandled = false;
                // Two-finger pinch zooms around the gesture midpoint at any zoom level.
                SetZoomAt(e.Position, Zoom * scaleDelta);
            }

            if (Zoom > 1.001)
            {
                // Zoomed in: the same translation (finger/mouse drag or moving pinch midpoint) pans.
                if (Math.Abs(translation.X) > 0.001 || Math.Abs(translation.Y) > 0.001)
                {
                    SetOffsetsInternal(OffsetX + translation.X, OffsetY + translation.Y);
                }
                e.Handled = true;
                return;
            }

            if (hasScale)
            {
                // A pinch that landed back on fit size; never turn it into a swipe.
                UpdateTransforms();
                e.Handled = true;
                return;
            }

            if (_pinchGesture)
            {
                // Fingers still lifting after a pinch: ignore the tail of the gesture.
                e.Handled = true;
                return;
            }

            // Fit size, one-finger (or mouse) drag: lock the gesture to either horizontal
            // paging or downward gallery dismissal once the first few pixels reveal the axis.
            if (_swipePagingTriggered || _dismissHandled)
            {
                // A page change or dismissal was already decided on release; ignore inertia.
                e.Handled = true;
                return;
            }

            _gestureTotalX += translation.X;
            _gestureTotalY += translation.Y;

            if (_fitSwipeAxis == FitSwipeAxis.None &&
                (Math.Abs(_gestureTotalX) >= FitGestureAxisLock || Math.Abs(_gestureTotalY) >= FitGestureAxisLock))
            {
                _fitSwipeAxis = Math.Abs(_gestureTotalX) >= Math.Abs(_gestureTotalY)
                    ? FitSwipeAxis.Horizontal
                    : FitSwipeAxis.Vertical;
                if (_fitSwipeAxis == FitSwipeAxis.Horizontal)
                {
                    _swipeRawOffsetX = _gestureTotalX;
                    _swipeOffsetX = ComputeHorizontalSwipeOffset(_swipeRawOffsetX);
                    UpdateTransforms();
                }
                else
                {
                    _dismissSwipeAllowed = CanDismissSwipe();
                    _dismissRawOffsetY = _dismissSwipeAllowed ? _gestureTotalY : 0;
                    _dismissOffsetY = _dismissSwipeAllowed && _dismissRawOffsetY > 0
                        ? ApplySwipeResistance(_dismissRawOffsetY, 0.2)
                        : 0;
                    UpdateTransforms();
                }
                e.Handled = true;
                return;
            }

            if (_fitSwipeAxis == FitSwipeAxis.Horizontal)
            {
                if (Math.Abs(translation.X) > 0.0001)
                {
                    // 中间照片拖拽只累计位移，松手后翻页；首尾照片向外拖动时显示阻尼位移。
                    _swipeRawOffsetX += translation.X;
                    _swipeOffsetX = ComputeHorizontalSwipeOffset(_swipeRawOffsetX);
                    UpdateTransforms();
                }
            }
            else if (_fitSwipeAxis == FitSwipeAxis.Vertical)
            {
                if (Math.Abs(translation.Y) > 0.0001)
                {
                    // 下滑退出被禁用时，图片保持固定在 Y=0，不跟随手指下拉。
                    if (_dismissSwipeAllowed)
                    {
                        // 下滑同样带 0.2 的阻尼衰减位移，松手未达到关闭阈值时回弹。
                        _dismissRawOffsetY += translation.Y;
                        _dismissOffsetY = _dismissRawOffsetY > 0
                            ? ApplySwipeResistance(_dismissRawOffsetY, 0.2)
                            : 0;
                    }
                    else
                    {
                        _dismissRawOffsetY = 0;
                        _dismissOffsetY = 0;
                    }
                    UpdateTransforms();
                }
            }
            e.Handled = true;
        }

        private bool CanDismissSwipe()
        {
            var args = new PhotoDismissQueryEventArgs();
            DismissAvailabilityRequested?.Invoke(this, args);
            return args.CanDismiss;
        }
    }
}

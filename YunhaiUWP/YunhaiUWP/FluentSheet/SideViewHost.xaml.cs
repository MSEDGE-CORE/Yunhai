using System;
using System.Threading.Tasks;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Navigation;

namespace YunhaiUWP.FluentSheet
{
    public sealed partial class SideViewHost : UserControl
    {
        private TaskCompletionSource<bool>? _sideViewCompletion;
        private double _topMargin;
        private bool _showCloseButton = true;
        private bool _goBackAfterClose = true;
        private bool _isClosing;
        private double SWindowX;

        internal bool IsSideViewOpen => GridForSideViewBackground.Visibility == Visibility.Visible;
        internal bool HasCurrentSideViewPage => SideContentFrame.Content is Page;

        public SideViewHost()
        {
            InitializeComponent();
            SideContentFrame.Navigate(typeof(Pages.BlankPage), null, new SuppressNavigationTransitionInfo());
            SideContentFrame.Navigating += SideViewFrame_Navigating;
            SideContentFrame.Navigated += OnPageNavigated;

            // KeyboardAccelerator 会触发宿主的自动按键提示 tooltip，改用 CoreWindow 分发器监听
            Loaded += SideViewHost_Loaded;
            Unloaded += SideViewHost_Unloaded;

            UpdateCloseButtonVisibility();
        }

        private void SideViewHost_Loaded(object sender, RoutedEventArgs e)
        {
            Window.Current.CoreWindow.Dispatcher.AcceleratorKeyActivated -= CoreDispatcher_AcceleratorKeyActivated;
            Window.Current.CoreWindow.Dispatcher.AcceleratorKeyActivated += CoreDispatcher_AcceleratorKeyActivated;
        }

        private void SideViewHost_Unloaded(object sender, RoutedEventArgs e)
        {
            Window.Current.CoreWindow.Dispatcher.AcceleratorKeyActivated -= CoreDispatcher_AcceleratorKeyActivated;
        }

        private void CoreDispatcher_AcceleratorKeyActivated(Windows.UI.Core.CoreDispatcher sender, Windows.UI.Core.AcceleratorKeyEventArgs args)
        {
            if (args.Handled) return;
            if (!args.EventType.ToString().Contains("KeyDown")) return;
            if (!IsSideViewOpen) return;
            // Sheet 打开时 ESC 优先交给 Sheet（返回/关闭 Sheet），不触发底层 SideView 的关闭
            if (Sheet.IsSheetOpen) return;

            switch (args.VirtualKey)
            {
                case VirtualKey.Escape:
                    _ = GoBackOrCloseAsync();
                    args.Handled = true;
                    break;
            }
        }

        /// <summary>
        /// 打开 SideView 并导航到指定页面。与 Sheet.ShowSheetAsync 一致：
        /// 返回的 Task 在本次 SideView 关闭完成后才完成。
        /// </summary>
        internal async Task ShowSideViewAsync(Type? pageType = null, object? target = null, double topMargin = 0, bool showCloseButton = true, bool goBackAfterClose = true)
        {
            var targetPageType = pageType ?? typeof(Pages.BlankPage);
            if (!typeof(Page).IsAssignableFrom(targetPageType))
            {
                throw new ArgumentException("SideView pages must derive from Page.", nameof(pageType));
            }

            // 若正在播关闭动画，取消关闭标记并停掉动画（Stop 触发的 Completed 因 !_isClosing 不会收尾）
            _isClosing = false;
            if (SideViewStory.GetCurrentState() == ClockState.Active)
            {
                SideViewStory.Stop();
            }

            if (_sideViewCompletion == null)
            {
                _sideViewCompletion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            var completion = _sideViewCompletion;

            _topMargin = Math.Max(0, topMargin);
            _showCloseButton = showCloseButton;
            _goBackAfterClose = goBackAfterClose;
            ApplyLayoutParameters();

            GridForSideViewBackground.Visibility = Visibility.Visible;
            SideViewBackground.Visibility = Visibility.Visible;

            // 当前页与目标页 Type 相同时保留原实例与导航栈不动；不同则清栈后重新 Navigate
            var currentPageType = (SideContentFrame.Content as Page)?.GetType();
            if (currentPageType != targetPageType)
            {
                SideContentFrame.Navigate(typeof(Pages.BlankPage), null, new SuppressNavigationTransitionInfo());
                SideContentFrame.BackStack.Clear();
                if (!SideContentFrame.Navigate(targetPageType, target, new SuppressNavigationTransitionInfo()))
                {
                    GridForSideViewBackground.Visibility = Visibility.Collapsed;
                    SideViewBackground.Visibility = Visibility.Collapsed;
                    _sideViewCompletion = null;
                    throw new InvalidOperationException($"Could not navigate the SideView to '{targetPageType.FullName}'.");
                }
            }

            SideFlowExponentialEase.Exponent = 7;
            SideFlowIn.From = SideGridTransform.X;
            SideFlowIn.To = 0;
            SideOpacity.From = GridForSideView.Opacity;
            SideOpacity.To = 1;
            SideViewStory.Begin();

            UpdateCloseButtonVisibility();
            await completion.Task;
        }

        internal async Task CloseSideViewAsync()
        {
            if (!IsSideViewOpen || _sideViewCompletion == null)
            {
                return;
            }
            if (_isClosing)
            {
                await _sideViewCompletion.Task;
                return;
            }

            // 背景板立即 Collapse（不遮挡下层点击），面板继续滑出动画
            SideViewBackground.Visibility = Visibility.Collapsed;

            var completionTask = _sideViewCompletion.Task;
            _isClosing = true;
            SideFlowIn.From = SideGridTransform.X;
            SideFlowIn.To = GetClosedOffset();
            SideOpacity.From = GridForSideView.Opacity;
            SideOpacity.To = 1;
            SideViewStory.Begin();
            await completionTask;
        }

        internal void NavigateSideViewPage(Type pageType, object? target)
        {
            ArgumentNullException.ThrowIfNull(pageType);
            if (!typeof(Page).IsAssignableFrom(pageType))
            {
                throw new ArgumentException("SideView pages must derive from Page.", nameof(pageType));
            }
            if (!IsSideViewOpen)
            {
                throw new InvalidOperationException("Open a SideView before navigating within it.");
            }

            SideContentFrame.Navigate(pageType, target, new SuppressNavigationTransitionInfo());
        }

        internal void GoBackInSideView()
        {
            if (SideContentFrame.CanGoBack)
            {
                SideContentFrame.GoBack();
            }
        }

        internal void SetSideViewTitle(string? title)
        {
            SheetTitle.Text = title ?? string.Empty;
            SheetTitle.Visibility = string.IsNullOrWhiteSpace(title) ? Visibility.Collapsed : Visibility.Visible;
        }

        internal bool ContainsSideViewPage(Page page) => ReferenceEquals(page.Frame, SideContentFrame);

        private bool CanGoBackInSideView()
        {
            if (!SideContentFrame.CanGoBack)
            {
                return false;
            }

            var lastEntry = SideContentFrame.BackStack.Count > 0 ? SideContentFrame.BackStack[SideContentFrame.BackStack.Count - 1] : null;
            return lastEntry?.SourcePageType != typeof(Pages.BlankPage);
        }

        private async Task GoBackOrCloseAsync()
        {
            if (CanGoBackInSideView())
            {
                GoBackInSideView();
                return;
            }

            await CloseSideViewAsync();
        }

        private void UpdateCloseButtonVisibility()
        {
            SheetCloseButtonRight.Visibility = _showCloseButton ? Visibility.Visible : Visibility.Collapsed;
            SheetCommandBarRight.Visibility = _showCloseButton ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ApplyLayoutParameters()
        {
            var margin = new Thickness(0, _topMargin, 0, 0);
            GridForSideView.Margin = margin;
            SideViewBackground.Margin = margin;

            double windowWidth = Window.Current.Bounds.Width; //窗口宽。
            if (windowWidth > 700)
            {
                SideContentFrame.Width = 350;
            }
            else if (windowWidth > 0)
            {
                SideContentFrame.Width = ActualWidth;
            }

            UpdateCloseButtonVisibility();
        }

        private double GetClosedOffset()
        {
            if (SideContentFrame.Width > 0) return SideContentFrame.Width;
            if (SideContentFrame.ActualWidth > 0) return SideContentFrame.ActualWidth;
            return ActualWidth > 0 ? ActualWidth : 350;
        }

        private void Host_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            ApplyLayoutParameters();

            if (!IsSideViewOpen)
            {
                if (SideViewStory.GetCurrentState() == ClockState.Active)
                {
                    SideViewStory.Stop();
                }
                SideGridTransform.X = GetClosedOffset();
            }
        }

        private void SideViewStory_Completed(object sender, object e)
        {
            if (!_isClosing) return;

            // 先复位标志并取出 TCS，防止后续 UI 变更（Visibility/SizeChanged/Stop）重入本回调
            _isClosing = false;
            var completion = _sideViewCompletion;
            _sideViewCompletion = null;

            if (_goBackAfterClose)
            {
                // 清栈回 BlankPage，避免循环 GoBack 重新触发各历史页面的 OnNavigatedTo
                SideContentFrame.BackStack.Clear();
                SideContentFrame.Navigate(typeof(Pages.BlankPage), null, new SuppressNavigationTransitionInfo());
                ResetPageHeader();
            }
            // goBackAfterClose=false：保留当前页、BackStack 与标题，下次同 Type 打开时直接复用

            SideFlowExponentialEase.Exponent = 7;
            GridForSideViewBackground.Visibility = Visibility.Collapsed;
            completion?.TrySetResult(true);
        }

        private void SideViewFrame_Navigating(object sender, NavigatingCancelEventArgs e)
        {
            ResetPageHeader();
        }

        private void OnPageNavigated(object sender, NavigationEventArgs e)
        {
            var lastEntry = SideContentFrame.BackStack.Count > 0 ? SideContentFrame.BackStack[SideContentFrame.BackStack.Count - 1] : null;
            var showBack = SideContentFrame.CanGoBack && lastEntry?.SourcePageType != typeof(Pages.BlankPage);
            SheetBackButton.Visibility = showBack ? Visibility.Visible : Visibility.Collapsed;
            UpdateCloseButtonVisibility();
        }

        private void ResetPageHeader()
        {
            SetSideViewTitle(null);
        }

        private async void CloseSheetFrameButton_Click(object sender, RoutedEventArgs e)
        {
            await CloseSideViewAsync();
        }

        private async void BackSheetFrameButton_Click(object sender, RoutedEventArgs e)
        {
            await GoBackOrCloseAsync();
        }

        private void SideViewBackground_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            _ = CloseSideViewAsync();
        }

        private void SideView_ManipulationStarted(object sender, ManipulationStartedRoutedEventArgs e)
        {
            SWindowX = 0;
            if (!IsSideViewOpen) return;

            _isClosing = false;
            if (SideViewStory.GetCurrentState() == ClockState.Active)
            {
                SideViewStory.Stop();
            }
        }

        private void SideView_ManipulationDelta(object sender, ManipulationDeltaRoutedEventArgs e)
        {
            if (IsSideViewOpen)
            {
                SWindowX = SWindowX + e.Delta.Translation.X;
                if (SWindowX > 0 && e.PointerDeviceType != Windows.Devices.Input.PointerDeviceType.Mouse)
                {
                    SideGridTransform.X += e.Delta.Translation.X;
                }
                else
                {
                    SideGridTransform.X = 0;
                }
            }
        }

        private async void SideView_ManipulationCompleted(object sender, ManipulationCompletedRoutedEventArgs e)
        {
            if (!IsSideViewOpen) return;

            if ((e.Velocities.Linear.X >= 0.5 || SideGridTransform.X > SideContentFrame.ActualWidth / 2.0) && e.PointerDeviceType != Windows.Devices.Input.PointerDeviceType.Mouse)
            {
                SideFlowExponentialEase.Exponent = Math.Max(1, e.Velocities.Linear.X * 4);
                await CloseSideViewAsync();
            }
            else
            {
                SideFlowIn.From = SideGridTransform.X;
                SideFlowIn.To = 0;
                SideOpacity.From = GridForSideView.Opacity;
                SideOpacity.To = 1;
                SideFlowExponentialEase.Exponent = 7;
                SideViewStory.Begin();
            }
        }
    }
}

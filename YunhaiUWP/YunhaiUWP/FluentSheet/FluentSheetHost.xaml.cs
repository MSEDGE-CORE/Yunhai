using System;
using System.Threading.Tasks;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Navigation;

namespace YunhaiUWP.FluentSheet
{
    public sealed partial class FluentSheetHost : UserControl
    {
        private enum CloseRequestOrigin
        {
            Standard,
            LeftFlyoutConfirm
        }

        private TaskCompletionSource<bool>? _sheetCompletion;
        private double _sheetInitialMouseY = -1;
        private double _sheetInitialOffsetY;
        private bool _isClosing;

        internal bool IsSheetOpen => GridForSheetBackground.Visibility == Visibility.Visible;
        internal bool HasCurrentSheetPage => SheetContentFrame.Content is Page;

        public FluentSheetHost()
        {
            InitializeComponent();
            SheetContentFrame.Navigate(typeof(BlankPage), null, new SuppressNavigationTransitionInfo());
            SheetContentFrame.Navigating += SheetFrame_Navigating;
            SheetContentFrame.Navigated += OnPageNavigated;
            // 工具栏/返回/关闭按钮的显隐或尺寸变化都会改变面板宽度，借此时机刷新手势区
            SheetLeftToolBarStackPanel.SizeChanged += SheetToolBar_SizeChanged;
            SheetRightToolBarStackPanel.SizeChanged += SheetToolBar_SizeChanged;
            // KeyboardAccelerator 会触发宿主的自动按键提示 tooltip（Esc 一直显示），改用 CoreWindow 分发器监听
            Window.Current.CoreWindow.Dispatcher.AcceleratorKeyActivated += CoreDispatcher_AcceleratorKeyActivated;
            UpdateCloseCommandBarVisibility();
        }

        private void CoreDispatcher_AcceleratorKeyActivated(Windows.UI.Core.CoreDispatcher sender, Windows.UI.Core.AcceleratorKeyEventArgs args)
        {
            if (args.Handled) return;
            if (!args.EventType.ToString().Contains("KeyDown")) return;
            if (!IsSheetOpen) return;

            switch (args.VirtualKey)
            {
                case VirtualKey.Escape:
                    // 图片预览层盖在 Sheet 上方时，Esc 交给 NavPage 关闭预览，不能顺手关掉底下的 Sheet。
                    // 本处理器在 VisualTree 构造时先订阅，若不拦截 args.Handled 会抢在 NavPage 之前关掉 Sheet。
                    if (IsPhotoPreviewOpenAboveSheet()) return;
                    if (Sheet.ConfirmBeforeClose)
                    {
                        // shouldConfirm 时主动弹出左侧关闭按钮的「关闭」MenuFlyout。
                        // 不能在本 Esc 事件分发内同步 ShowAt，否则同一个 Escape 会继续传到弹窗把它立即关掉。
                        args.Handled = true;
                        _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                        {
                            if (!IsSheetOpen || !Sheet.ConfirmBeforeClose) return;
                            if (SheetCloseButtonFlyoutLeft.IsOpen)
                                SheetCloseButtonFlyoutLeft.Hide();
                            else
                                ShowConfirmFlyoutFromLeftCloseButton();
                        });
                    }
                    else
                    {
                        _ = GoBackOrCloseAsync();
                        args.Handled = true;
                    }
                    break;
            }
        }

        private bool IsPhotoPreviewOpenAboveSheet()
        {
            for (var cur = (Windows.UI.Xaml.DependencyObject)this; cur != null; cur = VisualTreeHelper.GetParent(cur))
            {
                if (cur is YunhaiUWP.Pages.NavPage nav)
                    return nav.IsPhotoPreviewOpen;
            }
            return false;
        }

        private void SheetToolBar_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateGestureBackArea();
        }

        internal async Task ShowSheetAsync(Type? pageType = null, object? target = null)
        {
            var targetPageType = pageType ?? typeof(BlankPage);
            if (!typeof(Page).IsAssignableFrom(targetPageType))
            {
                throw new ArgumentException("Sheet pages must derive from Page.", nameof(pageType));
            }

            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _sheetCompletion = completion;
            GridForSheetBackground.Visibility = Visibility.Visible;
            if (!SheetContentFrame.Navigate(targetPageType, target, new SuppressNavigationTransitionInfo()))
            {
                GridForSheetBackground.Visibility = Visibility.Collapsed;
                _sheetCompletion = null;
                throw new InvalidOperationException($"Could not navigate the Sheet to '{targetPageType.FullName}'.");
            }

            GridForSheetTranslate.Y = ActualHeight - GridForSheet.ActualOffset.Y;
            ShowSheetStory.Begin();
            UpdateGestureBackArea();
            await completion.Task;
        }

        internal void NavigateSheetPage(Type pageType, object? target, NavigationTransitionInfo? transitionInfo = null)
        {
            ArgumentNullException.ThrowIfNull(pageType);
            if (!typeof(Page).IsAssignableFrom(pageType))
            {
                throw new ArgumentException("Sheet pages must derive from Page.", nameof(pageType));
            }
            if (!IsSheetOpen)
            {
                throw new InvalidOperationException("Open a Sheet before navigating within it.");
            }

            SheetContentFrame.Navigate(pageType, target, transitionInfo ?? new SuppressNavigationTransitionInfo());
        }

        internal void GoBackInSheet()
        {
            if (SheetContentFrame.CanGoBack)
            {
                SheetContentFrame.GoBack();
            }

        }

        /// <summary>
        /// 返回上一页（忽略栈底的 BlankPage）；当前已是首个业务页时直接关闭 Sheet（程序化关闭，不弹确认）。
        /// 返回 true 表示执行了页内 GoBack，false 表示关闭了 Sheet。
        /// </summary>
        internal async Task<bool> TryGoBackAsync()
        {
            if (CanGoBackInSheet())
            {
                GoBackInSheet();
                return true;
            }

            await CloseSheetAsync();
            return false;
        }

        internal void SetSheetTitle(string? title)
        {
            SheetTitle.Text = title ?? string.Empty;
            SheetTitle.Visibility = string.IsNullOrWhiteSpace(title) ? Visibility.Visible : Visibility.Visible;
        }

        /// <summary>
        /// 在 sheet 顶部工具栏区创建一个 CommandBar + AppBarButton 保存按钮。
        /// 全部由代码创建（不进 XAML 树，无关联标记问题）；点击回调直接绑定调用方的 handler。
        /// 返回 AppBarButton，调用方可据此控制 IsEnabled/Visibility。
        /// </summary>
        internal AppBarButton SetCustomToolBarSaveButton(string content, RoutedEventHandler clickHandler)
        {
            SheetCommandBarRightToolBarAreaStackPanel.Children.Clear();
            // 有保存按钮的页面关闭前需要 confirm
            Sheet.SetConfirmBeforeClose(true);

            // CommandBar 规格与 SheetDemo 一致
            var toolBar = new CommandBar
            {
                Height = 48,
                Background = new Windows.UI.Xaml.Media.SolidColorBrush(Windows.UI.Colors.Transparent),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 2, 0, 0),
                IsOpen = false,
                DefaultLabelPosition = CommandBarDefaultLabelPosition.Collapsed
            };

            var saveButton = new AppBarButton
            {
                Label = content,
                Width = 44,
                CornerRadius = new CornerRadius(8),
                Background = new Windows.UI.Xaml.Media.SolidColorBrush(Windows.UI.Colors.Transparent),
                BorderBrush = new Windows.UI.Xaml.Media.SolidColorBrush(Windows.UI.Colors.Transparent)
            };
            saveButton.Icon = new FontIcon
            {
                FontFamily = new Windows.UI.Xaml.Media.FontFamily("Segoe Fluent Icons"),
                Glyph = "\uE0E7"
            };
            saveButton.Click += clickHandler;

            toolBar.PrimaryCommands.Add(saveButton);
            SheetCommandBarRightToolBarAreaStackPanel.Children.Add(toolBar);
            UpdateCloseCommandBarVisibility();
            UpdateGestureBackArea();
            return saveButton;
        }

        /// <summary>
        /// 将页面创建的 CommandBar 放到 sheet 右上角自定义工具栏区（与保存按钮相同位置）。
        /// 不改变关闭确认状态；页面导航离开时由 ClearCustomToolBar 统一清空。
        /// </summary>
        internal void SetCustomToolBar(CommandBar toolBar)
        {
            ArgumentNullException.ThrowIfNull(toolBar);
            SheetCommandBarRightToolBarAreaStackPanel.Children.Clear();
            SheetCommandBarRightToolBarAreaStackPanel.Children.Add(toolBar);
            UpdateCloseCommandBarVisibility();
            UpdateGestureBackArea();
        }

        /// <summary>
        /// 将任意 UIElement（如固定宽度搜索框）直接放进右上角 SheetCommandBarRightToolBarAreaStackPanel。
        /// </summary>
        internal void SetCustomToolBar(UIElement content)
        {
            ArgumentNullException.ThrowIfNull(content);
            if (content is CommandBar commandBar)
            {
                SetCustomToolBar(commandBar);
                return;
            }
            SheetCommandBarRightToolBarAreaStackPanel.Children.Clear();
            SheetCommandBarRightToolBarAreaStackPanel.Children.Add(content);
            UpdateCloseCommandBarVisibility();
            UpdateGestureBackArea();
        }

        /// <summary>
        /// 清空 sheet 顶部工具栏区，并取消关闭确认（页面导航离开 / ResetPageHeader 时调用）。
        /// </summary>
        internal void ClearCustomToolBar()
        {
            SheetCommandBarRightToolBarAreaStackPanel.Children.Clear();
            Sheet.SetConfirmBeforeClose(false);
            UpdateCloseCommandBarVisibility();
            UpdateGestureBackArea();
        }

        internal SheetAttachment GetSheetAttachment() => ActualWidth >= 700 ? SheetAttachment.Center : SheetAttachment.Stretch;

        internal bool ContainsSheetPage(Page page) => ReferenceEquals(page.Frame, SheetContentFrame);

        /// <summary>程序化关闭（如保存成功后），不弹确认。</summary>
        internal async Task CloseSheetAsync()
        {
            if (!IsSheetOpen || _sheetCompletion == null)
            {
                return;
            }
            if (_isClosing)
            {
                await _sheetCompletion.Task;
                return;
            }

            var completionTask = _sheetCompletion.Task;
            _isClosing = true;
            HideSheetKeyFrameY.Value = ActualHeight - GridForSheet.ActualOffset.Y;
            HideSheetStory.Begin();
            await completionTask;
        }

        private bool CanGoBackInSheet()
        {
            if (!SheetContentFrame.CanGoBack)
            {
                return false;
            }

            var lastEntry = SheetContentFrame.BackStack.Count > 0 ? SheetContentFrame.BackStack[SheetContentFrame.BackStack.Count - 1] : null;
            return lastEntry?.SourcePageType != typeof(BlankPage);
        }

        private void ShowConfirmFlyoutFromLeftCloseButton()
        {
            ShowSheetStory.Begin();
            SheetCloseButtonFlyoutLeft.ShowAt(SheetCloseButtonLeft);
        }

        private void SheetCloseButtonFlyoutLeft_Opened(object sender, object e)
        {
            // 等弹窗自身完成初始焦点定位后再聚焦「关闭」项，避免被默认焦点逻辑覆盖
            _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () =>
            {
                if (SheetCloseButtonFlyoutLeft.IsOpen)
                    SheetCloseConfirmMenuItem.Focus(FocusState.Keyboard);
            });
        }

        private async Task RequestCloseOrShowConfirmAsync(CloseRequestOrigin origin)
        {
            if (Sheet.ConfirmBeforeClose && origin != CloseRequestOrigin.LeftFlyoutConfirm)
            {
                ShowConfirmFlyoutFromLeftCloseButton();
                return;
            }

            await CloseSheetAsync();
        }

        private async Task GoBackOrCloseAsync()
        {
            if (CanGoBackInSheet())
            {
                GoBackInSheet();
                // 返回到上一页后，由该页的 OnNavigatedTo 决定 confirm 状态；
                // 这里先按无工具栏处理，避免上一页的工具栏被误清后仍要求确认
                return;
            }

            await RequestCloseOrShowConfirmAsync(CloseRequestOrigin.Standard);
        }

        internal void UpdateCloseCommandBarVisibility()
        {
            var shouldConfirm = Sheet.ConfirmBeforeClose;
            SheetCloseButtonLeft.Visibility = shouldConfirm ? Visibility.Visible : Visibility.Collapsed;
            SheetCloseButtonRight.Visibility = shouldConfirm ? Visibility.Collapsed : Visibility.Visible;
            UpdateGestureBackArea();
        }

        private void Host_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (ActualWidth >= 700)
            {
                GridForSheet.MaxWidth = 700;
                GridForSheet.HorizontalAlignment = HorizontalAlignment.Stretch;
                GridForSheet.VerticalAlignment = VerticalAlignment.Stretch;
                var topMargin = ActualHeight >= 600 ? ActualHeight * 0.15 : ActualHeight * 0.1;
                var bottomMargin = ActualHeight >= 600 ? ActualHeight * 0.15 : 0;
                GridForSheet.Margin = new Thickness(0, topMargin, 0, bottomMargin);
            }
            else if (ActualWidth > 0)
            {
                GridForSheet.MaxWidth = 700;
                GridForSheet.HorizontalAlignment = HorizontalAlignment.Stretch;
                GridForSheet.VerticalAlignment = VerticalAlignment.Stretch;
                GridForSheet.Margin = new Thickness(0, Math.Min(ActualHeight * 0.1, 60), 0, 0);
            }

            UpdateGestureBackArea();
            UpdateGestureBackArea();
        }

        private void UpdateGestureBackArea()
        {
            GridForSheetGestureBackArea.Height = GridForSheet.ActualOffset.Y;

            var sheetWidth = GridForSheet.ActualWidth;

            // 左侧只避开按钮区（CommandBar），不避开标题文本；右侧整面板都是按钮
            var left = SheetCommandBarLeft.ActualWidth;
            var right = SheetRightToolBarStackPanel.ActualWidth;

            // Stretch 布局下元素在左右避让后的剩余区域里排布；
            // 手动加上 GridForSheet 的居中偏移 (屏宽 - sheet宽)/2，让避让相对 sheet 而不是整窗
            var centerOffset = Math.Max(0, (ActualWidth - sheetWidth) / 2);
            GridForSheetGestureBackAreaOnSheetTitle.Margin = new Thickness(centerOffset + left, GridForSheet.ActualOffset.Y, centerOffset + right, 0);
            GridForSheetGestureBackAreaOnSheetTitle.Height = 52;
        }

        private async void CloseSheetFrameButton_Click(object sender, RoutedEventArgs e)
        {
            await RequestCloseOrShowConfirmAsync(CloseRequestOrigin.Standard);
        }

        private async void SheetCloseConfirmMenuItem_Click(object sender, RoutedEventArgs e)
        {
            await RequestCloseOrShowConfirmAsync(CloseRequestOrigin.LeftFlyoutConfirm);
        }

        private void HideSheetStory_Completed(object sender, object e)
        {
            while (SheetContentFrame.CanGoBack)
            {
                SheetContentFrame.GoBack();
            }

            ResetPageHeader();
            GridForSheetBackground.Visibility = Visibility.Collapsed;
            _isClosing = false;
            _sheetCompletion?.TrySetResult(true);
            _sheetCompletion = null;
        }

        private void SheetFrame_Navigating(object sender, NavigatingCancelEventArgs e)
        {
            ResetPageHeader();
        }

        private void OnPageNavigated(object sender, NavigationEventArgs e)
        {
            var lastEntry = SheetContentFrame.BackStack.Count > 0 ? SheetContentFrame.BackStack[SheetContentFrame.BackStack.Count - 1] : null;
            var showBack = SheetContentFrame.CanGoBack && lastEntry?.SourcePageType != typeof(BlankPage);
            SheetBackButton.Visibility = showBack ? Visibility.Visible : Visibility.Collapsed;
            UpdateCloseCommandBarVisibility();
            UpdateGestureBackArea();
        }

        internal void UpdateTitleBarBackgroundVisibility()
        {
            var visibility = Sheet.HideTitleBarBackground ? Visibility.Collapsed : Visibility.Visible;
            SheetTitleBarBackgroundGrid.Visibility = visibility;
            SheetTitleBarBottomLineButton.Visibility = visibility;
        }

        private void ResetPageHeader()
        {
            Sheet.SetHideTitleBarBackground(false);
            SetSheetTitle(null);
            ClearCustomToolBar();
        }

        private void SheetCommandBar_ManipulationStarted(object sender, ManipulationStartedRoutedEventArgs e)
        {
            _sheetInitialMouseY = e.Position.Y;
            _sheetInitialOffsetY = GridForSheetTranslate.Y;
            if (HideSheetStory.GetCurrentState() == ClockState.Active)
            {
                return;
            }
            ShowSheetStory.Begin();
            //HideSheetStory.Begin();
        }

        private void SheetCommandBar_ManipulationDelta(object sender, ManipulationDeltaRoutedEventArgs e)
        {
            if (HideSheetStory.GetCurrentState() == ClockState.Active)
            {
                return;
            }
            ShowSheetStory.Begin();
            ShowSheetStory.Stop();
            //HideSheetStory.Stop();
            GridForSheetBlackBoard.Opacity = 0.4;
            var deltaY = e.Position.Y - _sheetInitialMouseY;

            if (deltaY > 0 && !Sheet.ConfirmBeforeClose)
            {
                GridForSheetTranslate.Y = _sheetInitialOffsetY + deltaY;
            }
            else if (deltaY > 0 && Sheet.ConfirmBeforeClose)
            {
                var scale = ActualWidth >= 700 ? ActualHeight * 0.1 : ActualHeight * 0.1;
                GridForSheetTranslate.Y = scale * (-1 / (Math.Abs(deltaY) / scale + 1) + 1);
            }
            else if (deltaY < 0)
            {
                var scale = ActualWidth >= 700 ? ActualHeight * 0.1 : ActualHeight * 0.1;
                GridForSheetTranslate.Y = -(scale * (-1 / (Math.Abs(deltaY) / scale + 1) + 1));
            }
        }

        private async void SheetCommandBar_ManipulationCompleted(object sender, ManipulationCompletedRoutedEventArgs e)
        {
            if (HideSheetStory.GetCurrentState() == ClockState.Active)
            {
                return;
            }

            // 需要确认的 sheet 不允许手势下滑关闭，直接回弹
            if (Sheet.ConfirmBeforeClose)
            {
                ShowSheetStory.Begin();
                return;
            }

            var deltaY = e.Position.Y - _sheetInitialMouseY;
            if (e.Velocities.Linear.Y > 1 || deltaY > 0.4 * ActualHeight)
            {
                HideSheetExponentialEase.Exponent = Math.Max(1, e.Velocities.Linear.Y * 4);
                try
                {
                    await RequestCloseOrShowConfirmAsync(CloseRequestOrigin.Standard);
                }
                finally
                {
                    HideSheetExponentialEase.Exponent = 7;
                }
            }
            else
            {
                ShowSheetStory.Begin();
            }
        }

        private async void BackSheetFrameButton_Click(object sender, RoutedEventArgs e)
        {
            await GoBackOrCloseAsync();
        }
    }
}

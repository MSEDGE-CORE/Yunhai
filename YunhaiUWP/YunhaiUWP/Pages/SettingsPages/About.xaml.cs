using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Resources;
using Windows.Foundation;
using Windows.Foundation.Collections;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Navigation;

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace YunhaiUWP.Pages.SettingsPages
{
    /// <summary>
    /// 可用于自身或导航至 Frame 内部的空白页。
    /// </summary>
    public sealed partial class About : Page
    {
        private bool _subscribed;
        // 进入页面后延迟 0.8 秒再把 UI 刷新到后台状态，等待进入动画播放完成
        private DispatcherTimer _enterRefreshTimer;
        private bool _delayRefreshPending;
        private bool _enterAutoStart;

        public About()
        {
            this.InitializeComponent();
            TextVersion.Text = string.Format("版本：" + "{0}.{1}.{2}", Package.Current.Id.Version.Major, Package.Current.Id.Version.Minor, Package.Current.Id.Version.Build);
        }

        private void OnUpdateStatusChanged()
        {
            // 已在 UI 线程触发（UpdateService 内部已 marshal）
            // 进入动画未播完前不刷新，等延迟结束后统一同步到最新后台状态
            if (_delayRefreshPending) return;
            RefreshUpdatePageElements();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (!_subscribed)
            {
                UpdateService.StatusChanged += OnUpdateStatusChanged;
                _subscribed = true;
            }

            // 延迟 0.8 秒再刷新到后台状态，先让页面进入动画播放完成
            StartEnterRefreshTimer(e.Parameter as string);

            // 标题交给 sheet host 显示
            Sheet.SetTitle("关于");
            TextVersion.Text = string.Format("版本：" + "{0}.{1}.{2}", Package.Current.Id.Version.Major, Package.Current.Id.Version.Minor, Package.Current.Id.Version.Build);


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

            var moreButton = new AppBarButton
            {
                Label = "more",
                Width = 44,
                CornerRadius = new CornerRadius(8),
                Background = new Windows.UI.Xaml.Media.SolidColorBrush(Windows.UI.Colors.Transparent),
                BorderBrush = new Windows.UI.Xaml.Media.SolidColorBrush(Windows.UI.Colors.Transparent),

            };
            moreButton.Icon = new FontIcon
            {
                FontFamily = new Windows.UI.Xaml.Media.FontFamily("Segoe Fluent Icons"),
                Glyph = "\ue712"
            };

            var autoCheckForUpdateItem = new ToggleMenuFlyoutItem
            {
                Text = "自动检查并下载更新",
                IsChecked = UpdateService.AutoUpdateEnabled,
                FontFamily = new Windows.UI.Xaml.Media.FontFamily("HarmonyOS Sans SC"),
                Icon = new FontIcon
                {
                    FontFamily = new Windows.UI.Xaml.Media.FontFamily("Segoe Fluent Icons"),
                    Glyph = "\uf0c5"
                }
            };
            autoCheckForUpdateItem.Click += AutoCheckForUpdateItem_Click;

            var moreFlyout = new MenuFlyout();
            moreFlyout.Placement = FlyoutPlacementMode.BottomEdgeAlignedRight;
            moreFlyout.Items.Add(autoCheckForUpdateItem);
            moreButton.Flyout = moreFlyout;
            toolBar.PrimaryCommands.Add(moreButton);
            Sheet.SetCustomToolBar(toolBar);

        }

        /// <summary>
        /// 进入页面后延迟 0.8 秒再刷新到后台状态；延迟期间忽略状态变化回调，
        /// 结束后统一同步一次最新状态，避免打断进入动画。
        /// </summary>
        private void StartEnterRefreshTimer(string parameter)
        {
            StopEnterRefreshTimer();
            _enterAutoStart = parameter == "autostart";
            _delayRefreshPending = true;
            // 进入时即按公式初始化 TopPadding（此时 ActualHeight 可能为 0，
            // 真实尺寸到来后由 Page_SizeChanged 再按公式重算）
            RefreshTopPaddingHeight();
            _enterRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
            _enterRefreshTimer.Tick += EnterRefreshTimer_Tick;
            _enterRefreshTimer.Start();
        }

        private void EnterRefreshTimer_Tick(object sender, object e)
        {
            StopEnterRefreshTimer();
            _delayRefreshPending = false;
            RefreshUpdatePageElements();

            // 自动更新流程：刷新后再根据后台状态决定是否直接开始下载
            if (_enterAutoStart && UpdateService.Status.State == UpdateService.UpdateState.Found)
                BeginDownload();
            _enterAutoStart = false;
        }

        private void StopEnterRefreshTimer()
        {
            _delayRefreshPending = false;
            if (_enterRefreshTimer == null) return;
            _enterRefreshTimer.Stop();
            _enterRefreshTimer.Tick -= EnterRefreshTimer_Tick;
            _enterRefreshTimer = null;
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            // 不取消下载：下载在后台继续，状态保留在 UpdateService，重开本页可继续查看；
            // 仅解除事件订阅并停掉进入定时器，避免旧实例残留回调访问已卸载 UI。
            StopEnterRefreshTimer();
            if (_subscribed)
            {
                UpdateService.StatusChanged -= OnUpdateStatusChanged;
                _subscribed = false;
            }
        }

        private void AutoCheckForUpdateItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is ToggleMenuFlyoutItem item)
                UpdateService.AutoUpdateEnabled = item.IsChecked;
        }

        private int UpdateStatus => (int)UpdateService.Status.State; // 0未检查，1发现更新，2下载中，3已下载
        private UpdateService.UpdateState? _lastState;
        private UpdateService.CheckResult _builtLogFor;

        private void RefreshUpdatePageElements()
        {
            var status = UpdateService.Status;
            var state = status.State;
            var stateChanged = _lastState != state;
            _lastState = state;

            if (state == UpdateService.UpdateState.Idle)
            {
                if (stateChanged && HideUpdateLogStory.GetCurrentState() != ClockState.Active) HideUpdateLogStory.Begin();

                // 已检查且确认无更新时给出提示；未检查时保持空
                if (status.Result != null && !status.Result.NewVerAvailable)
                {
                    TextFoundNewVer.Text = "已是最新版本";
                }
                else if (!string.IsNullOrEmpty(status.StatusText))
                {
                    TextFoundNewVer.Text = status.StatusText;
                }
                else
                {
                    TextFoundNewVer.Text = "";
                }

                Button_CheckForUpdate.IsEnabled = true;
                Button_CheckForUpdate.Content = "检查更新";
                Button_CheckForUpdate.Visibility = Visibility.Visible;
                Button_DownloadUpdate.Visibility = Visibility.Collapsed;
                Button_DownloadingUpdate.Visibility = Visibility.Collapsed;
                Button_InstallUpdate.Visibility = Visibility.Collapsed;
                DownloadProgressBar.Visibility = Visibility.Collapsed;
            }
            else if (state == UpdateService.UpdateState.Found)
            {
                if (stateChanged && ShowUpdateLogStory.GetCurrentState() != ClockState.Active) ShowUpdateLogStory.Begin();
                TextFoundNewVer.Text = "发现新版本：" + (status.Result?.DisplayVersion ?? string.Empty);
                BuildUpdateLogs(status.Result);

                Button_CheckForUpdate.IsEnabled = true;
                Button_CheckForUpdate.Content = "检查更新";
                Button_CheckForUpdate.Visibility = Visibility.Collapsed;
                Button_DownloadUpdate.Visibility = Visibility.Visible;
                var downloadSizeText = status.Result?.DownloadSizeText;
                Button_DownloadUpdate.Content = string.IsNullOrEmpty(downloadSizeText)
                    ? "下载"
                    : "下载 " + downloadSizeText;
                Button_DownloadingUpdate.Visibility = Visibility.Collapsed;
                Button_InstallUpdate.Visibility = Visibility.Collapsed;
                DownloadProgressBar.Visibility = Visibility.Collapsed;
            }
            else if (state == UpdateService.UpdateState.Downloading)
            {
                if (stateChanged && ShowUpdateLogStory.GetCurrentState() != ClockState.Active) ShowUpdateLogStory.Begin();
                TextFoundNewVer.Text = "发现新版本：" + (status.Result?.DisplayVersion ?? string.Empty);
                BuildUpdateLogs(status.Result);

                Button_CheckForUpdate.Visibility = Visibility.Collapsed;
                Button_DownloadUpdate.Visibility = Visibility.Collapsed;
                Button_DownloadingUpdate.Visibility = Visibility.Visible;
                Button_DownloadingUpdate.Content = $"下载中 {(int)status.Progress}%";
                Button_InstallUpdate.Visibility = Visibility.Collapsed;

                DownloadProgressBar.Visibility = Visibility.Visible;
                DownloadProgressBar.IsIndeterminate = false;
                DownloadProgressBar.Value = status.Progress;
            }
            else if (state == UpdateService.UpdateState.Downloaded)
            {
                if (stateChanged && ShowUpdateLogStory.GetCurrentState() != ClockState.Active) ShowUpdateLogStory.Begin();
                TextFoundNewVer.Text = "发现新版本：" + (status.Result?.DisplayVersion ?? string.Empty);
                BuildUpdateLogs(status.Result);

                Button_CheckForUpdate.Visibility = Visibility.Collapsed;
                Button_DownloadUpdate.Visibility = Visibility.Collapsed;
                Button_DownloadingUpdate.Visibility = Visibility.Collapsed;
                Button_InstallUpdate.Visibility = Visibility.Visible;
                DownloadProgressBar.Visibility = Visibility.Visible;
                DownloadProgressBar.IsIndeterminate = false;
                DownloadProgressBar.Value = 100;
            }

            RefreshBottomBarBackgroundFillOpacity();
            RefreshTopPaddingHeight();
        }

        private void BuildUpdateLogs(UpdateService.CheckResult result)
        {
            if (ReferenceEquals(_builtLogFor, result)) return; // 同一结果不重复重建（避免进度回调刷 UI）
            _builtLogFor = result;
            // 先清空再判空：避免"有更新但日志为空"时残留上一次内容或 XAML 占位文本
            UpdateLogStackPanel.Children.Clear();
            if (result == null || result.Logs == null || result.Logs.Count == 0) return;
            foreach (var log in result.Logs)
            {
                var title = new TextBlock
                {
                    FontFamily = new Windows.UI.Xaml.Media.FontFamily("HarmonyOS Sans SC"),
                    FontSize = 18,
                    FontWeight = Windows.UI.Text.FontWeights.Bold,
                    Margin = new Thickness(0, 0, 0, 8),
                    Text = log.DisplayVersion
                };
                var body = new TextBlock
                {
                    FontFamily = new Windows.UI.Xaml.Media.FontFamily("HarmonyOS Sans SC"),
                    FontSize = 14,
                    FontWeight = Windows.UI.Text.FontWeights.Normal,
                    LineHeight = 24,
                    Margin = new Thickness(0, 0, 0, 16),
                    TextWrapping = TextWrapping.Wrap,
                    Text = log.NewFeatures ?? string.Empty
                };
                UpdateLogStackPanel.Children.Add(title);
                UpdateLogStackPanel.Children.Add(body);
            }
        }

        private void HideUpdateLogStory_Completed(object sender, object e)
        {
            RefreshTopPaddingHeight();
        }

        private void RefreshBottomBarBackgroundFillOpacity()
        {
            if (ActualHeight > 400 && UpdateStatus == 0)
            {
                GridBottomBarBackgroundFill.Opacity = 0;
            }
            else
            {
                GridBottomBarBackgroundFill.Opacity = 1;
            }
        }

        /// <summary>TopPadding 居中公式：由页面高度减去顶部/底部及内容占位后取一半。</summary>
        private double CalcTopPaddingHeight()
            => Math.Max(0, (ActualHeight - 52 - 112) / 2 - ((12 + 144 + 16 + 24 + 4 + 16 + 4 + 16 + 12) / 2));

        private void RefreshTopPaddingHeight()
        {
            double topPadding = CalcTopPaddingHeight();
            // 进入动画等待期：始终按公式初始化为居中高度，避免停留在 XAML 的 0，
            // 也让随后 ShowUpdateLogStory 有正确的收起起点。
            if (UpdateStatus == 0 || _delayRefreshPending)
            {
                GridTopPadding.Height = topPadding;
            }
            else
            {
                GridTopPadding.Height = 0;
            }
            GridTopPaddingHeightKey.Value = topPadding;
            if (ActualHeight < 400)
            {
                GridAppIcon.Visibility = Visibility.Collapsed;
            }
            else
            {
                GridAppIcon.Visibility = Visibility.Visible;
            }
        }

        private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            RefreshBottomBarBackgroundFillOpacity();
            RefreshTopPaddingHeight();
        }

        private async void Button_CheckForUpdate_Click(object sender, RoutedEventArgs e)
        {
            // 检查中禁用按钮
            Button_CheckForUpdate.IsEnabled = false;
            Button_CheckForUpdate.Content = "检查更新";
            TextFoundNewVer.Text = "";

            // 每次检查更新都先清空上一次的日志内容
            UpdateLogStackPanel.Children.Clear();
            _builtLogFor = null;

            var result = await UpdateService.CheckForUpdateAsync();
            UpdateService.ApplyCheckResult(result);

            Button_CheckForUpdate.IsEnabled = true;
            Button_CheckForUpdate.Content = "检查更新";
            RefreshUpdatePageElements();
        }

        private void Button_DownloadUpdate_Click(object sender, RoutedEventArgs e)
        {
            BeginDownload();
        }

        private void BeginDownload()
        {
            var status = UpdateService.Status;
            if (status.State != UpdateService.UpdateState.Found || status.Result == null) return;
            if (!status.Result.NewVerAvailable) return;
            UpdateService.StartDownload(status.Result);
        }

        private async void Button_InstallUpdate_Click(object sender, RoutedEventArgs e)
        {
            await UpdateService.InstallAsync();
        }

        private void Button_CancelDownloadUpdate_Click(object sender, RoutedEventArgs e)
        {
            UpdateService.CancelDownload();
        }
    }
}

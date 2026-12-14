using System;
using System.Collections.Generic;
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
        public About()
        {
            this.InitializeComponent();
            TextVersion.Text = string.Format("版本：" + "{0}.{1}.{2}", Package.Current.Id.Version.Major, Package.Current.Id.Version.Minor, Package.Current.Id.Version.Build);

        }


        private void CheckForUpdate_Click(object sender, RoutedEventArgs e)
        {
            
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            RefreshUpdatePageElements();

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

        private void AutoCheckForUpdateItem_Click(object sender, RoutedEventArgs e)
        {

        }

        int UpdateStatus = 0; //0未检查，1发现更新，2发现更新下载中，3发现更新已下载

        private void RefreshUpdatePageElements()
        {
            if(UpdateStatus == 0)
            {

                HideUpdateLogStory.Begin();

                TextFoundNewVer.Text = "";

                Button_CheckForUpdate.Visibility = Visibility.Visible;
                Button_DownloadUpdate.Visibility = Visibility.Collapsed;
                Button_DownloadingUpdate.Visibility = Visibility.Collapsed;
                Button_InstallUpdate.Visibility = Visibility.Collapsed;
                DownloadProgressBar.Visibility = Visibility.Collapsed;

                //UpdateLogStackPanel.Children.Clear();
            }
            else if(UpdateStatus == 1)
            {

                ShowUpdateLogStory.Begin();
                TextFoundNewVer.Text = "发现新版本";

                Button_CheckForUpdate.Visibility = Visibility.Collapsed;
                Button_DownloadUpdate.Visibility = Visibility.Visible;
                Button_DownloadingUpdate.Visibility = Visibility.Collapsed;
                Button_InstallUpdate.Visibility = Visibility.Collapsed;

                DownloadProgressBar.Visibility = Visibility.Collapsed;

            }
            else if(UpdateStatus == 2)
            {

                ShowUpdateLogStory.Begin();
                TextFoundNewVer.Text = "发现新版本";

                Button_CheckForUpdate.Visibility = Visibility.Collapsed;
                Button_DownloadUpdate.Visibility = Visibility.Collapsed;
                Button_DownloadingUpdate.Visibility = Visibility.Visible;
                Button_InstallUpdate.Visibility = Visibility.Collapsed;

                DownloadProgressBar.Visibility = Visibility.Visible;
            }
            else if(UpdateStatus == 3)
            {

                ShowUpdateLogStory.Begin();
                TextFoundNewVer.Text = "发现新版本";
                Button_CheckForUpdate.Visibility = Visibility.Collapsed;
                Button_DownloadUpdate.Visibility = Visibility.Collapsed;
                Button_DownloadingUpdate.Visibility = Visibility.Collapsed;
                Button_InstallUpdate.Visibility = Visibility.Visible;
                DownloadProgressBar.Visibility = Visibility.Visible;
            }
            RefreshBottomBarBackgroundFillOpacity();
        }

        private void HideUpdateLogStory_Completed(object sender, object e)
        {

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

        private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            RefreshBottomBarBackgroundFillOpacity();
        }

        private void Button_CheckForUpdate_Click(object sender, RoutedEventArgs e)
        {

            //下面是临时代码
            UpdateStatus = (UpdateStatus + 1) % 4;
            RefreshUpdatePageElements();
        }

        private void Button_DownloadUpdate_Click(object sender, RoutedEventArgs e)
        {

            //下面是临时代码
            UpdateStatus = (UpdateStatus + 1) % 4;
            RefreshUpdatePageElements();
            UpdateStatus = (UpdateStatus + 1) % 4;
            RefreshUpdatePageElements();
        }

        private void Button_InstallUpdate_Click(object sender, RoutedEventArgs e)
        {

            //下面是临时代码
            UpdateStatus = (UpdateStatus + 1) % 4;
            RefreshUpdatePageElements();
        }
    }
}

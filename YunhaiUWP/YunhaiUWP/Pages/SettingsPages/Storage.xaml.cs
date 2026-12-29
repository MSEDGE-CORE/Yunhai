using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.ApplicationModel.Core;
using Windows.Foundation;
using Windows.Foundation.Collections;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Navigation;
using YunhaiUWP.Helpers;

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace YunhaiUWP.Pages.SettingsPages
{
    /// <summary>
    /// 可用于自身或导航至 Frame 内部的空白页。
    /// </summary>
    public sealed partial class Storage : Page
    {
        public Storage()
        {
            this.InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            // 标题交给 sheet host 显示
            Sheet.SetTitle("存储");
            _ = RefreshStatsAsync();
        }

        private async Task RefreshStatsAsync()
        {
            try
            {
                var stats = await StorageUsageService.GetStatsAsync();
                await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    Card_TotalSize.Description = StorageUsageService.FormatSize(stats.TotalBytes);
                    Card_TempSize.Description = StorageUsageService.FormatSize(stats.TempBytes);
                    Card_PhotosSize.Description = StorageUsageService.FormatSize(stats.PhotosBytes);
                    Card_DownloadsSize.Description = StorageUsageService.FormatSize(stats.DownloadsBytes);
                    Card_ChatContentSize.Description = StorageUsageService.FormatSize(stats.ChatContentBytes);
                    Card_OtherUsersSize.Description = StorageUsageService.FormatSize(stats.OtherUsersBytes);
                });
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine("Storage.RefreshStatsAsync error: " + ex); }
        }

        /// <summary>清理临时文件（软件更新包与 TemporaryFolder）。</summary>
        private async void Button_ClearTemp_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn) btn.IsEnabled = false;
            try
            {
                await StorageUsageService.ClearTempFilesAsync();
                await RefreshStatsAsync();
            }
            finally
            {
                if (sender is Button btn2) btn2.IsEnabled = true;
            }
        }

        /// <summary>打开当前用户在 LocalState 中的 Photos 图片文件夹。</summary>
        private async void Button_ManagePhotos_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var folder = await CloudFileService.GetPhotosFolderAsync();
                if (folder != null)
                    await Launcher.LaunchFolderAsync(folder);
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine("Storage.Button_ManagePhotos_Click error: " + ex); }
        }

        /// <summary>打开当前用户在 LocalState 中的 Downloads 文件夹。</summary>
        private async void Button_ManageDownloads_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var folder = await CloudFileService.GetDownloadsFolderAsync();
                if (folder != null)
                    await Launcher.LaunchFolderAsync(folder);
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine("Storage.Button_ManageDownloads_Click error: " + ex); }
        }

        /// <summary>进入「其他用户的数据」管理页。</summary>
        private void Button_ManageOtherUsers_Click(object sender, RoutedEventArgs e)
        {
            Frame.Navigate(typeof(ManageOtherUsersStorage), null,
                new SlideNavigationTransitionInfo { Effect = SlideNavigationTransitionEffect.FromRight });
        }

        /// <summary>重置应用环境：删除所有本地存储并重启应用。</summary>
        private async void Button_Reset_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new ContentDialog
            {
                Title = "重置应用环境",
                //Content = "删除应用的所有存储？",
                PrimaryButtonText = "重置",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close
            };
            var result = await dialog.ShowAsync();
            if (result != ContentDialogResult.Primary) return;

            await StorageUsageService.ResetApplicationDataAsync();

            try { Sheet.Close(); } catch { }
            await CoreApplication.RequestRestartAsync(string.Empty);
        }

        private async void Button_ClearMyChatContent_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new ContentDialog
            {
                Title = "重置聊天内容",
                //Content = "删除本地聊天内容，重启后重新获取",
                PrimaryButtonText = "重置",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close
            };
            var result = await dialog.ShowAsync();
            if (result != ContentDialogResult.Primary) return;

            await StorageUsageService.ClearMyChatContentAsync();

            try { Sheet.Close(); } catch { }
            await CoreApplication.RequestRestartAsync(string.Empty);
        }
    }
}

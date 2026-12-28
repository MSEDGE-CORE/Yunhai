using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using CommunityToolkit.WinUI.Controls;
using Windows.Foundation;
using Windows.Foundation.Collections;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;
using YunhaiUWP.Helpers;

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace YunhaiUWP.Pages.SettingsPages
{
    /// <summary>
    /// 可用于自身或导航至 Frame 内部的空白页。
    /// 页面条目由 C# 静态生成（不使用 DataTemplate 绑定）。
    /// </summary>
    public sealed partial class ManageOtherUsersStorage : Page
    {
        public ManageOtherUsersStorage()
        {
            this.InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            // 标题交给 sheet host 显示
            Sheet.SetTitle("存储");
            _ = RefreshUsersAsync();
        }

        private async Task RefreshUsersAsync()
        {
            try
            {
                var stats = await StorageUsageService.GetStatsAsync();
                await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    StackPanel_Users.Children.Clear();
                    foreach (var entry in stats.OtherUsers)
                    {
                        StackPanel_Users.Children.Add(BuildUserRow(entry));
                    }
                    StackPanel_Users.Children.Add(new Grid { Height = 8 });
                });
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine("ManageOtherUsersStorage.RefreshUsersAsync error: " + ex); }
        }

        private Grid BuildUserRow(StorageUserEntry entry)
        {
            var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };

            var card = new SettingsCard
            {
                Margin = new Thickness(0),
                FontFamily = new FontFamily("HarmonyOS Sans SC"),
                IsClickEnabled = false,
                Header = entry.UserName,
                Description = StorageUsageService.FormatSize(entry.SizeBytes)
            };

            var button = new Button
            {
                Content = "删除",
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 26, 0),
                FontFamily = new FontFamily("HarmonyOS Sans SC")
            };
            button.Click += async (_, _) => await ConfirmDeleteUserAsync(entry);

            row.Children.Add(card);
            row.Children.Add(button);
            return row;
        }

        private async Task ConfirmDeleteUserAsync(StorageUserEntry entry)
        {
            if (entry == null) return;
            var dialog = new ContentDialog
            {
                Title = "删除用户",
                //Content = "将删除用户本地数据",
                PrimaryButtonText = "删除",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close
            };
            var result = await dialog.ShowAsync();
            if (result != ContentDialogResult.Primary) return;

            await StorageUsageService.DeleteOtherUserAsync(entry);
            await RefreshUsersAsync();
        }
    }
}

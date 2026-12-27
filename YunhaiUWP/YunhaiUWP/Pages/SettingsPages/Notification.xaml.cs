using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;
using Windows.Foundation.Collections;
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
    /// </summary>
    public sealed partial class Notification : Page
    {
        private bool _loading = true;

        public Notification()
        {
            this.InitializeComponent();
            Switch_MainNotification.IsOn = MessageToastService.ForegroundBackgroundMessageNotificationEnabled;
            Switch_BackgroundNotification.IsOn = MessageToastService.BackgroundMessageEnabled;
            UpdateBackgroundNotificationState();
            _loading = false;
        }

        /// <summary>「后台通知」从属于「通知」总开关：总开关关闭时整行折叠，保留其设定值。</summary>
        private void UpdateBackgroundNotificationState()
        {
            Grid_BackgroundNotification.Visibility = Switch_MainNotification.IsOn
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            // 标题交给 sheet host 显示
            Sheet.SetTitle("通知");
        }

        /// <summary>「通知」总开关：关闭后前台实时与后台轮次均不弹 Toast。</summary>
        private void Switch_MainNotification_Toggled(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            MessageToastService.ForegroundBackgroundMessageNotificationEnabled = Switch_MainNotification.IsOn;
            UpdateBackgroundNotificationState();

            if (!Switch_MainNotification.IsOn)
            {
                BackgroundMessageSyncService.UnregisterBackgroundTask();
            }
            else if (Switch_BackgroundNotification.IsOn)
            {
                _ = BackgroundMessageSyncService.RegisterBackgroundTaskAsync();
            }
        }

        /// <summary>「后台通知」开关：控制 TimeTrigger 后台任务的注册与执行，不影响前台实时通知。</summary>
        private void Switch_BackgroundNotification_Toggled(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            MessageToastService.BackgroundMessageEnabled = Switch_BackgroundNotification.IsOn;

            if (Switch_BackgroundNotification.IsOn && Switch_MainNotification.IsOn)
            {
                _ = BackgroundMessageSyncService.RegisterBackgroundTaskAsync();
            }
            else
            {
                BackgroundMessageSyncService.UnregisterBackgroundTask();
            }
        }
    }
}

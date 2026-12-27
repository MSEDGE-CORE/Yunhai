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
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Navigation;

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace YunhaiUWP.Pages.SettingsPages
{
    /// <summary>
    /// 可用于自身或导航至 Frame 内部的空白页。
    /// </summary>
    public sealed partial class Home : Page
    {
        private static T FindParentOfType<T>(DependencyObject child) where T : DependencyObject
        {
            if (child == null) return null;
            var parent = Windows.UI.Xaml.Media.VisualTreeHelper.GetParent(child);
            while (parent != null)
            {
                if (parent is T typed) return typed;
                parent = Windows.UI.Xaml.Media.VisualTreeHelper.GetParent(parent);
            }
            return null;
        }

        public static MainPage MainPage
        {
            get { return (Window.Current.Content as Frame)?.Content as MainPage; }
        }

        public Home()
        {
            this.InitializeComponent();
            TextBlock_UserName.Text = (Application.Current as App).CurrentUserInfo.UserName;
            Image_UserImage.Source = (Application.Current as App).CurrentUserInfo.UserImage;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            // 标题交给 sheet host 显示
            Sheet.SetTitle("设置");
        }

        private void Logout_Click(object sender, RoutedEventArgs e)
        {
            MainPage.AppLogout();
        }

        private void Button_ToMyDetail_Click(object sender, RoutedEventArgs e)
        {
            Frame.Navigate(typeof(ContactDetailView), (Application.Current as App).CurrentUserInfo.UserId,
                new SlideNavigationTransitionInfo() { Effect = SlideNavigationTransitionEffect.FromRight });
        }

        private void Button_GoToAbout_Click(object sender, RoutedEventArgs e)
        {
            Frame.Navigate(typeof(About), null, new SlideNavigationTransitionInfo() { Effect = SlideNavigationTransitionEffect.FromRight });

        }

        private void Button_GoToStorage_Click(object sender, RoutedEventArgs e)
        {
            Frame.Navigate(typeof(Storage), null, new SlideNavigationTransitionInfo() { Effect = SlideNavigationTransitionEffect.FromRight });
        }

        private void Button_GoGeneral_Click(object sender, RoutedEventArgs e)
        {
            Frame.Navigate(typeof(General), null, new SlideNavigationTransitionInfo() { Effect = SlideNavigationTransitionEffect.FromRight });
        }

        private void Button_GoNotification_Click(object sender, RoutedEventArgs e)
        {
            Frame.Navigate(typeof(Notification), null, new SlideNavigationTransitionInfo() { Effect = SlideNavigationTransitionEffect.FromRight });
        }
    }
}

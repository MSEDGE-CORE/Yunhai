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
    public sealed partial class General : Page
    {
        private bool _loading = true;

        public General()
        {
            this.InitializeComponent();
            Theme_Selection.SelectedIndex = (Application.Current as App).ThemeSelected;
            Switch_SplitView.IsOn = GeneralSettings.SplitViewEnabled;
            ComboBox_Enter.SelectedIndex = GeneralSettings.EnterAction;
            ComboBox_Shift_Enter.SelectedIndex = GeneralSettings.ShiftEnterAction;
            ComboBox_Control_Enter.SelectedIndex = GeneralSettings.ControlEnterAction;
            ComboBox_DefaultOpenPhoto.SelectedIndex = GeneralSettings.DefaultOpenPhoto;
            PhotoPreview_Theme_Selection.SelectedIndex = GeneralSettings.PhotoPreviewTheme;
            CheckBox_ExitSpace.IsChecked = GeneralSettings.ExitOnSpace;
            CheckBox_ExitSwipeDown.IsChecked = GeneralSettings.ExitOnSwipeDown;
            CheckBox_ExitTap.IsChecked = GeneralSettings.ExitOnTap;
            UpdateResetEnterButtonVisibility();
            _loading = false;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            // 标题交给 sheet host 显示
            Sheet.SetTitle("基础");
        }

        private void Theme_Selection_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            int ThemeSelected = Theme_Selection.SelectedIndex;
            if (ThemeSelected < 0) return;

            var app = Application.Current as App;
            app.ApplyTheme(ThemeSelected);

            Windows.Storage.ApplicationDataCompositeValue App_Theme = new Windows.Storage.ApplicationDataCompositeValue();
            App_Theme["App_Theme"] = ThemeSelected;
            app.LocalSettings.Values["App_Theme"] = App_Theme;
        }

        private void ComboBox_Enter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || ComboBox_Enter.SelectedIndex < 0) return;
            GeneralSettings.EnterAction = ComboBox_Enter.SelectedIndex;
            UpdateResetEnterButtonVisibility();
        }

        private void ComboBox_Shift_Enter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || ComboBox_Shift_Enter.SelectedIndex < 0) return;
            GeneralSettings.ShiftEnterAction = ComboBox_Shift_Enter.SelectedIndex;
            UpdateResetEnterButtonVisibility();
        }

        private void ComboBox_Control_Enter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || ComboBox_Control_Enter.SelectedIndex < 0) return;
            GeneralSettings.ControlEnterAction = ComboBox_Control_Enter.SelectedIndex;
            UpdateResetEnterButtonVisibility();
        }

        private void Switch_SplitView_Toggled(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            GeneralSettings.SplitViewEnabled = Switch_SplitView.IsOn;
            ApplySplitViewLayout();
        }

        private void ComboBox_DefaultOpenPhoto_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || ComboBox_DefaultOpenPhoto.SelectedIndex < 0) return;
            GeneralSettings.DefaultOpenPhoto = ComboBox_DefaultOpenPhoto.SelectedIndex;
        }

        private void CheckBox_ExitPreview_Click(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            if (sender == CheckBox_ExitSpace) GeneralSettings.ExitOnSpace = CheckBox_ExitSpace.IsChecked == true;
            else if (sender == CheckBox_ExitSwipeDown) GeneralSettings.ExitOnSwipeDown = CheckBox_ExitSwipeDown.IsChecked == true;
            else if (sender == CheckBox_ExitTap) GeneralSettings.ExitOnTap = CheckBox_ExitTap.IsChecked == true;
        }

        private static void ApplySplitViewLayout()
        {
            try
            {
                var rootFrame = Window.Current?.Content as Frame;
                var mainPage = rootFrame?.Content as MainPage;
                var mainFrame = mainPage?.FindName("MainFrame") as Frame;
                var navPage = mainFrame?.Content as NavPage;
                navPage?.RefreshSplitViewLayout(animate: true);
            }
            catch { }
        }

        private void UpdateResetEnterButtonVisibility()
        {
            bool isDefault = ComboBox_Enter.SelectedIndex == GeneralSettings.DefaultEnterAction
                && ComboBox_Shift_Enter.SelectedIndex == GeneralSettings.DefaultShiftEnterAction
                && ComboBox_Control_Enter.SelectedIndex == GeneralSettings.DefaultControlEnterAction;
            Button_Reset_Enter.Visibility = isDefault ? Visibility.Collapsed : Visibility.Visible;
        }

        private void Button_Reset_Enter_Click(object sender, RoutedEventArgs e)
        {
            _loading = true;
            try
            {
                GeneralSettings.EnterAction = GeneralSettings.DefaultEnterAction;
                GeneralSettings.ShiftEnterAction = GeneralSettings.DefaultShiftEnterAction;
                GeneralSettings.ControlEnterAction = GeneralSettings.DefaultControlEnterAction;
                ComboBox_Enter.SelectedIndex = GeneralSettings.DefaultEnterAction;
                ComboBox_Shift_Enter.SelectedIndex = GeneralSettings.DefaultShiftEnterAction;
                ComboBox_Control_Enter.SelectedIndex = GeneralSettings.DefaultControlEnterAction;
            }
            finally
            {
                _loading = false;
                UpdateResetEnterButtonVisibility();
            }
        }

        private void PhotoPreview_Theme_Selection_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || PhotoPreview_Theme_Selection.SelectedIndex < 0) return;
            GeneralSettings.PhotoPreviewTheme = PhotoPreview_Theme_Selection.SelectedIndex;
        }
    }
}

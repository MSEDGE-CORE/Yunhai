using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Foundation.Collections;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Navigation;

namespace YunhaiUWP.Pages.NewContactPages
{
    public sealed partial class NewGroupInvitations : Page
    {
        private ObservableCollection<Class_NewGroupInvitationInfo> _sortedList;

        public NewGroupInvitations()
        {
            this.InitializeComponent();
            this.NavigationCacheMode = NavigationCacheMode.Disabled;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            var app = Application.Current as App;
            if (app == null) return;

            if (_sortedList == null)
            {
                _sortedList = new ObservableCollection<Class_NewGroupInvitationInfo>();
                NewGroupInvitationList_ListView.ItemsSource = _sortedList;
            }

            app.NewGroupInvitationInfoList.CollectionChanged -= OnInvitationListChanged;
            app.NewGroupInvitationInfoList.CollectionChanged += OnInvitationListChanged;

            RefreshTimes();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            var app = Application.Current as App;
            if (app != null)
                app.NewGroupInvitationInfoList.CollectionChanged -= OnInvitationListChanged;
            base.OnNavigatedFrom(e);
        }

        private void OnInvitationListChanged(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            SyncSortedFromSource();
        }

        private void SyncSortedFromSource()
        {
            var app = Application.Current as App;
            if (app == null || _sortedList == null) return;

            var desired = app.NewGroupInvitationInfoList.OrderByDescending(x => x.InvitationUtc).ToList();

            // 按引用对齐（不只比 InvitationId）：源列表状态刷新用 RemoveAt+Insert 同位置替换新对象时，
            // 旧引用必须被移除，否则模型无 INPC 时界面文字不会更新。
            for (int i = _sortedList.Count - 1; i >= 0; i--)
            {
                if (!desired.Any(d => ReferenceEquals(d, _sortedList[i])))
                    _sortedList.RemoveAt(i);
            }

            for (int i = 0; i < desired.Count; i++)
            {
                if (i < _sortedList.Count && ReferenceEquals(_sortedList[i], desired[i]))
                    continue;
                var existIdx = _sortedList.IndexOf(desired[i]);
                if (existIdx >= 0) _sortedList.RemoveAt(existIdx);
                _sortedList.Insert(Math.Min(i, _sortedList.Count), desired[i]);
            }

            while (_sortedList.Count > desired.Count)
                _sortedList.RemoveAt(_sortedList.Count - 1);
        }

        private void RefreshTimes()
        {
            var app = Application.Current as App;
            if (app == null) return;
            foreach (var item in app.NewGroupInvitationInfoList)
                item.InvitationTime = NavPage.FormatRequestTime(item.InvitationUtc, item.HandledStatus, item.Direction ?? "received");
            SyncSortedFromSource();
        }

        private async void NewGroupInvitationList_ListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            // 不在 ItemClick 同步栈里直接清 SelectedIndex，延后到当前点击处理完成后执行
            /*_ = Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
            {
                NewGroupInvitationList_ListView.SelectedIndex = -1;
            });*/

            var info = e.ClickedItem as Class_NewGroupInvitationInfo;
            if (info == null || info.HandledStatus != 0)
            {
                return;
            }
            var rootFrame = Window.Current?.Content as Frame;
            var mainPage = rootFrame?.Content as MainPage;
            var mainFrame = mainPage?.FindName("MainFrame") as Frame;
            var navPage = mainFrame?.Content as Pages.NavPage;
            await navPage?.ShowSheetAsync(typeof(NewContactPages.FillFormForHandleGroupInvitation), info);
        }
    }
}

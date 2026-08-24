using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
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

        private void OnInvitationListChanged(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            SyncSortedFromSource();
        }

        private void SyncSortedFromSource()
        {
            var app = Application.Current as App;
            if (app == null || _sortedList == null) return;

            var desired = app.NewGroupInvitationInfoList.OrderByDescending(x => x.InvitationUtc).ToList();

            for (int i = _sortedList.Count - 1; i >= 0; i--)
            {
                if (!desired.Any(d => d.InvitationId == _sortedList[i].InvitationId))
                    _sortedList.RemoveAt(i);
            }

            for (int i = 0; i < desired.Count; i++)
            {
                if (i < _sortedList.Count && _sortedList[i].InvitationId == desired[i].InvitationId)
                    continue;
                _sortedList.Insert(i, desired[i]);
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
            var info = e.ClickedItem as Class_NewGroupInvitationInfo;
            if (info == null || info.HandledStatus != 0)
            {
                await Task.Delay(1000);
                NewGroupInvitationList_ListView.SelectedIndex = -1;
                return;
            }
            var rootFrame = Window.Current?.Content as Frame;
            var mainPage = rootFrame?.Content as MainPage;
            var mainFrame = mainPage?.FindName("MainFrame") as Frame;
            var navPage = mainFrame?.Content as Pages.NavPage;
            await navPage?.ShowSheetAsync(typeof(NewContactPages.FillFormForHandleGroupInvitation), info);
            NewGroupInvitationList_ListView.SelectedIndex = -1;
        }
    }
}

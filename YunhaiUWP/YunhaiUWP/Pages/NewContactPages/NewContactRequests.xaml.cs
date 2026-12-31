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
    public class SentDirectionVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language)
        {
            return string.Equals(value as string, "sent", StringComparison.OrdinalIgnoreCase) ? Visibility.Visible : Visibility.Collapsed;
        }
        public object ConvertBack(object value, Type targetType, object parameter, string language) { throw new NotImplementedException(); }
    }

    public sealed partial class NewContactRequests : Page
    {
        private ObservableCollection<Class_NewContactRequestInfo> _sortedList;

        public NewContactRequests()
        {
            this.InitializeComponent();
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            var app = Application.Current as App;
            if (app == null) return;

            if (_sortedList == null)
            {
                _sortedList = new ObservableCollection<Class_NewContactRequestInfo>();
                NewContactRequestList_ListView.ItemsSource = _sortedList;
            }

            app.NewContactRequestInfoList.CollectionChanged -= OnRequestListChanged;
            app.NewContactRequestInfoList.CollectionChanged += OnRequestListChanged;

            RefreshTimes();
        }

        private void OnRequestListChanged(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            SyncSortedFromSource();
        }

        private void SyncSortedFromSource()
        {
            var app = Application.Current as App;
            if (app == null || _sortedList == null) return;

            var desired = app.NewContactRequestInfoList.OrderByDescending(x => x.RequestUtc).ToList();

            for (int i = _sortedList.Count - 1; i >= 0; i--)
            {
                if (!desired.Any(d => d.RequestId == _sortedList[i].RequestId))
                    _sortedList.RemoveAt(i);
            }

            for (int i = 0; i < desired.Count; i++)
            {
                if (i < _sortedList.Count && _sortedList[i].RequestId == desired[i].RequestId)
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
            foreach (var item in app.NewContactRequestInfoList)
                item.RequestTime = NavPage.FormatRequestTime(item.RequestUtc, item.HandledStatus, item.Direction ?? "received");
            SyncSortedFromSource();
        }

        private async void Button_AddContact_Click(object sender, RoutedEventArgs e)
        {
            if (Sheet.IsInSheet())
                Sheet.Navigate(typeof(SearchForUser));
            else
                await Sheet.ShowSheetAsync(typeof(SearchForUser));
        }

        private async void NewContactRequestList_ListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            // 不在 ItemClick 同步栈里直接清 SelectedIndex，延后到当前点击处理完成后执行
            /*_ = Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
            {
                //NewContactRequestList_ListView.SelectedIndex = -1;
            });*/

            var info = e.ClickedItem as Class_NewContactRequestInfo;
            if (info == null || info.HandledStatus != 0 || string.Equals(info.Direction, "sent", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            var rootFrame = Window.Current?.Content as Frame;
            var mainPage = rootFrame?.Content as MainPage;
            var mainFrame = mainPage?.FindName("MainFrame") as Frame;
            var navPage = mainFrame?.Content as Pages.NavPage;
            await navPage?.ShowSheetAsync(typeof(NewContactPages.FillFormForHandleNewContactRequest), info);
        }
    }
}

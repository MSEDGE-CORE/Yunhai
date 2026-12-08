using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Windows.Globalization.Collation;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace YunhaiUWP.Pages.EditPages
{
    public sealed partial class InviteGroupMembersSelector : Page
    {
        private ObservableCollection<GroupInfoList> _contactGroups = new ObservableCollection<GroupInfoList>();
        private static CharacterGroupings _groupings = new CharacterGroupings();
        private string _groupId;

        public InviteGroupMembersSelector()
        {
            this.InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            // 标题交给 sheet host 显示
            Sheet.SetTitle("邀请成员");

            if (e.Parameter is string gid)
                _groupId = gid;
            LoadContacts();
        }

        private void LoadContacts()
        {
            var app = Application.Current as App;
            if (app?.ContactInfoList == null) return;

            var navPage = GetNavPage();
            var existingMembers = navPage?._cachedGroupInfo.ContainsKey(_groupId) == true
                ? navPage._cachedGroupInfo[_groupId].Item3 ?? new List<string>()
                : new List<string>();

            var available = app.ContactInfoList.Where(c => !existingMembers.Contains(c.ContactId)).ToList();

            foreach (var c in available)
            {
                var name = c.DisplayName;
                if (string.IsNullOrEmpty(name)) name = "#";
                c.GroupName = _groupings.Lookup(name.Substring(0, 1).ToUpper()) ?? "#";
                if (string.IsNullOrEmpty(c.GroupName) || c.GroupName == "\uFFFD") c.GroupName = "#";
            }

            var query = from item in available
                        orderby item.DisplayName
                        group item by item.GroupName into g
                        orderby g.Key
                        select new GroupInfoList(g) { Key = g.Key };

            _contactGroups = new ObservableCollection<GroupInfoList>(query);
            ContactSelectionGroupedView.Source = _contactGroups;
            ContactListForSelection_ListView.ItemsSource = ContactSelectionGroupedView.View;
        }

        private void ContactListForSelection_ListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
        }

        private async void Button_Invite_Click(object sender, RoutedEventArgs e)
        {
            var selectedContacts = ContactListForSelection_ListView.SelectedItems.Cast<Class_ContactInfo>().ToList();
            if (selectedContacts.Count == 0) return;

            Button_Invite.IsEnabled = false;
            try
            {
                var targetIds = selectedContacts.Select(c => c.ContactId).ToList();
                var success = await NavPage.InviteChatGroupMemberAsync(_groupId, targetIds);
                if (success)
                {
                    await CloseSheetOnUIThreadAsync();
                }
            }
            finally
            {
                await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    Button_Invite.IsEnabled = true;
                });
            }
        }

        private NavPage GetNavPage()
        {
            var rootFrame = Window.Current.Content as Frame;
            var mainPage = rootFrame?.Content as MainPage;
            var mainFrame = mainPage?.FindName("MainFrame") as Frame;
            return mainFrame?.Content as NavPage;
        }

        private async Task CloseSheetOnUIThreadAsync()
        {
            var tcs = new TaskCompletionSource<bool>();
            await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                try
                {
                    var rootFrame = Window.Current.Content as Frame;
                    var mainPage = rootFrame?.Content as MainPage;
                    var mainFrame = mainPage?.FindName("MainFrame") as Frame;
                    var navPage = mainFrame?.Content as NavPage;
                    navPage?.CloseSheet();
                    tcs.TrySetResult(true);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("InviteGroupMembersSelector CloseSheet error: " + ex);
                    tcs.TrySetResult(false);
                }
            });
            await tcs.Task.ConfigureAwait(false);
        }
    }
}

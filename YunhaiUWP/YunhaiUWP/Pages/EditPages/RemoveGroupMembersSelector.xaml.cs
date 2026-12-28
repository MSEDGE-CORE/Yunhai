using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Storage.Streams;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;

namespace YunhaiUWP.Pages.EditPages
{
    public sealed partial class RemoveGroupMembersSelector : Page
    {
        private ObservableCollection<Class_GroupMemberInfo> _members = new ObservableCollection<Class_GroupMemberInfo>();
        private string _groupId;

        public RemoveGroupMembersSelector()
        {
            this.InitializeComponent();
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            // 标题交给 sheet host 显示
            Sheet.SetTitle("移除成员");

            if (e.Parameter is string gid)
                _groupId = gid;
            await LoadMembersAsync();
        }

        private async Task LoadMembersAsync()
        {
            var app = Application.Current as App;
            if (app == null || string.IsNullOrEmpty(_groupId)) return;

            var myUserId = app.CurrentUserInfo?.UserId;
            var detail = await NavPage.FetchChatGroupDetailAsync(_groupId);
            if (detail?.GroupMembers == null) return;

            _members.Clear();
            foreach (var uid in detail.GroupMembers)
            {
                if (uid == myUserId) continue;

                var info = new Class_GroupMemberInfo { UserId = uid };
                var contact = app.ContactInfoList?.FirstOrDefault(c => c.ContactId == uid);
                if (contact != null)
                {
                    info.DisplayName = contact.ContactName ?? uid;
                    info.MemberImage = contact.ContactImage;
                }
                else
                {
                    info.DisplayName = uid;
                }

                if (info.MemberImage == null || info.DisplayName == uid)
                {
                    try
                    {
                        var userInfoJson = await NavPage.FetchUserInfoAsync(targetUserId: uid);
                        if (!string.IsNullOrEmpty(userInfoJson))
                        {
                            using var doc = System.Text.Json.JsonDocument.Parse(userInfoJson);
                            var root = doc.RootElement;
                            if (root.TryGetProperty("UserName", out var nameProp))
                            {
                                var userName = nameProp.GetString();
                                if (!string.IsNullOrEmpty(userName) && info.DisplayName == uid)
                                    info.DisplayName = userName;
                            }
                            if (info.MemberImage == null && root.TryGetProperty("UserImage", out var imgProp))
                            {
                                var b64 = imgProp.GetString();
                                if (!string.IsNullOrEmpty(b64))
                                {
                                    var bytes = Convert.FromBase64String(b64);
                                    var stream = new InMemoryRandomAccessStream();
                                    await stream.WriteAsync(bytes.AsBuffer());
                                    stream.Seek(0);
                                    var bmp = new BitmapImage();
                                    await bmp.SetSourceAsync(stream);
                                    info.MemberImage = bmp;
                                }
                            }
                        }
                    }
                    catch { }
                }

                _members.Add(info);
            }

            MemberListForRemoval_ListView.ItemsSource = _members;
        }

        private async void Button_Remove_Click(object sender, RoutedEventArgs e)
        {
            var selectedMembers = MemberListForRemoval_ListView.SelectedItems.Cast<Class_GroupMemberInfo>().ToList();
            if (selectedMembers.Count == 0) return;

            var names = string.Join("、", selectedMembers.Select(m => m.DisplayName));
            var dialog = new ContentDialog
            {
                Title = "移除成员",
                //Content = $"确定要将 {names} 移出群聊吗？",
                PrimaryButtonText = "移除",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close
            };
            //dialog.PrimaryButtonStyle = Application.Current.Resources["AccentButtonStyle"] as Style;
            var result = await dialog.ShowAsync();
            if (result != ContentDialogResult.Primary) return;

            Button_Remove.IsEnabled = false;
            try
            {
                var targetIds = selectedMembers.Select(m => m.UserId).ToList();
                var success = await NavPage.RemoveChatGroupMemberAsync(_groupId, targetIds);
                if (success)
                {
                    await CloseSheetOnUIThreadAsync();
                }
            }
            finally
            {
                await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    Button_Remove.IsEnabled = true;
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
                    Debug.WriteLine("RemoveGroupMembersSelector CloseSheet error: " + ex);
                    tcs.TrySetResult(false);
                }
            });
            await tcs.Task.ConfigureAwait(false);
        }
    }
}

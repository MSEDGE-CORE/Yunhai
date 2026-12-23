using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Storage.Streams;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;

namespace YunhaiUWP.Pages.EditPages
{
    public sealed partial class ChatGroupSideDetailView : Page
    {
        public ChatGroupSideDetailView()
        {
            this.InitializeComponent();
            ToggleSwitch_DoNotDisturb.Toggled += ToggleSwitch_DoNotDisturb_Toggled;
            Button_GoToContactDetail.Click += Button_GoToContactDetail_Click;
            GridView_GroupMembers.ItemsSource = _memberList;
        }

        private string _chatGroupId;
        private bool _isGroupType;
        private bool _isPersonalType;
        private bool _isOwner;
        private bool _isAdmin;
        private string _otherUserId;
        private ObservableCollection<Class_GroupMemberInfo> _memberList = new ObservableCollection<Class_GroupMemberInfo>();

        private void ToggleSwitch_DoNotDisturb_Toggled(object sender, RoutedEventArgs e)
        {
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            SideView.SetTitle("编辑聊天");

            _chatGroupId = e.Parameter as string ?? "";
            _isPersonalType = false;
            LoadSettings();
        }

        private async void LoadSettings()
        {
            var app = Application.Current as App;
            if (app == null || string.IsNullOrEmpty(_chatGroupId)) return;

            var groupInfo = app.ChatGroupInfo?.FirstOrDefault(g => g.ChatId == _chatGroupId);
            _isGroupType = string.Equals(groupInfo?.ChatGroupType, "Group", StringComparison.OrdinalIgnoreCase);
            _isPersonalType = string.Equals(groupInfo?.ChatGroupType, "Personal", StringComparison.OrdinalIgnoreCase);

            if (_isPersonalType)
            {
                GroupName.Text = app.CurrentUserInfo?.UserName ?? "";
                GroupImage.Source = app.CurrentUserInfo?.UserImage;
                UpdateVisibility();
                return;
            }

            if (!_isGroupType && groupInfo != null)
            {
                _otherUserId = GetNavPage()?.FindOtherUserIdInGroup(_chatGroupId);
            }

            if (groupInfo != null)
            {
                GroupName.Text = groupInfo.ChatName ?? "";
                GroupKeyName.Text = "标识名：" + (groupInfo.ChatGroupKeyName ?? "");
                GroupKeyName.Visibility = _isGroupType && !string.IsNullOrEmpty(groupInfo.ChatGroupKeyName) ? Visibility.Visible : Visibility.Collapsed;
                GroupDescription.Text = "描述：" + (groupInfo.ChatGroupDescription ?? "");
                GroupDescription.Visibility = _isGroupType && !string.IsNullOrEmpty(groupInfo.ChatGroupDescription) ? Visibility.Visible : Visibility.Collapsed;
                if (groupInfo.ChatImage != null)
                    GroupImage.Source = groupInfo.ChatImage;
            }

            var chatItem = app.ChatList?.FirstOrDefault(c => c.ChatId == _chatGroupId);
            if (chatItem != null)
            {
                ToggleSwitch_DoNotDisturb.IsOn = chatItem.DoNotDisturb >= 1;
            }

            var settings = await NavPage.FetchCustomizedChatGroupAsync(_chatGroupId);
            if (settings != null)
            {
                _isOwner = string.Equals(settings.MemberRole, "owner", StringComparison.OrdinalIgnoreCase);
                _isAdmin = string.Equals(settings.MemberRole, "admin", StringComparison.OrdinalIgnoreCase);

                ToggleSwitch_DoNotDisturb.IsOn = settings.DoNotDisturb >= 1;
                TextBox_RemarkForGroup.Text = settings.RemarkForGroup ?? "";
                TextBox_MyNickNameForGroup.Text = settings.MyNickName ?? "";
                GroupKeyName.Text = "标识名：" + (settings.ChatGroupKeyName ?? "");
                GroupKeyName.Visibility = _isGroupType && !string.IsNullOrEmpty(settings.ChatGroupKeyName) ? Visibility.Visible : Visibility.Collapsed;
                GroupDescription.Text = "描述：" + (settings.ChatGroupDescription ?? "");
                GroupDescription.Visibility = _isGroupType && !string.IsNullOrEmpty(settings.ChatGroupDescription) ? Visibility.Visible : Visibility.Collapsed;
            }

            NavPage.ChatGroupDetailDto detail = null;
            if (_isGroupType)
            {
                detail = await NavPage.FetchChatGroupDetailAsync(_chatGroupId);
                if (detail != null && (_isOwner || _isAdmin))
                {
                    TextBox_GroupNameSetting.Text = detail.ChatGroupName ?? "";
                    TextBox_GroupDescriptionSetting.Text = detail.ChatGroupDescription ?? "";
                }
                if (detail != null && detail.GroupMembers != null)
                {
                    await LoadMemberListAsync(detail.GroupMembers);
                }
            }
            else
            {
                Grid_GroupMembers.Visibility = Visibility.Collapsed;
            }

            UpdateVisibility();
        }

        private void UpdateVisibility()
        {
            if (_isPersonalType)
            {
                GroupKeyName.Visibility = Visibility.Collapsed;
                GroupDescription.Visibility = Visibility.Collapsed;
                Grid_GroupMembers.Visibility = Visibility.Collapsed;
                // Personal 只展示头像与名称，不提供任何编辑项
                Grid_GroupOwnerSetting.Visibility = Visibility.Collapsed;
                Grid_GroupNameSetting.Visibility = Visibility.Collapsed;
                Grid_GroupDescriptionSetting.Visibility = Visibility.Collapsed;
                Button_GoToContactDetail.Visibility = Visibility.Collapsed;
                Grid_DoNotDisturb.Visibility = Visibility.Collapsed;
                Grid_RemarkForGroup.Visibility = Visibility.Collapsed;
                Grid_MyNickNameForGroup.Visibility = Visibility.Collapsed;
                Button_DeleteChatGroup.Visibility = Visibility.Collapsed;
                Button_LeaveChatGroup.Visibility = Visibility.Collapsed;
                Button_InviteGroupMembers.Visibility = Visibility.Collapsed;
                Button_RemoveGroupMembers.Visibility = Visibility.Collapsed;
                return;
            }

            if (!_isGroupType)
            {
                GroupKeyName.Visibility = Visibility.Collapsed;
                GroupDescription.Visibility = Visibility.Collapsed;
            }
            Grid_GroupOwnerSetting.Visibility = _isGroupType && (_isOwner || _isAdmin) ? Visibility.Visible : Visibility.Collapsed;
            Button_GoToContactDetail.Visibility = !_isGroupType ? Visibility.Visible : Visibility.Collapsed;
            Grid_DoNotDisturb.Visibility = Visibility.Visible;
            Grid_RemarkForGroup.Visibility = _isGroupType ? Visibility.Visible : Visibility.Collapsed;
            Grid_MyNickNameForGroup.Visibility = _isGroupType ? Visibility.Visible : Visibility.Collapsed;

            Button_DeleteChatGroup.Visibility = (_isGroupType && _isOwner) ? Visibility.Visible : Visibility.Collapsed;
            Button_LeaveChatGroup.Visibility = (_isGroupType && !_isOwner) ? Visibility.Visible : Visibility.Collapsed;
            Button_InviteGroupMembers.Visibility = _isGroupType ? Visibility.Visible : Visibility.Collapsed;
            Button_RemoveGroupMembers.Visibility = (_isGroupType && (_isOwner || _isAdmin)) ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void Button_DeleteChatGroup_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new ContentDialog
            {
                Title = "解散群聊",
                Content = "确定要解散此群聊吗？此操作不可撤销。",
                PrimaryButtonText = "解散",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close
            };
            dialog.PrimaryButtonStyle = Application.Current.Resources["AccentButtonStyle"] as Style;
            var result = await dialog.ShowAsync();
            if (result != ContentDialogResult.Primary) return;

            var success = await NavPage.DismissChatGroupAsync(_chatGroupId);
            if (success)
            {
                RemoveGroupFromAllCollections();
                await SideView.Close();
                GetNavPage()?.ClearContentContainer();
            }
        }

        private async void Button_LeaveChatGroup_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new ContentDialog
            {
                Title = "退出群聊",
                Content = "确定要退出此群聊吗？",
                PrimaryButtonText = "退出",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close
            };
            dialog.PrimaryButtonStyle = Application.Current.Resources["AccentButtonStyle"] as Style;
            var result = await dialog.ShowAsync();
            if (result != ContentDialogResult.Primary) return;

            var success = await NavPage.LeaveChatGroupAsync(_chatGroupId);
            if (success)
            {
                RemoveGroupFromAllCollections();
                await SideView.Close();
                GetNavPage()?.ClearContentContainer();
            }
        }

        private void RemoveGroupFromAllCollections()
        {
            var app = Application.Current as App;
            if (app == null) return;

            var chatItem = app.ChatList?.FirstOrDefault(c => c.ChatId == _chatGroupId);
            if (chatItem != null)
                app.ChatList.Remove(chatItem);

            var groupInfo = app.ChatGroupInfo?.FirstOrDefault(g => g.ChatId == _chatGroupId);
            if (groupInfo != null)
                app.ChatGroupInfo.Remove(groupInfo);

            var bkgItem = app.BkgChatList?.FirstOrDefault(b => b.ChatId == _chatGroupId);
            if (bkgItem != null)
                app.BkgChatList.Remove(bkgItem);
        }

        private NavPage GetNavPage()
        {
            var rootFrame = Window.Current.Content as Frame;
            var mainPage = rootFrame?.Content as MainPage;
            var mainFrame = mainPage?.FindName("MainFrame") as Frame;
            return mainFrame?.Content as NavPage;
        }

        private async void Button_GoToContactDetail_Click(object sender, RoutedEventArgs e)
        {
            if (_isGroupType || string.IsNullOrEmpty(_otherUserId)) return;
            await SideView.Close();
            GetNavPage()?.ContentContainerNavigator(typeof(ContactDetailView), _otherUserId);
        }

        private async void Button_InviteGroupMembers_Click(object sender, RoutedEventArgs e)
        {
            if (!_isGroupType) return;
            Frame.Navigate(typeof(InviteGroupMembersSelector), _chatGroupId, new SlideNavigationTransitionInfo() { Effect = SlideNavigationTransitionEffect.FromRight });
        }

        private async void Button_RemoveGroupMembers_Click(object sender, RoutedEventArgs e)
        {
            if (!_isGroupType || !(_isOwner || _isAdmin)) return;
            Frame.Navigate(typeof(RemoveGroupMembersSelector), _chatGroupId, new SlideNavigationTransitionInfo() { Effect = SlideNavigationTransitionEffect.FromRight });
        }

        private async Task LoadMemberListAsync(List<string> memberIds)
        {
            _memberList.Clear();
            var app = Application.Current as App;
            if (app == null) return;

            foreach (var uid in memberIds)
            {
                var info = new Class_GroupMemberInfo { UserId = uid };
                var contact = app.ContactInfoList?.FirstOrDefault(c => c.ContactId == uid);
                if (contact != null)
                {
                    info.DisplayName = contact.ContactName ?? uid;
                    info.MemberImage = contact.ContactImage;
                }
                else if (string.Equals(uid, app.CurrentUserInfo?.UserId, StringComparison.OrdinalIgnoreCase))
                {
                    info.DisplayName = app.CurrentUserInfo?.UserName ?? uid;
                    info.MemberImage = app.CurrentUserInfo?.UserImage;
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

                _memberList.Add(info);
            }
        }

        private async void GridView_GroupMembers_ItemClick(object sender, ItemClickEventArgs e)
        {
            var member = e.ClickedItem as Class_GroupMemberInfo;
            if (member == null || string.IsNullOrEmpty(member.UserId)) return;
            await SideView.Close();
            GetNavPage()?.ContentContainerNavigator(typeof(ContactDetailView), member.UserId);
        }
    }
}

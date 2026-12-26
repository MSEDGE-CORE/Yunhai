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
        private bool _suppressDndUpload;

        private void SetDndIsOn(bool isOn)
        {
            // 仅同步屏蔽 IsOn 赋值触发的 Toggled，避免加载状态时误触发上传
            _suppressDndUpload = true;
            ToggleSwitch_DoNotDisturb.IsOn = isOn;
            _suppressDndUpload = false;
        }

        private async void ToggleSwitch_DoNotDisturb_Toggled(object sender, RoutedEventArgs e)
        {
            if (_suppressDndUpload || string.IsNullOrEmpty(_chatGroupId)) return;

            var value = ToggleSwitch_DoNotDisturb.IsOn ? 1 : 0;
            var app = Application.Current as App;
            var chatItem = app?.ChatList?.FirstOrDefault(c => c.ChatId == _chatGroupId);
            var previous = chatItem?.DoNotDisturb ?? 0;

            // 本地先即时生效，消息轮询缓存同步更新，避免被旧缓存覆盖
            if (chatItem != null) chatItem.DoNotDisturb = value;
            GetNavPage()?.SetCachedDoNotDisturb(_chatGroupId, value);

            var success = await NavPage.CustomizeChatGroupForUserAsync(_chatGroupId, doNotDisturb: value);
            if (!success)
            {
                SetDndIsOn(previous >= 1);
                if (chatItem != null) chatItem.DoNotDisturb = previous;
                GetNavPage()?.SetCachedDoNotDisturb(_chatGroupId, previous);
            }
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            //SideView.SetTitle("编辑聊天");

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
                _otherUserId = app.CurrentUserInfo?.UserId ?? "";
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
                SetDndIsOn(chatItem.DoNotDisturb >= 1);
            }

            var settings = await NavPage.FetchCustomizedChatGroupAsync(_chatGroupId);
            if (settings != null)
            {
                _isOwner = string.Equals(settings.MemberRole, "owner", StringComparison.OrdinalIgnoreCase);
                _isAdmin = string.Equals(settings.MemberRole, "admin", StringComparison.OrdinalIgnoreCase);

                SetDndIsOn(settings.DoNotDisturb >= 1);
                TextBlock_RemarkForGroup.Text = settings.RemarkForGroup ?? "";
                TextBlock_MyNickNameForGroup.Text = settings.MyNickName ?? "";
                GroupKeyName.Text = "标识名：" + (settings.ChatGroupKeyName ?? "");
                GroupKeyName.Visibility = _isGroupType && !string.IsNullOrEmpty(settings.ChatGroupKeyName) ? Visibility.Visible : Visibility.Collapsed;
                GroupDescription.Text = "描述：" + (settings.ChatGroupDescription ?? "");
                GroupDescription.Visibility = _isGroupType && !string.IsNullOrEmpty(settings.ChatGroupDescription) ? Visibility.Visible : Visibility.Collapsed;
            }

            NavPage.ChatGroupDetailDto detail = null;
            if (_isGroupType)
            {
                Grid_GroupMembers.Visibility = Visibility.Visible;
                detail = await NavPage.FetchChatGroupDetailAsync(_chatGroupId);
                if (detail != null)
                {
                    if (!string.IsNullOrEmpty(detail.ChatGroupName)) GroupName.Text = detail.ChatGroupName;
                    if (detail.GroupMembers != null)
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
            Grid_SearchForContent.Visibility = Visibility.Visible;
            if (_isPersonalType)
            {
                GroupKeyName.Visibility = Visibility.Collapsed;
                GroupDescription.Visibility = Visibility.Collapsed;
                Grid_GroupMembers.Visibility = Visibility.Collapsed;
                // Personal 只展示头像与名称，不提供任何编辑项
                Grid_GroupOwnerSetting.Visibility = Visibility.Collapsed;
                Grid_GroupNameSetting.Visibility = Visibility.Collapsed;
                Button_GoToContactDetail.Visibility = Visibility.Visible;
                Grid_GoToContactDetail2.Visibility = Visibility.Collapsed;
                Grid_DoNotDisturb.Visibility = Visibility.Collapsed;
                Grid_RemarkForGroup.Visibility = Visibility.Collapsed;
                Grid_MyNickNameForGroup.Visibility = Visibility.Collapsed;
                Button_LeaveChatGroup.Visibility = Visibility.Collapsed;
                SyncMemberActionItems();
                return;
            }

            if (!_isGroupType)
            {
                GroupKeyName.Visibility = Visibility.Collapsed;
                GroupDescription.Visibility = Visibility.Collapsed;
            }
            Grid_GroupOwnerSetting.Visibility = _isGroupType && (_isOwner || _isAdmin) ? Visibility.Visible : Visibility.Collapsed;
            Button_GoToContactDetail.Visibility = !_isGroupType ? Visibility.Visible : Visibility.Collapsed;
            Grid_GoToContactDetail2.Visibility = !_isGroupType ? Visibility.Visible : Visibility.Collapsed;
            Grid_DoNotDisturb.Visibility = Visibility.Visible;
            Grid_RemarkForGroup.Visibility = _isGroupType ? Visibility.Visible : Visibility.Collapsed;
            Grid_MyNickNameForGroup.Visibility = _isGroupType ? Visibility.Visible : Visibility.Collapsed;

            Button_LeaveChatGroup.Visibility = (_isGroupType && !_isOwner) ? Visibility.Visible : Visibility.Collapsed;
            SyncMemberActionItems();
        }

        // 把「邀请 / 移除」作为操作项追加在成员列表末尾，跟随 GridView 排布；权限沿用原加减号按钮规则
        private void SyncMemberActionItems()
        {
            for (int i = _memberList.Count - 1; i >= 0; i--)
            {
                if (_memberList[i].IsActionItem) _memberList.RemoveAt(i);
            }
            if (!_isGroupType) return;

            _memberList.Add(new Class_GroupMemberInfo
            {
                UserId = "",
                IsActionItem = true,
                ActionKind = "Invite",
                ActionGlyph = "\uE710",
                DisplayName = ""
            });

            if (_isOwner || _isAdmin)
            {
                _memberList.Add(new Class_GroupMemberInfo
                {
                    UserId = "",
                    IsActionItem = true,
                    ActionKind = "Remove",
                    ActionGlyph = "\uE738",
                    DisplayName = ""
                });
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
        
        private async void Button_GoToSearchChatHistory_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_chatGroupId)) return;
            await Sheet.ShowSheetAsync(typeof(SearchChatHistoryView), _chatGroupId);
            
        }

        private async void Button_GoToContactDetail_Click(object sender, RoutedEventArgs e)
        {
            if (_isGroupType || string.IsNullOrEmpty(_otherUserId)) return;
            await SideView.Close();
            GetNavPage()?.ContentContainerNavigator(typeof(ContactDetailView), _otherUserId);
        }

        // 编辑群组信息 / 备注 / 在本群昵称：分别 Sheet 到各自独立编辑页，
        // 侧边栏保持打开；Sheet 关闭后只刷新各自对应的部分，不整页重载。
        private async void Card_EditGroupInfo_Click(object sender, RoutedEventArgs e)
        {
            if (_isPersonalType || string.IsNullOrEmpty(_chatGroupId)) return;
            await Sheet.ShowSheetAsync(typeof(ChatGroupSettingsForOwner), _chatGroupId);
            await ReloadGroupInfoAsync();
        }

        private async void Card_RemarkForGroup_Click(object sender, RoutedEventArgs e)
        {
            if (_isPersonalType || string.IsNullOrEmpty(_chatGroupId)) return;
            await Sheet.ShowSheetAsync(typeof(ChatGroupEditRemark), _chatGroupId);
            await ReloadRemarkAsync();
        }

        private async void Card_MyNickNameForGroup_Click(object sender, RoutedEventArgs e)
        {
            if (_isPersonalType || string.IsNullOrEmpty(_chatGroupId)) return;
            await Sheet.ShowSheetAsync(typeof(ChatGroupEditNickName), _chatGroupId);
            await ReloadMyNickNameAsync();
        }

        private async Task OpenInviteMembersSheetAsync()
        {
            if (!_isGroupType || string.IsNullOrEmpty(_chatGroupId)) return;
            await Sheet.ShowSheetAsync(typeof(InviteGroupMembersSelector), _chatGroupId);
            await ReloadMembersAsync();
        }

        private async Task OpenRemoveMembersSheetAsync()
        {
            if (!_isGroupType || !(_isOwner || _isAdmin) || string.IsNullOrEmpty(_chatGroupId)) return;
            await Sheet.ShowSheetAsync(typeof(RemoveGroupMembersSelector), _chatGroupId);
            await ReloadMembersAsync();
        }

        // 只刷新群资料区（群名 / 群描述 / 群头像），不动成员列表、免打扰、备注、本群昵称
        private async Task ReloadGroupInfoAsync()
        {
            var app = Application.Current as App;
            if (app == null || string.IsNullOrEmpty(_chatGroupId) || !_isGroupType) return;

            // 若群里已在编辑页解散（集合中已移除），无需再刷 UI
            var groupInfo = app.ChatGroupInfo?.FirstOrDefault(g => g.ChatId == _chatGroupId);
            if (groupInfo == null) return;

            GroupImage.Source = groupInfo.ChatImage;
            GroupName.Text = groupInfo.ChatName ?? "";
            GroupDescription.Text = "描述：" + (groupInfo.ChatGroupDescription ?? "");
            GroupDescription.Visibility = !string.IsNullOrEmpty(groupInfo.ChatGroupDescription) ? Visibility.Visible : Visibility.Collapsed;

            var detail = await NavPage.FetchChatGroupDetailAsync(_chatGroupId);
            if (detail != null)
            {
                if (!string.IsNullOrEmpty(detail.ChatGroupName)) GroupName.Text = detail.ChatGroupName;
                GroupDescription.Text = "描述：" + (detail.ChatGroupDescription ?? "");
                GroupDescription.Visibility = !string.IsNullOrEmpty(detail.ChatGroupDescription) ? Visibility.Visible : Visibility.Collapsed;

                if (!string.IsNullOrEmpty(detail.GroupImageBase64) && detail.GroupImageBase64 != groupInfo.ChatImageBase64)
                {
                    var bmp = await App.Base64ToBitmapImageAsync(detail.GroupImageBase64);
                    if (bmp != null)
                    {
                        groupInfo.ChatImage = bmp;
                        groupInfo.ChatImageBase64 = detail.GroupImageBase64;
                        GroupImage.Source = bmp;
                        var chatItem = app.ChatList?.FirstOrDefault(c => c.ChatId == _chatGroupId);
                        if (chatItem != null) chatItem.ChatImage = bmp;
                        try { await App.SaveChatListLocallyAsync(app.CurrentUserInfo?.UserId, app.ChatList, app.ChatGroupInfo); } catch { }
                    }
                }
            }
        }

        // 只刷新备注显示
        private async Task ReloadRemarkAsync()
        {
            if (string.IsNullOrEmpty(_chatGroupId)) return;
            var settings = await NavPage.FetchCustomizedChatGroupAsync(_chatGroupId);
            if (settings != null)
                TextBlock_RemarkForGroup.Text = settings.RemarkForGroup ?? "";
        }

        // 只刷新在本群昵称显示
        private async Task ReloadMyNickNameAsync()
        {
            if (string.IsNullOrEmpty(_chatGroupId)) return;
            var settings = await NavPage.FetchCustomizedChatGroupAsync(_chatGroupId);
            if (settings != null)
                TextBlock_MyNickNameForGroup.Text = settings.MyNickName ?? "";
        }

        // 只刷新成员 GridView（含末尾加减号项）
        private async Task ReloadMembersAsync()
        {
            if (!_isGroupType || string.IsNullOrEmpty(_chatGroupId)) return;
            var detail = await NavPage.FetchChatGroupDetailAsync(_chatGroupId);
            if (detail?.GroupMembers != null)
            {
                await LoadMemberListAsync(detail.GroupMembers);
                SyncMemberActionItems();
            }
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
            //GridView_GroupMembers.SelectedIndex = -1;

            var member = e.ClickedItem as Class_GroupMemberInfo;
            if (member == null) return;

            if (member.IsActionItem)
            {
                if (member.ActionKind == "Invite") await OpenInviteMembersSheetAsync();
                else if (member.ActionKind == "Remove") await OpenRemoveMembersSheetAsync();
                GridView_GroupMembers.SelectedIndex = -1;
                return;
            }

            if (string.IsNullOrEmpty(member.UserId)) return;
            // 成员资料用 Sheet 打开，侧边详情 SideView 保持打开
            await Sheet.ShowSheetAsync(typeof(ContactDetailView), member.UserId);
            GridView_GroupMembers.SelectedIndex = -1;
        }
    }
}

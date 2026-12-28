using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;

namespace YunhaiUWP.Pages.EditPages
{
    /// <summary>
    /// 编辑群组信息（群主/管理员）：群头像预览、群名、群描述，以及群主解散群聊。
    /// 由 ChatGroupSideDetailView「编辑群组信息」以 Sheet 打开，参数为 chatGroupId。
    /// </summary>
    public sealed partial class ChatGroupSettingsForOwner : Page
    {
        private AppBarButton Button_SaveChanges;
        private string _chatGroupId = "";
        private bool _isGroupType;
        private bool _isOwner;
        private bool _isAdmin;
        private BitmapImage _selectedGroupImage;
        private string _selectedGroupImageBase64;

        public ChatGroupSettingsForOwner()
        {
            this.InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            Sheet.SetTitle("编辑群组信息");
            Button_SaveChanges = Sheet.SetCustomToolBarSaveButton("保存", Button_SaveChanges_Click);

            _chatGroupId = e.Parameter as string ?? "";
            _selectedGroupImage = null;
            _selectedGroupImageBase64 = null;
            LoadSettings();
        }

        private async void LoadSettings()
        {
            var app = Application.Current as App;
            if (app == null || string.IsNullOrEmpty(_chatGroupId)) return;

            var groupInfo = app.ChatGroupInfo?.FirstOrDefault(g => g.ChatId == _chatGroupId);
            _isGroupType = string.Equals(groupInfo?.ChatGroupType, "Group", StringComparison.OrdinalIgnoreCase);

            // 先用本地缓存填充，避免等待服务端期间空白
            if (groupInfo != null)
            {
                Image_GroupImage.Source = groupInfo.ChatImage;
                TextBox_GroupNameSetting.Text = groupInfo.ChatName ?? "";
                TextBox_GroupDescriptionSetting.Text = groupInfo.ChatGroupDescription ?? "";
            }

            var settings = await NavPage.FetchCustomizedChatGroupAsync(_chatGroupId);
            if (settings != null)
            {
                _isOwner = string.Equals(settings.MemberRole, "owner", StringComparison.OrdinalIgnoreCase);
                _isAdmin = string.Equals(settings.MemberRole, "admin", StringComparison.OrdinalIgnoreCase);
            }

            var detail = _isGroupType ? await NavPage.FetchChatGroupDetailAsync(_chatGroupId) : null;
            if (detail != null)
            {
                TextBox_GroupNameSetting.Text = detail.ChatGroupName ?? "";
                TextBox_GroupDescriptionSetting.Text = detail.ChatGroupDescription ?? "";
                if (!string.IsNullOrEmpty(detail.GroupImageBase64))
                {
                    try
                    {
                        var bmp = await App.Base64ToBitmapImageAsync(detail.GroupImageBase64);
                        if (bmp != null)
                        {
                            Image_GroupImage.Source = bmp;
                            if (groupInfo != null)
                            {
                                groupInfo.ChatImage = bmp;
                                groupInfo.ChatImageBase64 = detail.GroupImageBase64;
                            }
                            var chatItem = app.ChatList?.FirstOrDefault(c => c.ChatId == _chatGroupId);
                            if (chatItem != null) chatItem.ChatImage = bmp;
                        }
                    }
                    catch { }
                }
            }

            bool canEditDetail = _isGroupType && (_isOwner || _isAdmin);
            
            if (Button_SaveChanges != null)
                Button_SaveChanges.Visibility = canEditDetail ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void Button_SaveChanges_Click(object sender, RoutedEventArgs e)
        {
            var app = Application.Current as App;
            if (app == null || string.IsNullOrEmpty(_chatGroupId)) return;
            if (!(_isGroupType && (_isOwner || _isAdmin))) return;

            string newName = TextBox_GroupNameSetting.Text?.Trim() ?? "";
            string newDesc = TextBox_GroupDescriptionSetting.Text?.Trim() ?? "";

            if (Button_SaveChanges != null) Button_SaveChanges.IsEnabled = false;
            // 未重新选头像时传 null，服务端保留原头像；选过则传图片字节 Base64 原样保存
            var detailSuccess = await NavPage.SetChatGroupDetailAsync(_chatGroupId, newName, newDesc, _selectedGroupImageBase64);
            if (!detailSuccess)
            {
                if (Button_SaveChanges != null) Button_SaveChanges.IsEnabled = true;
                return;
            }

            var groupInfo = app.ChatGroupInfo?.FirstOrDefault(g => g.ChatId == _chatGroupId);
            // 有群备注时本地显示名（聊天页 header / 会话列表）仍应保留备注，不能被新群名覆盖
            var remark = GetNavPage()?.GetCachedRemarkForGroup(_chatGroupId) ?? "";
            if (string.IsNullOrEmpty(remark))
            {
                try
                {
                    var settings = await NavPage.FetchCustomizedChatGroupAsync(_chatGroupId);
                    remark = settings?.RemarkForGroup ?? "";
                }
                catch { }
            }
            var displayName = !string.IsNullOrEmpty(remark) ? remark : newName;
            if (groupInfo != null)
            {
                groupInfo.ChatName = displayName;
                groupInfo.ChatGroupDescription = newDesc;
            }

            var chatItem = app.ChatList?.FirstOrDefault(c => c.ChatId == _chatGroupId);
            if (chatItem != null)
            {
                chatItem.ChatName = displayName;
            }

            if (_selectedGroupImage != null && !string.IsNullOrEmpty(_selectedGroupImageBase64))
            {
                if (groupInfo != null)
                {
                    groupInfo.ChatImage = _selectedGroupImage;
                    groupInfo.ChatImageBase64 = _selectedGroupImageBase64;
                }
                if (chatItem != null) chatItem.ChatImage = _selectedGroupImage;
            }
            _selectedGroupImage = null;
            _selectedGroupImageBase64 = null;

            try
            {
                if (app.CurrentUserInfo != null)
                    await App.SaveChatListLocallyAsync(app.CurrentUserInfo.UserId, app.ChatList, app.ChatGroupInfo);
            }
            catch (Exception ex) { Debug.WriteLine("Save group detail chatlist error: " + ex); }

            GetNavPage()?.CloseSheet();
        }

        private async void Button_EditGroupImage_Click(object sender, RoutedEventArgs e)
        {
            // 选图后转码为 ≤512×512 PNG 并暂存 Base64，点「保存」时随 setChatGroupDetail 上传
            try
            {
                var picker = new FileOpenPicker
                {
                    ViewMode = PickerViewMode.Thumbnail,
                    SuggestedStartLocation = PickerLocationId.PicturesLibrary
                };
                picker.FileTypeFilter.Add(".png");
                picker.FileTypeFilter.Add(".jpg");
                picker.FileTypeFilter.Add(".jpeg");
                picker.FileTypeFilter.Add(".bmp");

                var file = await picker.PickSingleFileAsync();
                if (file == null) return;

                using (var fileStream = await file.OpenAsync(Windows.Storage.FileAccessMode.Read))
                {
                    var decoder = await BitmapDecoder.CreateAsync(fileStream);
                    uint originalWidth = decoder.PixelWidth;
                    uint originalHeight = decoder.PixelHeight;
                    uint targetWidth = originalWidth;
                    uint targetHeight = originalHeight;
                    if (originalWidth > 512 || originalHeight > 512)
                    {
                        double scale = Math.Min(512.0 / originalWidth, 512.0 / originalHeight);
                        targetWidth = (uint)Math.Max(1, Math.Floor(originalWidth * scale));
                        targetHeight = (uint)Math.Max(1, Math.Floor(originalHeight * scale));
                    }

                    using var softwareBitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
                    using var ms = new InMemoryRandomAccessStream();
                    var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, ms);
                    if (targetWidth != originalWidth || targetHeight != originalHeight)
                    {
                        encoder.BitmapTransform.ScaledWidth = targetWidth;
                        encoder.BitmapTransform.ScaledHeight = targetHeight;
                        encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
                    }
                    encoder.SetSoftwareBitmap(softwareBitmap);
                    await encoder.FlushAsync();

                    ms.Seek(0);
                    using (var reader = new DataReader(ms.GetInputStreamAt(0)))
                    {
                        await reader.LoadAsync((uint)ms.Size);
                        var bytes = new byte[(int)ms.Size];
                        reader.ReadBytes(bytes);
                        _selectedGroupImageBase64 = Convert.ToBase64String(bytes);
                    }

                    ms.Seek(0);
                    var bmp = new BitmapImage();
                    await bmp.SetSourceAsync(ms);
                    _selectedGroupImage = bmp;
                    Image_GroupImage.Source = bmp;
                }
            }
            catch (Exception ex) { Debug.WriteLine("Pick group image error: " + ex); }
        }

        private async void Button_DeleteChatGroup_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new ContentDialog
            {
                Title = "解散群聊",
                //Content = "此操作不可撤销",
                PrimaryButtonText = "解散",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close,
                
                
                
            };
            //dialog.PrimaryButtonStyle = Application.Current.Resources["AccentButtonStyle"] as Style;

            var result = await dialog.ShowAsync();
            if (result != ContentDialogResult.Primary) return;

            var success = await NavPage.DismissChatGroupAsync(_chatGroupId);
            if (success)
            {
                RemoveGroupFromAllCollections();
                GetNavPage()?.CloseSheet();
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

            try
            {
                if (app.CurrentUserInfo != null)
                    _ = App.SaveChatListLocallyAsync(app.CurrentUserInfo.UserId, app.ChatList, app.ChatGroupInfo);
            }
            catch { }
        }

        private NavPage GetNavPage()
        {
            var rootFrame = Window.Current?.Content as Frame;
            var mainPage = rootFrame?.Content as MainPage;
            var mainFrame = mainPage?.FindName("MainFrame") as Frame;
            return mainFrame?.Content as NavPage;
        }
    }
}

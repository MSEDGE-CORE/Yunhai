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

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace YunhaiUWP.Pages
{
    /// <summary>
    /// 可用于自身或导航至 Frame 内部的空白页。
    /// </summary>
    public sealed partial class ChatContentView : Page
    {
        public string thisChatId = "";
        public String ThisChatId
        {
            get { return thisChatId; }
            set
            {
                thisChatId = value;
                LoadChatContent(thisChatId);
            }
        }
        public ChatContentView()
        {
            this.InitializeComponent();
        }

        public void LoadChatContent(string chatId)
        {
            // Load chat content based on the provided chatId
            // This is a placeholder for actual implementation
            textBlock.Text = $"Loading content for chat: {chatId}";
        }

        public void RefreshChatContent()
        {
            // Refresh the chat content based on the current chatId
            //LoadChatContent(thisChatId);
        }

        public int TryGoBack()
        {
            return 1;
        }
    }
}

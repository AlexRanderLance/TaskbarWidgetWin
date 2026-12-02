using System;
using System.Diagnostics;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using TaskbarWidget.App.Data;

namespace TaskbarWidget.App
{
    public static class WebViewRuntime
    {
        private const string DownloadUrl = "https://go.microsoft.com/fwlink/p/?LinkId=2124703";
        private static bool _prompted;

        public static bool IsAvailable()
        {
            try
            {
                return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString());
            }
            catch (Exception ex)
            {
                AppPaths.Log("webview runtime unavailable: " + ex.Message);
                return false;
            }
        }

        public static bool EnsureAvailable()
        {
            if (IsAvailable())
            {
                return true;
            }

            if (_prompted)
            {
                return false;
            }

            _prompted = true;
            var result = MessageBox.Show(
                "未检测到 Microsoft Edge WebView2 Runtime。\n\n" +
                "面板界面依赖该组件；悬浮轮播条和托盘功能不受影响。\n\n" +
                "是否打开微软官方下载页面？安装完成后请重启 TaskbarWidget。",
                "TaskbarWidget",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (result == MessageBoxResult.Yes)
            {
                OpenDownloadPage();
            }

            return false;
        }

        public static void OpenDownloadPage()
        {
            try
            {
                Process.Start(new ProcessStartInfo(DownloadUrl) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                AppPaths.Log("open webview2 download: " + ex.Message);
            }
        }
    }
}

using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Margin
{
    internal sealed class AnswerView : Grid
    {
        private const string Host = "margin-answer.invalid";
        private const string Page = "https://margin-answer.invalid/index.html";
        private static Task<CoreWebView2Environment> environment;
        private readonly PlainAnswerView plain = new PlainAnswerView();
        private WebView2CompositionControl web;
        private bool ready;
        private string markdown = "";

        public AnswerView()
        {
            Children.Add(plain);
            Loaded += (sender, args) => Initialize();
            IsVisibleChanged += (sender, args) =>
            {
                if (IsVisible && IsLoaded) Initialize();
                else if (web != null) Release();
            };
            Loaded += (sender, args) => Appearance.Changed += RefreshTheme;
            Unloaded += (sender, args) => { Appearance.Changed -= RefreshTheme; Release(); };
        }

        private void RefreshTheme() { if (ready) Send(); }

        public void Render(string text)
        {
            markdown = text ?? "";
            if (ready) Send();
            else plain.Render(markdown);
        }

        private async void Initialize()
        {
            if (!IsVisible || web != null) return;
            string assets = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "answer-view");
            if (!File.Exists(Path.Combine(assets, "index.html"))) return;
            WebView2CompositionControl candidate = null;
            try
            {
                string profile = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\data\answer-renderer"));
                if (environment == null) environment = CoreWebView2Environment.CreateAsync(null, profile);
                candidate = new WebView2CompositionControl { IsHitTestVisible = false,
                    DefaultBackgroundColor = System.Drawing.Color.Transparent };
                web = candidate;
                Children.Insert(0, candidate);
                await candidate.EnsureCoreWebView2Async(await environment);
                if (web != candidate) return;
                CoreWebView2 core = candidate.CoreWebView2;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.AreBrowserAcceleratorKeysEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.SetVirtualHostNameToFolderMapping(Host, assets, CoreWebView2HostResourceAccessKind.Deny);
                core.NavigationStarting += (view, navigation) => navigation.Cancel = navigation.Uri != Page;
                core.NewWindowRequested += (view, navigation) => navigation.Handled = true;
                core.WebMessageReceived += (view, message) => HandleMessage(candidate, message);
                core.ProcessFailed += (view, failure) => { if (web == candidate) Release(); };
                core.Navigate(Page);
            }
            catch (Exception error)
            {
                Trace.WriteLine("Margin answer renderer: " + error.Message);
                if (web == candidate) Release();
            }
        }

        private void HandleMessage(WebView2CompositionControl candidate, CoreWebView2WebMessageReceivedEventArgs message)
        {
            if (web != candidate || message.Source != Page) return;
            string value = message.TryGetWebMessageAsString();
            if (value == "ready")
            {
                ready = true;
                Send();
                if (web != candidate) return;
                plain.Visibility = Visibility.Collapsed;
                candidate.IsHitTestVisible = true;
                return;
            }
            Uri uri;
            if (!value.StartsWith("link:", StringComparison.Ordinal) || !Uri.TryCreate(value.Substring(5), UriKind.Absolute, out uri) ||
                (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)) return;
            try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
            catch (System.ComponentModel.Win32Exception) { }
        }

        private void Send()
        {
            try
            {
                var serializer = new JavaScriptSerializer { MaxJsonLength = 16000000 };
                web.CoreWebView2.PostWebMessageAsJson(serializer.Serialize(new { markdown = markdown, theme = Appearance.Theme }));
            }
            catch (InvalidOperationException) { Release(); }
        }

        private void Release()
        {
            WebView2CompositionControl previous = web;
            web = null;
            ready = false;
            if (previous != null)
            {
                Children.Remove(previous);
                previous.Dispose();
            }
            plain.Visibility = Visibility.Visible;
            plain.Render(markdown);
        }
    }
}

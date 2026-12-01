using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics.Display;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Klyra_Remastered.Helpers;
using Klyra_Remastered.Models;
using Klyra_Remastered.Services;

namespace Klyra_Remastered.Services
{
    public sealed class PendingSitePermissionRequest
    {
        public string OriginDomain { get; set; }
        public string PromptMessage { get; set; }
        public string IconGlyph { get; set; }
        public Action AllowAction { get; set; }
        public Action DenyAction { get; set; }
    }

    public static class WebView2NativeUiHandler
    {
        private static readonly SemaphoreSlim _modalDialogLock = new SemaphoreSlim(1, 1);

        public static void ConfigureWebView2Engine(WebView2 webViewControl, CoreWebView2 core, bool isDark)
        {
            if (core == null) return;

            ApplyThemeSurface(webViewControl, core, isDark);

            // Completely disable intrusive Edge Chromium native UI surfaces
            core.Settings.IsBuiltInErrorPageEnabled = false;
            core.Settings.IsReputationCheckingRequired = false;
            core.Settings.AreDefaultScriptDialogsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = true; // Handled via ContextMenuRequested (e.Handled = true)
            core.Settings.AreDevToolsEnabled = true;
            core.Settings.IsWebMessageEnabled = true;
        }

        public static void ApplyThemeSurface(WebView2 webViewControl, CoreWebView2 core, bool isDark)
        {
            if (webViewControl != null)
            {
                webViewControl.Background = new SolidColorBrush(
                    isDark ? Color.FromArgb(255, 31, 31, 31) : Color.FromArgb(255, 255, 255, 255));
            }

            try
            {
                if (core?.Profile != null)
                {
                    core.Profile.PreferredColorScheme = isDark
                        ? CoreWebView2PreferredColorScheme.Dark
                        : CoreWebView2PreferredColorScheme.Light;
                }
            }
            catch { }
        }

        public static void AttachShieldHandlers(
            WebView2 webViewControl,
            CoreWebView2 core,
            Func<ElementTheme> getActiveTheme,
            Action<string> openUrlInNewTab,
            Action<string> openUrlInNewWindow,
            Action<PendingSitePermissionRequest> showPermissionBar,
            Action<string> onStatusBarTextChanged)
        {
            if (webViewControl == null || core == null) return;

            // 1. Native Windows 10 Context Menu (Right-Click)
            core.ContextMenuRequested += (sender, args) =>
            {
                ShowNativeContextMenu(
                    webViewControl,
                    sender,
                    args,
                    getActiveTheme != null ? getActiveTheme() : ElementTheme.Default,
                    openUrlInNewTab,
                    openUrlInNewWindow);
            };

            // 2. Native Windows 10 JavaScript Dialogs (alert, confirm, prompt, beforeunload)
            core.ScriptDialogOpening += (sender, args) =>
            {
                Deferral deferral = args.GetDeferral();
                var ignored = webViewControl.Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
                {
                    await HandleScriptDialogAsync(
                        args,
                        deferral,
                        getActiveTheme != null ? getActiveTheme() : ElementTheme.Default);
                });
            };

            // 3. Native Edge Legacy Site Permission Prompt Bar (Camera, Mic, Location, Notifications, Clipboard)
            core.PermissionRequested += (sender, args) =>
            {
                Deferral deferral = args.GetDeferral();
                args.Handled = true;

                string domain = UrlHelper.ExtractDomain(args.Uri);
                if (string.IsNullOrWhiteSpace(domain)) domain = args.Uri ?? L.T("WvDlg_ThisPage");

                string desc = DescribePermissionLocalized(args.PermissionKind, out string glyph);
                bool completed = false;

                var req = new PendingSitePermissionRequest
                {
                    OriginDomain = domain,
                    IconGlyph = glyph,
                    PromptMessage = L.F("Perm_FormatPrompt", domain, desc),
                    AllowAction = () =>
                    {
                        if (completed) return;
                        completed = true;
                        try
                        {
                            args.State = CoreWebView2PermissionState.Allow;
                            deferral.Complete();
                        }
                        catch { }
                    },
                    DenyAction = () =>
                    {
                        if (completed) return;
                        completed = true;
                        try
                        {
                            args.State = CoreWebView2PermissionState.Deny;
                            deferral.Complete();
                        }
                        catch { }
                    }
                };

                var ignored = webViewControl.Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    if (showPermissionBar != null)
                    {
                        showPermissionBar(req);
                    }
                    else
                    {
                        req.DenyAction();
                    }
                });
            };

            // 4. Native Bottom-Left Rectangular Link Hover Status Bar
            core.StatusBarTextChanged += (sender, evt) =>
            {
                string statusText = string.Empty;
                try { statusText = sender.StatusBarText; } catch { }
                var ignored = webViewControl.Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
                {
                    onStatusBarTextChanged?.Invoke(statusText ?? string.Empty);
                });
            };

            // 5. Native Windows 10 HTTP Basic Authentication Dialog
            core.BasicAuthenticationRequested += (sender, args) =>
            {
                Deferral deferral = args.GetDeferral();
                var ignored = webViewControl.Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
                {
                    await HandleBasicAuthDialogAsync(
                        args,
                        deferral,
                        getActiveTheme != null ? getActiveTheme() : ElementTheme.Default);
                });
            };
        }

        private static void ShowNativeContextMenu(
            WebView2 webViewControl,
            CoreWebView2 core,
            CoreWebView2ContextMenuRequestedEventArgs args,
            ElementTheme theme,
            Action<string> openUrlInNewTab,
            Action<string> openUrlInNewWindow)
        {
            Deferral deferral = args.GetDeferral();
            args.Handled = true;

            bool deferralDone = false;
            void CompleteDeferralOnce()
            {
                if (deferralDone) return;
                deferralDone = true;
                try { deferral.Complete(); } catch { }
            }

            // Index built-in Chromium command IDs so privileged operations (Copy Image, Save Image As, Paste, Cut) work natively
            var commandMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            try
            {
                CollectMenuCommands(args.MenuItems, commandMap);
            }
            catch { }

            CoreWebView2ContextMenuTarget target = args.ContextMenuTarget;
            Point rawLocation = args.Location;

            var ignored = webViewControl.Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                try
                {
                    var menu = new MenuFlyout();
                    var presenterStyle = new Style(typeof(MenuFlyoutPresenter));
                    presenterStyle.Setters.Add(new Setter(FrameworkElement.RequestedThemeProperty, theme));
                    presenterStyle.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(0)));
                    menu.MenuFlyoutPresenterStyle = presenterStyle;

                    FontFamily iconFont = new FontFamily("Segoe MDL2 Assets");

                    void AddCommandIdItem(string text, string glyph, string commandName, Action fallback = null, bool isEnabled = true)
                    {
                        var item = new MenuFlyoutItem
                        {
                            Text = text,
                            IsEnabled = isEnabled,
                            Icon = new FontIcon { FontFamily = iconFont, Glyph = glyph }
                        };
                        item.Click += (s, e) =>
                        {
                            if (commandMap.TryGetValue(commandName, out int cmdId))
                            {
                                try { args.SelectedCommandId = cmdId; } catch { }
                                CompleteDeferralOnce();
                            }
                            else
                            {
                                CompleteDeferralOnce();
                                fallback?.Invoke();
                            }
                        };
                        menu.Items.Add(item);
                    }

                    void AddCustomItem(string text, string glyph, Action action, bool isEnabled = true)
                    {
                        var item = new MenuFlyoutItem
                        {
                            Text = text,
                            IsEnabled = isEnabled,
                            Icon = new FontIcon { FontFamily = iconFont, Glyph = glyph }
                        };
                        item.Click += (s, e) =>
                        {
                            CompleteDeferralOnce();
                            action?.Invoke();
                        };
                        menu.Items.Add(item);
                    }

                    bool hasAnyGroup = false;

                    // Group A: Link actions
                    if (target != null && target.HasLinkUri && !string.IsNullOrWhiteSpace(target.LinkUri))
                    {
                        string linkUri = target.LinkUri;
                        AddCustomItem(L.T("WvCtx_OpenLinkNewTab"), "\uE710", () => openUrlInNewTab?.Invoke(linkUri));
                        if (openUrlInNewWindow != null)
                        {
                            AddCustomItem(L.T("WvCtx_OpenLinkNewWin"), "\uE8A7", () => openUrlInNewWindow.Invoke(linkUri));
                        }
                        AddCustomItem(L.T("WvCtx_CopyLink"), "\uE8C8", () => CopyPlainTextToClipboard(linkUri));
                        hasAnyGroup = true;
                    }

                    // Group B: Image actions
                    if (target != null && (target.Kind == CoreWebView2ContextMenuTargetKind.Image || target.HasSourceUri) &&
                        !string.IsNullOrWhiteSpace(target.SourceUri))
                    {
                        if (hasAnyGroup) menu.Items.Add(new MenuFlyoutSeparator());
                        string srcUri = target.SourceUri;
                        AddCustomItem(L.T("WvCtx_OpenImgNewTab"), "\uE8B9", () => openUrlInNewTab?.Invoke(srcUri));
                        AddCommandIdItem(L.T("WvCtx_SaveImgAs"), "\uE74E", "saveImageAs", () => openUrlInNewTab?.Invoke(srcUri));
                        if (commandMap.ContainsKey("copyImage"))
                        {
                            AddCommandIdItem(L.T("WvCtx_CopyImg"), "\uE8C8", "copyImage");
                        }
                        AddCustomItem(L.T("WvCtx_CopyImgLink"), "\uE71B", () => CopyPlainTextToClipboard(srcUri));
                        hasAnyGroup = true;
                    }

                    // Group C: Editable text box actions
                    if (target != null && target.IsEditable)
                    {
                        if (hasAnyGroup) menu.Items.Add(new MenuFlyoutSeparator());
                        bool hasSel = target.HasSelection;
                        AddCommandIdItem(L.T("WvCtx_Cut"), "\uE8C6", "cut",
                            () => { try { _ = webViewControl.ExecuteScriptAsync("document.execCommand('cut');"); } catch { } },
                            isEnabled: hasSel);
                        AddCommandIdItem(L.T("WvCtx_Copy"), "\uE8C8", "copy",
                            () => { if (hasSel) CopyPlainTextToClipboard(target.SelectionText); },
                            isEnabled: hasSel);
                        AddCommandIdItem(L.T("WvCtx_Paste"), "\uE77F", "paste",
                            () => { try { _ = webViewControl.ExecuteScriptAsync("document.execCommand('paste');"); } catch { } });
                        menu.Items.Add(new MenuFlyoutSeparator());
                        AddCommandIdItem(L.T("WvCtx_SelectAll"), "\uE8B3", "selectAll",
                            () => { try { _ = webViewControl.ExecuteScriptAsync("document.execCommand('selectAll');"); } catch { } });
                        hasAnyGroup = true;
                    }
                    else if (target != null && target.HasSelection && !string.IsNullOrWhiteSpace(target.SelectionText))
                    {
                        // Group D: Selected page text
                        if (hasAnyGroup) menu.Items.Add(new MenuFlyoutSeparator());
                        string selected = target.SelectionText.Trim();
                        AddCommandIdItem(L.T("WvCtx_Copy"), "\uE8C8", "copy", () => CopyPlainTextToClipboard(selected));
                        string preview = selected.Length > 26 ? selected.Substring(0, 26) + "..." : selected;
                        AddCustomItem(L.F("Err_SearchWebFormat", preview), "\uE721", () =>
                        {
                            string searchUrl = UrlHelper.BuildSearchUrl(selected, BrowserDataService.Instance.Settings.SearchEngine);
                            openUrlInNewTab?.Invoke(searchUrl);
                        });
                        AddCommandIdItem(L.T("WvCtx_SelectAll"), "\uE8B3", "selectAll",
                            () => { try { _ = webViewControl.ExecuteScriptAsync("document.execCommand('selectAll');"); } catch { } });
                        hasAnyGroup = true;
                    }

                    // Group E: Standard Page Navigation & Tools (when not inside input box)
                    if (target == null || !target.IsEditable)
                    {
                        if (hasAnyGroup) menu.Items.Add(new MenuFlyoutSeparator());

                        AddCustomItem(L.T("Common_Back"), "\uE72B", () => { if (webViewControl.CanGoBack) webViewControl.GoBack(); }, webViewControl.CanGoBack);
                        AddCustomItem(L.T("Nav_ForwardTooltip").Split(' ')[0], "\uE72A", () => { if (webViewControl.CanGoForward) webViewControl.GoForward(); }, webViewControl.CanGoForward);
                        AddCustomItem(L.T("Nav_RefreshTooltip").Split(' ')[0], "\uE72C", () => webViewControl.Reload());

                        menu.Items.Add(new MenuFlyoutSeparator());

                        if (target == null || !target.HasSelection)
                        {
                            AddCommandIdItem(L.T("WvCtx_SelectAll"), "\uE8B3", "selectAll",
                                () => { try { _ = webViewControl.ExecuteScriptAsync("document.execCommand('selectAll');"); } catch { } });
                        }

                        AddCustomItem(L.T("Menu_Print"), "\uE749", () =>
                        {
                            try
                            {
                                core.ShowPrintUI(CoreWebView2PrintDialogKind.Browser);
                            }
                            catch
                            {
                                try { _ = webViewControl.ExecuteScriptAsync("window.print();"); } catch { }
                            }
                        });
                    }

                    // Group F: Developer Tools ("Inspect element")
                    menu.Items.Add(new MenuFlyoutSeparator());
                    AddCustomItem(L.T("WvCtx_Inspect"), "\uE943", () =>
                    {
                        try { core.OpenDevToolsWindow(); } catch { }
                    });

                    menu.Closed += (s, e) => CompleteDeferralOnce();

                    Point dipLocation = ConvertContextMenuPointToDips(webViewControl, rawLocation);
                    menu.ShowAt(webViewControl, dipLocation);
                }
                catch
                {
                    CompleteDeferralOnce();
                }
            });
        }

        private static void CollectMenuCommands(IList<CoreWebView2ContextMenuItem> items, Dictionary<string, int> map)
        {
            if (items == null) return;
            foreach (var item in items)
            {
                if (item == null) continue;
                if (!string.IsNullOrWhiteSpace(item.Name) && item.IsEnabled && !map.ContainsKey(item.Name))
                {
                    map[item.Name] = item.CommandId;
                }
                if (item.Children != null && item.Children.Count > 0)
                {
                    CollectMenuCommands(item.Children, map);
                }
            }
        }

        private static Point ConvertContextMenuPointToDips(WebView2 webViewControl, Point rawPoint)
        {
            double scale = 1.0;
            try
            {
                scale = DisplayInformation.GetForCurrentView().RawPixelsPerViewPixel;
                if (scale <= 0) scale = 1.0;
            }
            catch { }

            double x = rawPoint.X / scale;
            double y = rawPoint.Y / scale;

            // Clamp safely inside control bounds
            if (webViewControl.ActualWidth > 0) x = Math.Max(0, Math.Min(webViewControl.ActualWidth - 2, x));
            if (webViewControl.ActualHeight > 0) y = Math.Max(0, Math.Min(webViewControl.ActualHeight - 2, y));

            return new Point(x, y);
        }

        private static void CopyPlainTextToClipboard(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            try
            {
                var pkg = new DataPackage();
                pkg.SetText(text);
                Clipboard.SetContent(pkg);
            }
            catch { }
        }

        private static async Task HandleScriptDialogAsync(
            CoreWebView2ScriptDialogOpeningEventArgs args,
            Deferral deferral,
            ElementTheme theme)
        {
            await _modalDialogLock.WaitAsync();
            try
            {
                string domain = UrlHelper.ExtractDomain(args.Uri);
                if (string.IsNullOrWhiteSpace(domain)) domain = L.T("WvDlg_ThisPage");

                var bodyStack = new StackPanel { Spacing = 12, MinWidth = 340 };
                bodyStack.Children.Add(new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(args.Message)
                        ? (args.Kind == CoreWebView2ScriptDialogKind.Beforeunload
                            ? L.T("WvDlg_BeforeUnloadBody")
                            : string.Empty)
                        : args.Message,
                    FontSize = 14,
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true
                });

                TextBox promptInput = null;
                if (args.Kind == CoreWebView2ScriptDialogKind.Prompt)
                {
                    promptInput = new TextBox
                    {
                        Text = args.DefaultText ?? string.Empty
                    };
                    promptInput.Loaded += (s, e) =>
                    {
                        promptInput.Focus(FocusState.Programmatic);
                        promptInput.SelectAll();
                    };
                    bodyStack.Children.Add(promptInput);
                }

                var dlg = new ContentDialog
                {
                    RequestedTheme = theme,
                    CornerRadius = new CornerRadius(0),
                    Content = bodyStack
                };

                switch (args.Kind)
                {
                    case CoreWebView2ScriptDialogKind.Alert:
                        dlg.Title = L.F("WvDlg_Says", domain);
                        dlg.PrimaryButtonText = L.T("Common_OK");
                        dlg.DefaultButton = ContentDialogButton.Primary;
                        break;

                    case CoreWebView2ScriptDialogKind.Confirm:
                        dlg.Title = L.F("WvDlg_Asks", domain);
                        dlg.PrimaryButtonText = L.T("Common_OK");
                        dlg.CloseButtonText = L.T("Common_Cancel");
                        dlg.DefaultButton = ContentDialogButton.Primary;
                        break;

                    case CoreWebView2ScriptDialogKind.Prompt:
                        dlg.Title = L.F("WvDlg_Prompts", domain);
                        dlg.PrimaryButtonText = L.T("Common_OK");
                        dlg.CloseButtonText = L.T("Common_Cancel");
                        dlg.DefaultButton = ContentDialogButton.Primary;
                        break;

                    case CoreWebView2ScriptDialogKind.Beforeunload:
                        dlg.Title = L.T("WvDlg_LeaveTitle");
                        dlg.PrimaryButtonText = L.T("WvDlg_LeaveBtn");
                        dlg.CloseButtonText = L.T("WvDlg_StayBtn");
                        dlg.DefaultButton = ContentDialogButton.Primary;
                        break;
                }

                ContentDialogResult res = await dlg.ShowAsync();
                if (res == ContentDialogResult.Primary)
                {
                    if (args.Kind == CoreWebView2ScriptDialogKind.Prompt && promptInput != null)
                    {
                        args.ResultText = promptInput.Text ?? string.Empty;
                    }
                    args.Accept();
                }
            }
            catch
            {
                // If another ContentDialog was already open, fail safely without hanging script execution
            }
            finally
            {
                try { deferral.Complete(); } catch { }
                _modalDialogLock.Release();
            }
        }

        private static async Task HandleBasicAuthDialogAsync(
            CoreWebView2BasicAuthenticationRequestedEventArgs args,
            Deferral deferral,
            ElementTheme theme)
        {
            await _modalDialogLock.WaitAsync();
            try
            {
                string host = UrlHelper.ExtractDomain(args.Uri);
                if (string.IsNullOrWhiteSpace(host)) host = args.Uri ?? "Server";

                var userBox = new TextBox
                {
                    Header = L.T("WvDlg_AuthUserHeader"),
                    PlaceholderText = L.T("WvDlg_AuthUserPlaceholder")
                };

                var passBox = new PasswordBox
                {
                    Header = L.T("WvDlg_AuthPassHeader"),
                    PlaceholderText = L.T("WvDlg_AuthPassHeader")
                };

                var stack = new StackPanel { Spacing = 12, MinWidth = 340 };
                stack.Children.Add(new TextBlock
                {
                    Text = L.F("WvDlg_AuthServerPrompt", host),
                    FontSize = 13.5,
                    TextWrapping = TextWrapping.Wrap
                });
                stack.Children.Add(userBox);
                stack.Children.Add(passBox);

                var dlg = new ContentDialog
                {
                    Title = L.T("WvDlg_AuthTitle"),
                    RequestedTheme = theme,
                    CornerRadius = new CornerRadius(0),
                    Content = stack,
                    PrimaryButtonText = L.T("WvDlg_SignInBtn"),
                    CloseButtonText = L.T("Common_Cancel"),
                    DefaultButton = ContentDialogButton.Primary
                };

                ContentDialogResult res = await dlg.ShowAsync();
                if (res == ContentDialogResult.Primary)
                {
                    args.Response.UserName = userBox.Text ?? string.Empty;
                    args.Response.Password = passBox.Password ?? string.Empty;
                }
                else
                {
                    args.Cancel = true;
                }
            }
            catch
            {
                try { args.Cancel = true; } catch { }
            }
            finally
            {
                try { deferral.Complete(); } catch { }
                _modalDialogLock.Release();
            }
        }

        private static string DescribePermissionLocalized(CoreWebView2PermissionKind kind, out string glyph)
        {
            switch (kind)
            {
                case CoreWebView2PermissionKind.Camera:
                    glyph = "\uE714";
                    return L.T("Perm_Camera");
                case CoreWebView2PermissionKind.Microphone:
                    glyph = "\uE720";
                    return L.T("Perm_Mic");
                case CoreWebView2PermissionKind.Geolocation:
                    glyph = "\uE707";
                    return L.T("Perm_Location");
                case CoreWebView2PermissionKind.Notifications:
                    glyph = "\uEA8F";
                    return L.T("Perm_Notifications");
                case CoreWebView2PermissionKind.ClipboardRead:
                    glyph = "\uE77F";
                    return L.T("Perm_Clipboard");
                case CoreWebView2PermissionKind.MultipleAutomaticDownloads:
                    glyph = "\uE896";
                    return L.T("Perm_MultiDownloads");
                case CoreWebView2PermissionKind.FileReadWrite:
                    glyph = "\uE8B7";
                    return L.T("Perm_Files");
                default:
                    glyph = "\uE72E";
                    return L.F("Perm_Generic", kind);
            }
        }
    }
}


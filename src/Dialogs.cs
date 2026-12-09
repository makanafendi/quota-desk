using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Runtime.InteropServices;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace CodexUsage
{
    public static class DialogHelpers
    {
        public static Window CreateStyledDialog(Window owner, string title, double width, double height, ThemePalette palette)
        {
            var work = SystemParameters.WorkArea;
            double safeWidth = (work.Width > 0) ? Math.Min(width, Math.Max(420, work.Width - 40)) : width;

            var w = new Window
            {
                Owner = owner,
                Title = title,
                Width = safeWidth,
                MinWidth = safeWidth,
                MaxWidth = safeWidth,
                SizeToContent = SizeToContent.Height,
                MinHeight = 180,
                MaxHeight = (work.Height > 0) ? Math.Max(360, work.Height - 32) : 900,
                WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Background = palette.BgSurface,
                Foreground = palette.TextPrimary,
                FontFamily = UiControls.UiFont,
                UseLayoutRounding = true,
                SnapsToDevicePixels = true
            };
            UiControls.ApplyModernScrollBars(w, palette);
            w.SourceInitialized += delegate { ThemePalette.ApplyWindowTitleBarTheme(w, palette.IsDark); };
            w.ContentRendered += delegate
            {
                RefitToContent(w);
                var hwnd = new WindowInteropHelper(w).Handle;
                if (hwnd != IntPtr.Zero)
                    SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002);
            };
            w.KeyDown += delegate (object s, KeyEventArgs e)
            {
                if (e.Key == Key.Escape) w.Close();
            };
            return w;
        }

        public static void RefitToContent(Window window)
        {
            if (window == null) return;
            double width = window.Width;
            if (double.IsNaN(width) || width < 1) width = window.ActualWidth;
            window.SizeToContent = SizeToContent.Height;
            window.UpdateLayout();
            double height = window.ActualHeight;
            double maxH = window.MaxHeight;
            if (!double.IsNaN(maxH) && maxH > 0 && !double.IsPositiveInfinity(maxH) && height > maxH)
                height = maxH;
            if (height < window.MinHeight) height = window.MinHeight;
            window.SizeToContent = SizeToContent.Manual;
            window.Width = Math.Ceiling(width);
            window.MinWidth = window.Width;
            window.MaxWidth = window.Width;
            window.Height = Math.Ceiling(height);
        }

        public static Panel MakeRightButtonBar(params Button[] rightmostFirst)
        {
            var wrap = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                FlowDirection = FlowDirection.RightToLeft,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            if (rightmostFirst == null) return wrap;
            foreach (var btn in rightmostFirst)
            {
                if (btn == null) continue;
                btn.FlowDirection = FlowDirection.LeftToRight;
                btn.Margin = new Thickness(8, 4, 0, 0);
                wrap.Children.Add(btn);
            }
            return wrap;
        }

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

        public static void OpenExternalUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return;
            Uri parsed;
            if (!Uri.TryCreate(url, UriKind.Absolute, out parsed)) return;
            if (parsed.Scheme != Uri.UriSchemeHttps && parsed.Scheme != Uri.UriSchemeHttp) return;
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        }

        public static bool TryCopyToClipboard(string text)
        {
            if (text == null) return false;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    Clipboard.SetText(text);
                    return true;
                }
                catch
                {
                    System.Threading.Thread.Sleep(35 * (attempt + 1));
                }
            }
            return false;
        }
    }

    public sealed class AddAccountDialog
    {
        private readonly Window _window;
        private readonly Window _hostWindow;
        private readonly AccountService _service;
        private readonly ThemePalette _palette;
        private readonly string _provider;
        private readonly AccountRecord _reauthAccount;
        private readonly ActiveCodexStatus _activeCodex;
        private readonly ActiveGrokStatus _activeGrok;
        private readonly ActiveClaudeStatus _activeClaude;
        private CodexBinaryInfo _antigravityBinary;
        private readonly string _customAntigravityPath;
        private readonly bool _hideEmails;
        private readonly bool _hasExistingAntigravity;
        private readonly Action _onOpenAgManual;
        private readonly Action<string, bool> _onNotify;

        private string _tab;
        private string _selectedColor = "emerald";
        private TextBox _labelBox;
        private TextBox _noteBox;
        private TextBox _agEmailBox;
        private CheckBox _agCreateNewCheck;
        private StackPanel _contentHost;
        private Panel _colorSwatchHost;
        private Border _errorBox;
        private TextBlock _errorText;
        private StackPanel _tabHost;
        private Button _cancelLoginBtn;

        private LoginSessionInfo _activeSession;
        private bool _busy;
        private bool _closed;
        private Action _embeddedClose;
        private Border _embedHost;

        public AddAccountDialog(
            Window owner,
            AccountService service,
            ThemePalette palette,
            string provider,
            AccountRecord reauthAccount,
            ActiveCodexStatus activeCodex,
            ActiveGrokStatus activeGrok,
            ActiveClaudeStatus activeClaude,
            CodexBinaryInfo antigravityBinary,
            string customAntigravityPath,
            bool hideEmails,
            bool hasExistingAntigravity,
            string defaultColor,
            Action onOpenAgManual,
            Action<string, bool> onNotify)
        {
            _service = service;
            _palette = palette;
            _provider = Providers.Normalize(reauthAccount != null ? reauthAccount.provider : provider);
            _reauthAccount = reauthAccount;
            _activeCodex = activeCodex;
            _activeGrok = activeGrok;
            _activeClaude = activeClaude;
            _antigravityBinary = antigravityBinary;
            _customAntigravityPath = customAntigravityPath;
            _hideEmails = hideEmails;
            _hasExistingAntigravity = hasExistingAntigravity;
            _onOpenAgManual = onOpenAgManual;
            _onNotify = onNotify;

            if (_provider == Providers.Antigravity)
                _tab = "ag_live";
            else if (_provider == Providers.Claude)
                _tab = "oauth";
            else if (_provider == Providers.Grok)
                _tab = "device";
            else
                _tab = "oauth";

            if (reauthAccount != null && !string.IsNullOrEmpty(reauthAccount.color))
                _selectedColor = reauthAccount.color;
            else if (!string.IsNullOrEmpty(defaultColor))
                _selectedColor = defaultColor;

            string provLabel = _provider == Providers.Grok
                ? "Cursor / Grok"
                : (_provider == Providers.Antigravity ? "Antigravity" : (_provider == Providers.Claude ? "Claude" : "Codex"));
            string title = reauthAccount != null
                ? ("Re-authenticate " + reauthAccount.label)
                : ("Add " + provLabel + " Account · Quota Desk");

            _hostWindow = owner;
            _window = DialogHelpers.CreateStyledDialog(owner, title, 640, 535, palette);
            _window.Loaded += delegate
            {
                if (_labelBox != null) _labelBox.Focus();
            };
            _window.Closed += OnWindowClosed;
            _service.LoginEvent += OnLoginEvent;

            BuildLayout();
            RenderTabContent();
        }

        public void ShowDialog()
        {
            _window.ShowDialog();
        }

        public UIElement DetachForEmbedding(Action onClosed)
        {
            _embeddedClose = delegate
            {
                if (!_closed) OnWindowClosed(this, EventArgs.Empty);
                if (onClosed != null) onClosed();
            };
            var content = _window.Content as UIElement;
            _window.Content = null;
            _embedHost = new Border { Background = _palette.BgSurface };
            _embedHost.Child = content;
            return _embedHost;
        }

        public void CloseFromHost()
        {
            ClosePage();
        }

        private void ClosePage()
        {
            if (_embeddedClose != null)
            {
                var cb = _embeddedClose;
                _embeddedClose = null;
                cb();
                return;
            }
            if (_closed) return;
            _window.Close();
        }

        private Window OwnerWindow
        {
            get { return _hostWindow != null ? _hostWindow : _window; }
        }

        private void OnWindowClosed(object sender, EventArgs e)
        {
            _closed = true;
            _service.LoginEvent -= OnLoginEvent;
            if (_activeSession != null)
            {
                string sid = _activeSession.sessionId;
                _activeSession = null;
                var ignored = _service.CancelLoginAsync(sid);
                GC.KeepAlive(ignored);
            }
        }

        private void OnLoginEvent(LoginSessionEvent ev)
        {
            var op = _window.Dispatcher.BeginInvoke(new Action(delegate
            {
                if (_closed || _activeSession == null || ev.sessionId != _activeSession.sessionId) return;
                if (ev.status == "completed")
                {
                    _activeSession = null;
                    string name = (ev.account != null && !string.IsNullOrEmpty(ev.account.label))
                        ? ev.account.label
                        : "account";
                    _onNotify(ev.wasUpdated ? ("Updated credentials for " + name + ".") : ("Connected " + name + "!"), false);
                    ClosePage();
                }
                else if (ev.status == "failed")
                {
                    _activeSession = null;
                    _busy = false;
                    ShowError(!string.IsNullOrEmpty(ev.error) ? ev.error : "Sign-in failed. Please try again.");
                    RenderTabContent();
                }
                else if (ev.status == "cancelled")
                {
                    _activeSession = null;
                    _busy = false;
                    RenderTabContent();
                }
            }));
            GC.KeepAlive(op);
        }

        private void ShowError(string message)
        {
            if (string.IsNullOrEmpty(message))
            {
                _errorBox.Visibility = Visibility.Collapsed;
            }
            else
            {
                _errorText.Text = message;
                _errorBox.Visibility = Visibility.Visible;
            }
            if (_window.IsLoaded) DialogHelpers.RefitToContent(_window);
        }

        private void BuildLayout()
        {
            var root = new Grid { Background = _palette.BgSurface };
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };

            var stack = new StackPanel { Margin = new Thickness(20, 18, 20, 16) };
            _tabHost = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
            stack.Children.Add(_tabHost);

            _errorText = UiControls.MakeText("", 12.5, _palette.Danger);
            _errorText.TextWrapping = TextWrapping.Wrap;
            _errorBox = new Border
            {
                Background = _palette.DangerSoft,
                BorderBrush = _palette.Danger,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 12),
                Visibility = Visibility.Collapsed,
                Child = _errorText
            };
            stack.Children.Add(_errorBox);

            _contentHost = new StackPanel();
            stack.Children.Add(_contentHost);

            scroll.Content = stack;
            Grid.SetRow(scroll, 0);
            root.Children.Add(scroll);

            var footerBorder = new Border
            {
                BorderBrush = _palette.BorderSubtle,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(20, 12, 20, 12)
            };
            var footerRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            _cancelLoginBtn = UiControls.MakeButton("Cancel Sign-In", _palette, ButtonVariant.Danger, async delegate
            {
                if (_activeSession == null) return;
                string sid = _activeSession.sessionId;
                _activeSession = null;
                await _service.CancelLoginAsync(sid);
                if (!_closed) RenderTabContent();
            });
            _cancelLoginBtn.Margin = new Thickness(0, 0, 8, 0);
            _cancelLoginBtn.Visibility = Visibility.Collapsed;
            footerRow.Children.Add(_cancelLoginBtn);

            footerRow.Children.Add(UiControls.MakeButton("Close", _palette, ButtonVariant.Default, delegate { ClosePage(); }));
            footerBorder.Child = footerRow;
            Grid.SetRow(footerBorder, 1);
            root.Children.Add(footerBorder);

            _window.Content = root;
        }

        private void RebuildTabs()
        {
            _tabHost.Children.Clear();
            bool isGrok = _provider == Providers.Grok;
            bool isAg = _provider == Providers.Antigravity;
            string[] keys;
            string[] labels;

            if (_provider == Providers.Claude)
            {
                keys = _reauthAccount != null
                    ? new[] { "oauth" }
                    : new[] { "oauth", "import_active", "import_file" };
                labels = _reauthAccount != null
                    ? new[] { "Sign in" }
                    : new[] { "Sign in", "This PC", "From file" };
            }
            else if (isAg)
            {
                keys = new[] { "ag_live", "ag_manual" };
                labels = new[] { "Live sync", "Paste / Manual" };
            }
            else if (isGrok)
            {
                keys = _reauthAccount != null
                    ? new[] { "device", "oauth" }
                    : new[] { "device", "oauth", "import_active", "import_file" };
                labels = _reauthAccount != null
                    ? new[] { "One-time code", "Sign-in link" }
                    : new[] { "One-time code", "Sign-in link", "This PC", "From file" };
            }
            else
            {
                keys = _reauthAccount != null
                    ? new[] { "oauth", "device" }
                    : new[] { "oauth", "device", "import_active", "import_file" };
                labels = _reauthAccount != null
                    ? new[] { "Sign-in link", "One-time code" }
                    : new[] { "Sign-in link", "One-time code", "This PC", "From file" };
            }

            if (keys.Length <= 1)
            {
                _tabHost.Visibility = Visibility.Collapsed;
                _tabHost.Margin = new Thickness(0);
                return;
            }
            _tabHost.Visibility = Visibility.Visible;
            _tabHost.Margin = new Thickness(0, 0, 0, 14);

            int activeIdx = Math.Max(0, Array.IndexOf(keys, _tab));
            var seg = UiControls.MakeSegmentedSwitch(labels, activeIdx, _palette, delegate (int idx)
            {
                if (_activeSession != null || _busy) return;
                _tab = keys[idx];
                ShowError(null);
                RenderTabContent();
            }, false, true);
            _tabHost.Children.Add(seg);
        }

        private void RenderTabContent()
        {
            RebuildTabs();
            _contentHost.Children.Clear();
            _cancelLoginBtn.Visibility = _activeSession != null ? Visibility.Visible : Visibility.Collapsed;

            bool isGrok = _provider == Providers.Grok;
            bool isAg = _provider == Providers.Antigravity;
            bool isClaude = _provider == Providers.Claude;
            string cliDisplay = isGrok ? "Grok / Cursor (X Subscription)" : (isClaude ? "Claude Code" : "Codex ChatGPT");

            if (((isAg && _tab == "ag_live") || _tab == "oauth" || _tab == "device") && _activeSession == null)
            {
                string prevLabel = _labelBox != null ? _labelBox.Text : (_reauthAccount != null ? _reauthAccount.label : "");
                string prevNote = _noteBox != null ? _noteBox.Text : (_reauthAccount != null ? _reauthAccount.note : "");
                string prevEmail = _agEmailBox != null ? _agEmailBox.Text : "";
                bool prevCreateNew = _agCreateNewCheck != null
                    ? (_agCreateNewCheck.IsChecked == true)
                    : _hasExistingAntigravity;

                var formStack = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
                formStack.Children.Add(UiControls.MakeText("Nickname (optional)", 12, _palette.TextSecondary, FontWeights.Medium));
                _labelBox = UiControls.MakeTextBox(prevLabel, _palette);
                _labelBox.Margin = new Thickness(0, 5, 0, 12);
                formStack.Children.Add(_labelBox);

                if (isAg && _tab == "ag_live")
                {
                    formStack.Children.Add(UiControls.MakeText("Google Email (optional, helps tell multiple accounts apart)", 12, _palette.TextSecondary, FontWeights.Medium));
                    _agEmailBox = UiControls.MakeTextBox(prevEmail, _palette);
                    _agEmailBox.Margin = new Thickness(0, 5, 0, 12);
                    formStack.Children.Add(_agEmailBox);
                }

                formStack.Children.Add(UiControls.MakeText("Color Badge", 12, _palette.TextSecondary, FontWeights.Medium));
                _colorSwatchHost = new WrapPanel { Margin = new Thickness(0, 7, 0, 12) };
                RebuildColorSwatches();
                formStack.Children.Add(_colorSwatchHost);

                formStack.Children.Add(UiControls.MakeText("Note (optional)", 12, _palette.TextSecondary, FontWeights.Medium));
                _noteBox = UiControls.MakeTextBox(prevNote, _palette);
                _noteBox.Margin = new Thickness(0, 5, 0, isAg ? 10 : 0);
                formStack.Children.Add(_noteBox);

                if (isAg && _tab == "ag_live")
                {
                    _agCreateNewCheck = new CheckBox
                    {
                        IsChecked = prevCreateNew,
                        Foreground = _palette.TextSecondary,
                        FontSize = 12,
                        Content = UiControls.MakeText("Save as a new account (keep existing saved Antigravity accounts)", 12, _palette.TextSecondary)
                    };
                    formStack.Children.Add(_agCreateNewCheck);
                }
                _contentHost.Children.Add(formStack);
            }

            var box = new Border
            {
                Background = _palette.BgSubtle,
                BorderBrush = _palette.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(16)
            };
            var inner = new StackPanel();

            if (_tab == "oauth")
            {
                if (_activeSession != null)
                {
                    inner.Children.Add(UiControls.MakeText("Waiting for sign-in to complete…", 13.5, _palette.TextPrimary, FontWeights.SemiBold));
                    if (!string.IsNullOrEmpty(_activeSession.authUrl))
                    {
                        var tip = UiControls.MakeText(
                            "Open this link in the browser where that account is signed in.",
                            12.5, _palette.TextSecondary);
                        tip.TextWrapping = TextWrapping.Wrap;
                        tip.Margin = new Thickness(0, 8, 0, 10);
                        inner.Children.Add(tip);

                        var urlBox = UiControls.MakeTextBox(_activeSession.authUrl, _palette, true, true);
                        urlBox.Margin = new Thickness(0, 0, 0, 12);
                        inner.Children.Add(urlBox);

                        var row = new WrapPanel { Orientation = Orientation.Horizontal };
                        Button copyBtn = null;
                        copyBtn = UiControls.MakeButton("Copy Sign-In Link", _palette, ButtonVariant.Primary, delegate
                        {
                            if (DialogHelpers.TryCopyToClipboard(_activeSession.authUrl))
                                copyBtn.Content = "Copied!";
                            else
                                ShowError("Windows clipboard is busy. Please copy the link manually.");
                        });
                        copyBtn.Margin = new Thickness(0, 0, 8, 0);
                        row.Children.Add(copyBtn);
                        row.Children.Add(UiControls.MakeButton("Open in Default Browser", _palette, ButtonVariant.Default, delegate
                        {
                            DialogHelpers.OpenExternalUrl(_activeSession.authUrl);
                        }));
                        inner.Children.Add(row);
                    }
                    else
                    {
                        var tip = UiControls.MakeText(
                            "Complete the sign-in window that opened in your browser. Quota Desk will save this account automatically once done.",
                            12.5, _palette.TextSecondary);
                        tip.TextWrapping = TextWrapping.Wrap;
                        tip.Margin = new Thickness(0, 8, 0, 0);
                        inner.Children.Add(tip);
                    }
                }
                else if (isClaude)
                {
                    var desc = UiControls.MakeText(
                        "Starts an isolated Claude Code browser sign-in for one Anthropic account without overwriting your active ~/.claude login.",
                        12.5, _palette.TextSecondary);
                    desc.TextWrapping = TextWrapping.Wrap;
                    desc.Margin = new Thickness(0, 0, 0, 12);
                    inner.Children.Add(desc);

                    var startBtn = UiControls.MakeButton(
                        _busy ? "Launching sign-in…" : "Sign in with Claude",
                        _palette, ButtonVariant.Primary, async delegate { await StartAuthFlowAsync("claudeOAuth"); });
                    startBtn.IsEnabled = !_busy;
                    startBtn.HorizontalAlignment = HorizontalAlignment.Left;
                    inner.Children.Add(startBtn);
                }
                else
                {
                    var desc = UiControls.MakeText(
                        "Creates a sign-in link for one account. Open it in the browser that is already logged in.",
                        12.5, _palette.TextSecondary);
                    desc.TextWrapping = TextWrapping.Wrap;
                    desc.Margin = new Thickness(0, 0, 0, 12);
                    inner.Children.Add(desc);

                    string mode = isGrok ? "grokOAuth" : "chatgpt";
                    var startBtn = UiControls.MakeButton(
                        _busy ? "Getting link…" : "Get sign-in link",
                        _palette, ButtonVariant.Primary, async delegate { await StartAuthFlowAsync(mode); });
                    startBtn.IsEnabled = !_busy;
                    startBtn.HorizontalAlignment = HorizontalAlignment.Left;
                    inner.Children.Add(startBtn);
                }
            }
            else if (_tab == "device")
            {
                if (_activeSession != null && !string.IsNullOrEmpty(_activeSession.userCode))
                {
                    inner.Children.Add(UiControls.MakeText("Enter this code in the browser", 13.5, _palette.TextPrimary, FontWeights.SemiBold));
                    var codeBorder = new Border
                    {
                        Background = _palette.BgInput,
                        BorderBrush = _palette.BorderStrong,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(8),
                        Padding = new Thickness(14),
                        Margin = new Thickness(0, 10, 0, 12)
                    };
                    var codeText = UiControls.MakeText(_activeSession.userCode, 24, _palette.TextPrimary, FontWeights.Bold, true);
                    codeText.HorizontalAlignment = HorizontalAlignment.Center;
                    codeBorder.Child = codeText;
                    inner.Children.Add(codeBorder);

                    var row = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
                    Button copyCodeBtn = null;
                    copyCodeBtn = UiControls.MakeButton("Copy Code", _palette, ButtonVariant.Primary, delegate
                    {
                        if (DialogHelpers.TryCopyToClipboard(_activeSession.userCode))
                            copyCodeBtn.Content = "Copied!";
                        else
                            ShowError("Windows clipboard is busy. Please copy the code manually.");
                    });
                    copyCodeBtn.Margin = new Thickness(0, 0, 8, 0);
                    row.Children.Add(copyCodeBtn);

                    if (!string.IsNullOrEmpty(_activeSession.verificationUrl))
                    {
                        Button copyUrlBtn = null;
                        copyUrlBtn = UiControls.MakeButton("Copy URL", _palette, ButtonVariant.Default, delegate
                        {
                            if (DialogHelpers.TryCopyToClipboard(_activeSession.verificationUrl))
                                copyUrlBtn.Content = "Copied!";
                            else
                                ShowError("Windows clipboard is busy. Please try again.");
                        });
                        copyUrlBtn.Margin = new Thickness(0, 0, 8, 0);
                        row.Children.Add(copyUrlBtn);

                        row.Children.Add(UiControls.MakeButton("Open URL", _palette, ButtonVariant.Default, delegate
                        {
                            DialogHelpers.OpenExternalUrl(_activeSession.verificationUrl);
                        }));
                    }
                    inner.Children.Add(row);
                }
                else
                {
                    string descText = isGrok
                        ? "Gets a one-time code. Open the link in the browser where this account is signed in."
                        : "Gets a one-time code. Approve it in the browser for this account.";
                    var desc = UiControls.MakeText(descText, 12.5, _palette.TextSecondary);
                    desc.TextWrapping = TextWrapping.Wrap;
                    desc.Margin = new Thickness(0, 0, 0, 12);
                    inner.Children.Add(desc);

                    string mode = isGrok ? "grokDeviceCode" : "chatgptDeviceCode";
                    var startBtn = UiControls.MakeButton(
                        _busy ? "Getting code…" : "Get a code",
                        _palette, ButtonVariant.Primary, async delegate { await StartAuthFlowAsync(mode); });
                    startBtn.IsEnabled = !_busy;
                    startBtn.HorizontalAlignment = HorizontalAlignment.Left;
                    inner.Children.Add(startBtn);
                }
            }
            else if (_tab == "import_active")
            {
                if (isClaude)
                {
                    if (_activeClaude != null && _activeClaude.exists)
                    {
                        inner.Children.Add(UiControls.MakeText("Claude login found on this PC", 13.5, _palette.TextPrimary, FontWeights.SemiBold));
                        string emailShown = _hideEmails ? Scoring.MaskEmail(_activeClaude.email) : (_activeClaude.email ?? "Signed-in Claude account");
                        var info = UiControls.MakeText(
                            string.Format("Account: {0}  ·  Plan: {1}", emailShown, Scoring.FormatPlanLabel(_activeClaude.planType, Providers.Claude)),
                            12.5, _palette.TextSecondary);
                        info.Margin = new Thickness(0, 6, 0, 12);
                        inner.Children.Add(info);

                        var btn = UiControls.MakeButton(_busy ? "Adding…" : "Use this login", _palette, ButtonVariant.Primary, async delegate
                        {
                            _busy = true;
                            ShowError(null);
                            RenderTabContent();
                            try
                            {
                                var res = await _service.ImportActiveClaudeAsync();
                                _onNotify(res.wasUpdated
                                    ? ("Refreshed " + res.account.label + " from ~/.claude.")
                                    : ("Imported " + res.account.label + " from ~/.claude!"), false);
                                if (!_closed) ClosePage();
                            }
                            catch (Exception ex)
                            {
                                _busy = false;
                                if (_closed) { _onNotify(ex.Message, true); return; }
                                ShowError(ex.Message);
                                RenderTabContent();
                            }
                        });
                        btn.IsEnabled = !_busy;
                        btn.HorizontalAlignment = HorizontalAlignment.Left;
                        inner.Children.Add(btn);
                    }
                    else
                    {
                        var empty = UiControls.MakeText("No Claude login was found at ~/.claude/.credentials.json. Use Sign in or From file.", 12.5, _palette.TextSecondary);
                        empty.TextWrapping = TextWrapping.Wrap;
                        inner.Children.Add(empty);
                    }
                }
                else if (isGrok)
                {
                    if (_activeGrok != null && _activeGrok.exists)
                    {
                        inner.Children.Add(UiControls.MakeText("Grok login found on this PC", 13.5, _palette.TextPrimary, FontWeights.SemiBold));
                        string emailShown = _hideEmails ? Scoring.MaskEmail(_activeGrok.email) : (_activeGrok.email ?? "Signed-in X Subscription");
                        var info = UiControls.MakeText(
                            string.Format("Account: {0}  ·  Plan: {1}", emailShown, Scoring.FormatPlanLabel(_activeGrok.planType, Providers.Grok)),
                            12.5, _palette.TextSecondary);
                        info.Margin = new Thickness(0, 6, 0, 12);
                        inner.Children.Add(info);

                        var btn = UiControls.MakeButton(_busy ? "Adding…" : "Use this login", _palette, ButtonVariant.Primary, async delegate
                        {
                            _busy = true;
                            ShowError(null);
                            RenderTabContent();
                            try
                            {
                                var res = await _service.ImportActiveGrokAsync();
                                _onNotify(res.wasUpdated
                                    ? ("Refreshed " + res.account.label + " from ~/.grok.")
                                    : ("Imported " + res.account.label + " from ~/.grok!"), false);
                                if (!_closed) ClosePage();
                            }
                            catch (Exception ex)
                            {
                                _busy = false;
                                if (_closed) { _onNotify(ex.Message, true); return; }
                                ShowError(ex.Message);
                                RenderTabContent();
                            }
                        });
                        btn.IsEnabled = !_busy;
                        btn.HorizontalAlignment = HorizontalAlignment.Left;
                        inner.Children.Add(btn);
                    }
                    else
                    {
                        var empty = UiControls.MakeText("No Grok login was found on this PC. Use One-time code or Sign-in link.", 12.5, _palette.TextSecondary);
                        empty.TextWrapping = TextWrapping.Wrap;
                        inner.Children.Add(empty);
                    }
                }
                else
                {
                    if (_activeCodex != null && _activeCodex.exists)
                    {
                        inner.Children.Add(UiControls.MakeText("Codex login found on this PC", 13.5, _palette.TextPrimary, FontWeights.SemiBold));
                        string emailShown = _hideEmails ? Scoring.MaskEmail(_activeCodex.email) : (_activeCodex.email ?? "Unknown");
                        var info = UiControls.MakeText(
                            string.Format("Account: {0}  ·  Plan: {1}", emailShown, Scoring.FormatPlanLabel(_activeCodex.planType, Providers.Codex)),
                            12.5, _palette.TextSecondary);
                        info.Margin = new Thickness(0, 6, 0, 12);
                        inner.Children.Add(info);

                        var btn = UiControls.MakeButton(_busy ? "Adding…" : "Use this login", _palette, ButtonVariant.Primary, async delegate
                        {
                            _busy = true;
                            ShowError(null);
                            RenderTabContent();
                            try
                            {
                                var res = await _service.ImportActiveCodexAsync();
                                _onNotify(res.wasUpdated
                                    ? ("Refreshed " + res.account.label + " from ~/.codex.")
                                    : ("Imported " + res.account.label + " from ~/.codex!"), false);
                                if (!_closed) ClosePage();
                            }
                            catch (Exception ex)
                            {
                                _busy = false;
                                if (_closed) { _onNotify(ex.Message, true); return; }
                                ShowError(ex.Message);
                                RenderTabContent();
                            }
                        });
                        btn.IsEnabled = !_busy;
                        btn.HorizontalAlignment = HorizontalAlignment.Left;
                        inner.Children.Add(btn);
                    }
                    else
                    {
                        var empty = UiControls.MakeText("No Codex login was found on this PC. Use Sign-in link or One-time code.", 12.5, _palette.TextSecondary);
                        empty.TextWrapping = TextWrapping.Wrap;
                        inner.Children.Add(empty);
                    }
                }
            }
            else if (_tab == "import_file")
            {
                string kindName = isGrok ? "Grok" : (isClaude ? "Claude" : "Codex");
                string filePrompt = isClaude ? "Choose this account's .credentials.json file." : "Choose this account's auth.json file.";
                var desc = UiControls.MakeText(
                    filePrompt,
                    12.5, _palette.TextSecondary);
                desc.TextWrapping = TextWrapping.Wrap;
                desc.Margin = new Thickness(0, 0, 0, 12);
                inner.Children.Add(desc);

                var btn = UiControls.MakeButton(_busy ? "Adding…" : "Choose file…", _palette, ButtonVariant.Primary, async delegate
                {
                    var dlg = new OpenFileDialog
                    {
                        Title = "Import " + kindName + (isClaude ? " .credentials.json" : " auth.json"),
                        Filter = kindName + " JSON (*.json)|*.json|All Files (*.*)|*.*"
                    };
                    if (dlg.ShowDialog(OwnerWindow) != true) return;
                    _busy = true;
                    ShowError(null);
                    RenderTabContent();
                    try
                    {
                        var res = isGrok
                            ? await _service.ImportGrokAuthFileAsync(dlg.FileName)
                            : (isClaude
                                ? await _service.ImportClaudeCredentialsFileAsync(dlg.FileName)
                                : await _service.ImportAuthFileAsync(dlg.FileName));
                        _onNotify(res.wasUpdated
                            ? ("Updated " + res.account.label + " from credentials.")
                            : ("Imported " + res.account.label + "!"), false);
                        if (!_closed) ClosePage();
                    }
                    catch (Exception ex)
                    {
                        _busy = false;
                        if (_closed) { _onNotify(ex.Message, true); return; }
                        ShowError(ex.Message);
                        RenderTabContent();
                    }
                });
                btn.IsEnabled = !_busy;
                btn.HorizontalAlignment = HorizontalAlignment.Left;
                inner.Children.Add(btn);
            }
            else if (_tab == "ag_manual")
            {
                var desc = UiControls.MakeText(
                    "Paste Antigravity /usage output or type Gemini & Partner model percentages manually to add an extra account alongside your others.",
                    12.5, _palette.TextSecondary);
                desc.TextWrapping = TextWrapping.Wrap;
                desc.Margin = new Thickness(0, 0, 0, 12);
                inner.Children.Add(desc);

                var openManBtn = UiControls.MakeButton("Open Paste /usage & Manual Editor", _palette, ButtonVariant.Primary, delegate
                {
                    var openCb = _onOpenAgManual;
                    ClosePage();
                    if (openCb != null) openCb();
                });
                openManBtn.HorizontalAlignment = HorizontalAlignment.Left;
                inner.Children.Add(openManBtn);
            }
            else if (_tab == "ag_live")
            {
                bool agFound = _antigravityBinary != null && _antigravityBinary.found;
                if (agFound)
                {
                    var desc = UiControls.MakeText(
                        "Reads quota from the Google account currently signed into Antigravity. To track multiple Antigravity accounts, switch Google accounts in Antigravity and sync each one here with its own nickname.",
                        12.5, _palette.TextSecondary);
                    desc.TextWrapping = TextWrapping.Wrap;
                    desc.Margin = new Thickness(0, 0, 0, 12);
                    inner.Children.Add(desc);

                    var btnRow = new WrapPanel { Orientation = Orientation.Horizontal };
                    var syncBtn = UiControls.MakeButton(
                        _busy ? "Syncing Live Quota…" : "Sync Live Antigravity",
                        _palette, ButtonVariant.Primary, async delegate
                        {
                            _busy = true;
                            ShowError(null);
                            string lbl = _labelBox != null ? _labelBox.Text : null;
                            string email = _agEmailBox != null ? _agEmailBox.Text : null;
                            string note = _noteBox != null ? _noteBox.Text : null;
                            bool createNew = _agCreateNewCheck != null && _agCreateNewCheck.IsChecked == true;
                            RenderTabContent();
                            try
                            {
                                var res = await _service.SyncActiveAntigravityAsync(lbl, _selectedColor, note, email, createNew);
                                _onNotify(res.wasUpdated
                                    ? ("Synced live Antigravity quota for " + res.account.label + ".")
                                    : ("Added " + res.account.label + " via Antigravity CLI!"), false);
                                if (!_closed) ClosePage();
                            }
                            catch (Exception ex)
                            {
                                _busy = false;
                                if (_closed) { _onNotify(ex.Message, true); return; }
                                ShowError(ex.Message);
                                RenderTabContent();
                            }
                        });
                    syncBtn.IsEnabled = !_busy;
                    syncBtn.Margin = new Thickness(0, 0, 8, 6);
                    btnRow.Children.Add(syncBtn);

                    var openBtn = UiControls.MakeButton("Open Antigravity", _palette, ButtonVariant.Default, delegate
                    {
                        try { AntigravityBridge.LaunchAntigravity(_customAntigravityPath); }
                        catch (Exception ex) { ShowError(ex.Message); }
                    });
                    openBtn.IsEnabled = !_busy;
                    openBtn.Margin = new Thickness(0, 0, 0, 6);
                    btnRow.Children.Add(openBtn);
                    inner.Children.Add(btnRow);
                }
                else
                {
                    var desc = UiControls.MakeText(
                        "Antigravity CLI (agy.exe) was not detected on this PC. Click Install below to run Google's official Windows installer (no Node.js needed), or use Paste /usage or Manual Entry above.",
                        12.5, _palette.TextSecondary);
                    desc.TextWrapping = TextWrapping.Wrap;
                    desc.Margin = new Thickness(0, 0, 0, 10);
                    inner.Children.Add(desc);

                    string installCmd = CliInstaller.GetSpec("antigravity").PowerShellCommand;
                    var cmdBox = UiControls.MakeTextBox(installCmd, _palette, true, true);
                    cmdBox.Margin = new Thickness(0, 0, 0, 12);
                    inner.Children.Add(cmdBox);

                    var btnRow = new WrapPanel { Orientation = Orientation.Horizontal };
                    var instBtn = UiControls.MakeButton(
                        _busy ? "Installing Antigravity CLI…" : "Install Antigravity CLI",
                        _palette, ButtonVariant.Primary, async delegate
                        {
                            _busy = true;
                            ShowError(null);
                            RenderTabContent();
                            var res = await CliInstaller.InstallAsync("antigravity");
                            _busy = false;
                            if (res.Success)
                            {
                                _antigravityBinary = res.BinaryInfo;
                                _service.NotifyEnvironmentChanged();
                                _onNotify("Installed Antigravity CLI (" + (res.BinaryInfo.version ?? "agy") + ")!", false);
                            }
                            else
                            {
                                if (_closed) { _onNotify(res.Error ?? "Antigravity CLI install failed.", true); return; }
                                ShowError(res.Error ?? "Antigravity CLI install failed.");
                            }
                            if (!_closed) RenderTabContent();
                        });
                    instBtn.IsEnabled = !_busy;
                    instBtn.Margin = new Thickness(0, 0, 8, 6);
                    btnRow.Children.Add(instBtn);

                    Button copyCmdBtn = null;
                    copyCmdBtn = UiControls.MakeButton("Copy Command", _palette, ButtonVariant.Default, delegate
                    {
                        if (DialogHelpers.TryCopyToClipboard(installCmd))
                            copyCmdBtn.Content = "Copied!";
                        else
                            ShowError("Windows clipboard is busy. Please copy the command manually.");
                    });
                    copyCmdBtn.IsEnabled = !_busy;
                    copyCmdBtn.Margin = new Thickness(0, 0, 0, 6);
                    btnRow.Children.Add(copyCmdBtn);
                    inner.Children.Add(btnRow);
                }
            }
            box.Child = inner;
            _contentHost.Children.Add(box);
            if (_window.IsLoaded) DialogHelpers.RefitToContent(_window);
        }

        private void RebuildColorSwatches()
        {
            if (_colorSwatchHost == null) return;
            _colorSwatchHost.Children.Clear();
            _colorSwatchHost.Children.Add(UiControls.MakeColorSwatches(_selectedColor, _palette, delegate (string c)
            {
                _selectedColor = c;
                RebuildColorSwatches();
            }));
        }

        private async System.Threading.Tasks.Task StartAuthFlowAsync(string mode)
        {
            _busy = true;
            ShowError(null);
            string lbl = _labelBox != null ? _labelBox.Text : null;
            string note = _noteBox != null ? _noteBox.Text : "";
            RenderTabContent();
            try
            {
                var session = await _service.StartLoginAsync(
                    mode,
                    lbl,
                    _selectedColor,
                    note,
                    _reauthAccount != null ? _reauthAccount.id : null);
                if (_closed)
                {
                    var ignored = _service.CancelLoginAsync(session.sessionId);
                    GC.KeepAlive(ignored);
                    return;
                }
                _activeSession = session;
                _busy = false;
                RenderTabContent();
            }
            catch (Exception ex)
            {
                _busy = false;
                if (_closed) return;
                ShowError(ex.Message);
                RenderTabContent();
            }
        }
    }

    public sealed class AntigravityEditorDialog
    {
        private static readonly string[] PlanKeys = new[] { "ai_pro", "ai_ultra", "ai_pro_trial", "ai_plus", "free", "enterprise" };
        private static readonly string[] PlanLabels = new[] { "AI Pro", "AI Ultra", "Pro Trial", "AI Plus", "Free", "Enterprise" };

        private readonly Window _window;
        private readonly AccountService _service;
        private readonly ThemePalette _palette;
        private readonly AccountRecord _existing;
        private readonly string _customAntigravityPath;
        private readonly string _prefillLabel;
        private readonly string _prefillNote;
        private readonly Action<string, bool> _onNotify;

        private string _selectedColor = "blue";
        private string _selectedPlan = "ai_pro";
        private TextBox _pasteBox;
        private TextBlock _parseStatus;
        private TextBox _labelBox;
        private TextBox _emailBox;
        private TextBox _creditsBox;
        private TextBox _gShortPctBox;
        private TextBox _gShortResetBox;
        private TextBox _gWeekPctBox;
        private TextBox _gWeekResetBox;
        private TextBox _pShortPctBox;
        private TextBox _pShortResetBox;
        private TextBox _pWeekPctBox;
        private TextBox _pWeekResetBox;
        private StackPanel _planHost;
        private StackPanel _swatchHost;
        private Border _formError;
        private TextBlock _formErrorText;

        public AntigravityEditorDialog(
            Window owner,
            AccountService service,
            ThemePalette palette,
            AccountRecord existing,
            string customAntigravityPath,
            string defaultColor,
            Action<string, bool> onNotify,
            string prefillLabel = null,
            string prefillNote = null)
        {
            _service = service;
            _palette = palette;
            _existing = existing;
            _customAntigravityPath = customAntigravityPath;
            _prefillLabel = prefillLabel;
            _prefillNote = prefillNote;
            _onNotify = onNotify;

            if (existing != null)
            {
                if (!string.IsNullOrEmpty(existing.color)) _selectedColor = existing.color;
                if (!string.IsNullOrEmpty(existing.planType) && Array.IndexOf(PlanKeys, existing.planType) >= 0)
                    _selectedPlan = existing.planType;
            }
            else if (!string.IsNullOrEmpty(defaultColor))
            {
                _selectedColor = defaultColor;
            }

            string title = existing != null
                ? ("Update Antigravity Quota · " + existing.label)
                : "Add Antigravity Account · Quota Desk";

            _window = DialogHelpers.CreateStyledDialog(owner, title, 680, 660, palette);
            BuildLayout();
        }

        public void ShowDialog()
        {
            _window.ShowDialog();
        }

        private void ClosePage()
        {
            _window.Close();
        }

        private void BuildLayout()
        {
            long nowSec = JsonUtil.UnixNowSec();
            var rl = (_existing != null && _existing.snapshot != null) ? _existing.snapshot.rateLimits : null;
            RateLimitSnapshot partnerRl = null;
            if (_existing != null && _existing.snapshot != null && _existing.snapshot.rateLimitsByLimitId != null)
                _existing.snapshot.rateLimitsByLimitId.TryGetValue("partner", out partnerRl);
            var agInfo = (_existing != null && _existing.snapshot != null) ? _existing.snapshot.antigravityUsage : null;

            var root = new Grid { Background = _palette.BgSurface };
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            var stack = new StackPanel { Margin = new Thickness(20, 16, 20, 16) };

            var pasteCard = new Border
            {
                Background = _palette.BgSubtle,
                BorderBrush = _palette.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12),
                Margin = new Thickness(0, 0, 0, 14)
            };
            var pasteStack = new StackPanel();
            var pasteHdr = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var parseBtn = UiControls.MakeButton("Parse & Fill", _palette, ButtonVariant.Default, delegate { HandleParsePaste(); }, true);
            DockPanel.SetDock(parseBtn, Dock.Right);
            pasteHdr.Children.Add(parseBtn);
            var pasteTitle = UiControls.MakeText("Quick paste", 12.5, _palette.TextPrimary, FontWeights.SemiBold, false, true);
            pasteTitle.VerticalAlignment = VerticalAlignment.Center;
            pasteHdr.Children.Add(pasteTitle);
            pasteStack.Children.Add(pasteHdr);

            _pasteBox = UiControls.MakeTextBox("", _palette, false, true);
            _pasteBox.AcceptsReturn = true;
            _pasteBox.Height = 66;
            _pasteBox.VerticalContentAlignment = VerticalAlignment.Top;
            _pasteBox.TextWrapping = TextWrapping.Wrap;
            _pasteBox.ToolTip = "Example:\nGemini 5-hour: 84% remaining (resets in 3h 20m)\nGemini weekly: 92% left (resets in 5d 4h)\nClaude/GPT 5h: 100% left\nAI Credits: 42";
            pasteStack.Children.Add(_pasteBox);

            _parseStatus = UiControls.MakeText("Paste quota lines from Antigravity or agy /usage, then click Parse & Fill, or edit fields directly below.", 11.5, _palette.TextSecondary);
            _parseStatus.Margin = new Thickness(0, 6, 0, 0);
            _parseStatus.TextWrapping = TextWrapping.Wrap;
            pasteStack.Children.Add(_parseStatus);
            pasteCard.Child = pasteStack;
            stack.Children.Add(pasteCard);

            stack.Children.Add(UiControls.MakeText("ACCOUNT & PLAN", 11, _palette.TextMuted, FontWeights.SemiBold));
            var idGrid = new Grid { Margin = new Thickness(0, 8, 0, 10) };
            idGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            idGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            idGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            idGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            idGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });

            string initLabel = _existing != null
                ? _existing.label
                : (!string.IsNullOrWhiteSpace(_prefillLabel) ? _prefillLabel.Trim() : "Antigravity");
            _labelBox = AddLabeledField(idGrid, 0, "Nickname", initLabel);
            _emailBox = AddLabeledField(idGrid, 2, "Google Email (optional)", _existing != null ? (_existing.email ?? "") : "");
            string initCreds = (agInfo != null && agInfo.aiCreditsRemaining.HasValue)
                ? agInfo.aiCreditsRemaining.Value.ToString("0.##", CultureInfo.InvariantCulture)
                : "";
            _creditsBox = AddLabeledField(idGrid, 4, "AI Credits", initCreds);
            stack.Children.Add(idGrid);

            var planColorGrid = new Grid { Margin = new Thickness(0, 0, 0, 14) };
            planColorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            planColorGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            planColorGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
            planColorGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            _planHost = new StackPanel();
            RebuildPlanSelector();
            Grid.SetRow(_planHost, 0);
            planColorGrid.Children.Add(_planHost);

            var swRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var swLbl = UiControls.MakeText("Color Badge", 12, _palette.TextSecondary, FontWeights.Medium);
            swLbl.Margin = new Thickness(0, 0, 12, 0);
            swRow.Children.Add(swLbl);
            _swatchHost = new StackPanel();
            RebuildSwatches();
            swRow.Children.Add(_swatchHost);
            Grid.SetRow(swRow, 2);
            planColorGrid.Children.Add(swRow);
            stack.Children.Add(planColorGrid);

            stack.Children.Add(UiControls.MakeText("GEMINI MODELS QUOTA (% REMAINING & RESET IN)", 11, _palette.TextMuted, FontWeights.SemiBold));
            var gGrid = MakeQuotaInputGrid();
            int? gShortRem = Scoring.GetRemainingPercent(rl != null ? rl.primary : null);
            int? gWeekRem = Scoring.GetRemainingPercent(rl != null ? rl.secondary : null);
            _gShortPctBox = AddLabeledField(gGrid, 0, "5-Hour % Left", gShortRem.HasValue ? gShortRem.Value.ToString(CultureInfo.InvariantCulture) : "100");
            _gShortResetBox = AddLabeledField(gGrid, 2, "5h Resets In (e.g. 3h 40m)", rl != null && rl.primary != null ? AntigravityBridge.FormatResetOffsetShort(rl.primary.resetsAt, nowSec) : "");
            _gWeekPctBox = AddLabeledField(gGrid, 4, "Weekly % Left", gWeekRem.HasValue ? gWeekRem.Value.ToString(CultureInfo.InvariantCulture) : "100");
            _gWeekResetBox = AddLabeledField(gGrid, 6, "7d Resets In (e.g. 5d 6h)", rl != null && rl.secondary != null ? AntigravityBridge.FormatResetOffsetShort(rl.secondary.resetsAt, nowSec) : "");
            stack.Children.Add(gGrid);

            stack.Children.Add(UiControls.MakeText("PARTNER MODELS (CLAUDE / GPT, OPTIONAL)", 11, _palette.TextMuted, FontWeights.SemiBold));
            var pGrid = MakeQuotaInputGrid();
            int? pShortRem = Scoring.GetRemainingPercent(partnerRl != null ? partnerRl.primary : null);
            int? pWeekRem = Scoring.GetRemainingPercent(partnerRl != null ? partnerRl.secondary : null);
            _pShortPctBox = AddLabeledField(pGrid, 0, "5-Hour % Left", pShortRem.HasValue ? pShortRem.Value.ToString(CultureInfo.InvariantCulture) : "");
            _pShortResetBox = AddLabeledField(pGrid, 2, "5h Resets In", partnerRl != null && partnerRl.primary != null ? AntigravityBridge.FormatResetOffsetShort(partnerRl.primary.resetsAt, nowSec) : "");
            _pWeekPctBox = AddLabeledField(pGrid, 4, "Weekly % Left", pWeekRem.HasValue ? pWeekRem.Value.ToString(CultureInfo.InvariantCulture) : "");
            _pWeekResetBox = AddLabeledField(pGrid, 6, "7d Resets In", partnerRl != null && partnerRl.secondary != null ? AntigravityBridge.FormatResetOffsetShort(partnerRl.secondary.resetsAt, nowSec) : "");
            stack.Children.Add(pGrid);

            scroll.Content = stack;
            Grid.SetRow(scroll, 0);
            root.Children.Add(scroll);

            _formErrorText = UiControls.MakeText("", 12.5, _palette.Danger);
            _formErrorText.TextWrapping = TextWrapping.Wrap;
            _formError = new Border
            {
                Background = _palette.DangerSoft,
                BorderBrush = _palette.Danger,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(20, 10, 20, 0),
                Visibility = Visibility.Collapsed,
                Child = _formErrorText
            };
            Grid.SetRow(_formError, 1);
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.Children.Add(_formError);

            var footer = new Border
            {
                BorderBrush = _palette.BorderSubtle,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(20, 12, 20, 12)
            };
            var fDock = new DockPanel();
            var cancelBtn = UiControls.MakeButton("Cancel", _palette, ButtonVariant.Default, delegate { ClosePage(); });
            var saveBtn = UiControls.MakeButton("Save Quota Snapshot", _palette, ButtonVariant.Primary, delegate { HandleSave(); });
            var openAgBtn = UiControls.MakeContentButton(
                UiControls.MakeIconLabel(Icons.ExternalLink(_palette.TextSecondary, 12), "Open Antigravity", _palette.TextSecondary, 12, FontWeights.Medium),
                _palette, ButtonVariant.Ghost, delegate
                {
                    try { AntigravityBridge.LaunchAntigravity(_customAntigravityPath); }
                    catch (Exception ex) { ShowFormError(ex.Message); }
                });
            DockPanel.SetDock(openAgBtn, Dock.Left);
            openAgBtn.Margin = new Thickness(0, 4, 12, 0);
            fDock.Children.Add(openAgBtn);
            fDock.Children.Add(DialogHelpers.MakeRightButtonBar(saveBtn, cancelBtn));

            footer.Child = fDock;
            Grid.SetRow(footer, 2);
            root.Children.Add(footer);
            _window.Content = root;
        }

        private Grid MakeQuotaInputGrid()
        {
            var g = new Grid { Margin = new Thickness(0, 8, 0, 14) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.85, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.85, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
            return g;
        }

        private TextBox AddLabeledField(Grid grid, int col, string label, string initial)
        {
            var sp = new StackPanel();
            sp.Children.Add(UiControls.MakeText(label, 11.5, _palette.TextSecondary, FontWeights.Medium));
            var tb = UiControls.MakeTextBox(initial, _palette);
            tb.Margin = new Thickness(0, 4, 0, 0);
            sp.Children.Add(tb);
            Grid.SetColumn(sp, col);
            grid.Children.Add(sp);
            return tb;
        }

        private void RebuildPlanSelector()
        {
            _planHost.Children.Clear();
            int idx = Math.Max(0, Array.IndexOf(PlanKeys, _selectedPlan));
            var seg = UiControls.MakeSegmentedSwitch(PlanLabels, idx, _palette, delegate (int nextIdx)
            {
                _selectedPlan = PlanKeys[nextIdx];
                RebuildPlanSelector();
            }, false, true);
            _planHost.Children.Add(seg);
        }

        private void RebuildSwatches()
        {
            _swatchHost.Children.Clear();
            _swatchHost.Children.Add(UiControls.MakeColorSwatches(_selectedColor, _palette, delegate (string c)
            {
                _selectedColor = c;
                RebuildSwatches();
            }));
        }

        private void HandleParsePaste()
        {
            string raw = _pasteBox.Text;
            if (string.IsNullOrWhiteSpace(raw))
            {
                _parseStatus.Text = "Paste text from Antigravity first, then click Parse & Fill.";
                _parseStatus.Foreground = _palette.Warn;
                return;
            }

            long nowSec = JsonUtil.UnixNowSec();
            var parsed = AntigravityBridge.ParseUsagePaste(raw, nowSec);
            int hits = 0;

            if (!string.IsNullOrEmpty(parsed.PlanType) && Array.IndexOf(PlanKeys, parsed.PlanType) >= 0)
            {
                _selectedPlan = parsed.PlanType;
                RebuildPlanSelector();
                hits++;
            }
            if (parsed.GeminiShortRemaining.HasValue)
            {
                _gShortPctBox.Text = parsed.GeminiShortRemaining.Value.ToString(CultureInfo.InvariantCulture);
                if (parsed.GeminiShortResetAt.HasValue)
                    _gShortResetBox.Text = AntigravityBridge.FormatResetOffsetShort(parsed.GeminiShortResetAt, nowSec);
                hits++;
            }
            if (parsed.GeminiWeeklyRemaining.HasValue)
            {
                _gWeekPctBox.Text = parsed.GeminiWeeklyRemaining.Value.ToString(CultureInfo.InvariantCulture);
                if (parsed.GeminiWeeklyResetAt.HasValue)
                    _gWeekResetBox.Text = AntigravityBridge.FormatResetOffsetShort(parsed.GeminiWeeklyResetAt, nowSec);
                hits++;
            }
            if (parsed.PartnerShortRemaining.HasValue)
            {
                _pShortPctBox.Text = parsed.PartnerShortRemaining.Value.ToString(CultureInfo.InvariantCulture);
                if (parsed.PartnerShortResetAt.HasValue)
                    _pShortResetBox.Text = AntigravityBridge.FormatResetOffsetShort(parsed.PartnerShortResetAt, nowSec);
                hits++;
            }
            if (parsed.PartnerWeeklyRemaining.HasValue)
            {
                _pWeekPctBox.Text = parsed.PartnerWeeklyRemaining.Value.ToString(CultureInfo.InvariantCulture);
                if (parsed.PartnerWeeklyResetAt.HasValue)
                    _pWeekResetBox.Text = AntigravityBridge.FormatResetOffsetShort(parsed.PartnerWeeklyResetAt, nowSec);
                hits++;
            }
            if (parsed.AiCreditsRemaining.HasValue)
            {
                _creditsBox.Text = parsed.AiCreditsRemaining.Value.ToString("0.##", CultureInfo.InvariantCulture);
                hits++;
            }

            if (hits > 0)
            {
                _parseStatus.Text = string.Format("Parsed {0} field(s). Review below and click Save Quota Snapshot.", hits);
                _parseStatus.Foreground = _palette.Accent;
            }
            else
            {
                _parseStatus.Text = "Couldn't detect percentages or credits in that text. You can type values directly below.";
                _parseStatus.Foreground = _palette.Warn;
            }
        }

        private static int? ParseOptionalPercent(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            string clean = s.Trim().TrimEnd('%');
            double v;
            if (!double.TryParse(clean, NumberStyles.Any, CultureInfo.InvariantCulture, out v)) return null;
            return Scoring.ClampPercent(v);
        }

        private static double? ParseOptionalDouble(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            string clean = s.Trim().TrimStart('$');
            double v;
            if (!double.TryParse(clean, NumberStyles.Any, CultureInfo.InvariantCulture, out v)) return null;
            return v < 0 ? 0 : v;
        }

        private void HandleSave()
        {
            long nowSec = JsonUtil.UnixNowSec();
            int? gShort = ParseOptionalPercent(_gShortPctBox.Text);
            int? gWeek = ParseOptionalPercent(_gWeekPctBox.Text);
            int? pShort = ParseOptionalPercent(_pShortPctBox.Text);
            int? pWeek = ParseOptionalPercent(_pWeekPctBox.Text);

            if (!gShort.HasValue && !gWeek.HasValue && !pShort.HasValue && !pWeek.HasValue)
            {
                ShowFormError("Enter at least one quota percentage (0-100).");
                return;
            }
            ShowFormError(null);

            var input = new AntigravityManualInput
            {
                Label = string.IsNullOrWhiteSpace(_labelBox.Text) ? "Antigravity" : _labelBox.Text.Trim(),
                Email = _emailBox.Text != null ? _emailBox.Text.Trim() : null,
                PlanType = _selectedPlan,
                Color = _selectedColor,
                Note = _existing != null ? _existing.note : (_prefillNote ?? ""),
                GeminiShortRemaining = gShort,
                GeminiShortResetAt = AntigravityBridge.ParseRelativeDurationToResetSec(_gShortResetBox.Text, nowSec),
                GeminiWeeklyRemaining = gWeek,
                GeminiWeeklyResetAt = AntigravityBridge.ParseRelativeDurationToResetSec(_gWeekResetBox.Text, nowSec),
                PartnerShortRemaining = pShort,
                PartnerShortResetAt = AntigravityBridge.ParseRelativeDurationToResetSec(_pShortResetBox.Text, nowSec),
                PartnerWeeklyRemaining = pWeek,
                PartnerWeeklyResetAt = AntigravityBridge.ParseRelativeDurationToResetSec(_pWeekResetBox.Text, nowSec),
                AiCreditsRemaining = ParseOptionalDouble(_creditsBox.Text),
                UpdateSource = string.IsNullOrWhiteSpace(_pasteBox.Text) ? "manual" : "pasted_usage"
            };

            try
            {
                var res = _service.UpsertAntigravityAccount(input, _existing != null ? _existing.id : null);
                _onNotify(res.wasUpdated ? ("Updated " + res.account.label + " quota snapshot.") : ("Added " + res.account.label + "!"), false);
                ClosePage();
            }
            catch (Exception ex)
            {
                ShowFormError(ex.Message);
            }
        }

        private void ShowFormError(string message)
        {
            if (_formError == null) return;
            if (string.IsNullOrEmpty(message))
            {
                _formError.Visibility = Visibility.Collapsed;
            }
            else
            {
                _formErrorText.Text = message;
                _formError.Visibility = Visibility.Visible;
            }
            if (_window.IsLoaded) DialogHelpers.RefitToContent(_window);
        }
    }

    public sealed class AccountDetailDialog
    {
        private readonly Window _window;
        private readonly AccountService _service;
        private readonly ThemePalette _palette;
        private readonly AccountRecord _account;
        private readonly string _provider;
        private readonly bool _isActive;
        private readonly string _percentDisplay;
        private readonly bool _hideEmails;
        private readonly string _customAntigravityPath;
        private readonly Action<string> _onReauth;
        private readonly Action<string> _onUpdateAntigravity;
        private readonly Action<string, bool> _onNotify;

        private string _selectedColor;
        private TextBox _labelBox;
        private TextBox _noteBox;
        private TextBox _profileDirBox;
        private StackPanel _swatchesHost;
        private StackPanel _bankedHost;
        private StackPanel _deleteHost;
        private bool _confirmRedeem;
        private bool _redeeming;
        private bool _confirmDelete;
        private bool _closed;
        private Border _footerError;
        private TextBlock _footerErrorText;

        public AccountDetailDialog(
            Window owner,
            AccountService service,
            ThemePalette palette,
            AccountRecord account,
            bool isActive,
            string percentDisplay,
            bool hideEmails,
            string customAntigravityPath,
            Action<string> onReauth,
            Action<string> onUpdateAntigravity,
            Action<string, bool> onNotify)
        {
            _service = service;
            _palette = palette;
            _account = account;
            _provider = Providers.Normalize(account.provider);
            _isActive = isActive;
            _percentDisplay = percentDisplay;
            _hideEmails = hideEmails;
            _customAntigravityPath = customAntigravityPath;
            _onReauth = onReauth;
            _onUpdateAntigravity = onUpdateAntigravity;
            _onNotify = onNotify;
            _selectedColor = !string.IsNullOrEmpty(account.color) ? account.color : "emerald";

            _window = DialogHelpers.CreateStyledDialog(owner, account.label + " · Quota Desk", 700, 660, palette);
            _window.Closed += delegate { _closed = true; };
            BuildLayout();
        }

        public void ShowDialog()
        {
            _window.ShowDialog();
        }

        private void ClosePage()
        {
            _window.Close();
        }

        private void BuildLayout()
        {
            long nowMs = JsonUtil.UnixNowMs();
            var rl = _account.snapshot != null ? _account.snapshot.rateLimits : null;
            var norm = Scoring.NormalizeWindows(rl);
            var extraBuckets = Scoring.GetExtraLimitBuckets(
                _account.snapshot != null ? _account.snapshot.rateLimitsByLimitId : null,
                rl != null ? rl.limitId : null);
            var usage = _account.snapshot != null ? _account.snapshot.tokenUsage : null;
            var grokUsage = _account.snapshot != null ? _account.snapshot.grokUsage : null;

            var root = new Grid { Background = _palette.BgSurface };
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };

            var stack = new StackPanel { Margin = new Thickness(20, 16, 20, 16) };

            var idStack = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            var titleRow = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
            var syncTb = UiControls.MakeText("Synced " + Scoring.FormatTimeAgo(_account.lastSyncedAt, nowMs), 12, _palette.TextMuted);
            syncTb.Margin = new Thickness(12, 2, 0, 0);
            DockPanel.SetDock(syncTb, Dock.Right);
            titleRow.Children.Add(syncTb);
            var titleLine = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var nameDot = UiControls.MakeDot(_palette.SwatchBrush(_account.color), 9);
            nameDot.Margin = new Thickness(0, 0, 8, 4);
            titleLine.Children.Add(nameDot);
            var nameTb = UiControls.MakeText(_account.label, 16, _palette.TextPrimary, FontWeights.SemiBold, false, true);
            nameTb.MaxWidth = 420;
            nameTb.Margin = new Thickness(0, 0, 8, 4);
            titleLine.Children.Add(nameTb);
            var planPill = UiControls.MakePill(Scoring.FormatPlanLabel(_account.planType, _provider), _palette.BgSubtle, _palette.TextSecondary);
            planPill.Margin = new Thickness(0, 0, 6, 4);
            titleLine.Children.Add(planPill);
            if (_isActive)
            {
                var act = UiControls.MakeIconPill(Icons.Check(_palette.Accent, 11), "Active", _palette.AccentBg, _palette.Accent, _palette.AccentBorder);
                act.Margin = new Thickness(0, 0, 6, 4);
                titleLine.Children.Add(act);
            }
            else if (_provider == Providers.Antigravity && _account.snapshot != null && _account.snapshot.antigravityUsage != null &&
                AntigravityBridge.IsLiveUpdateSource(_account.snapshot.antigravityUsage.updateSource))
            {
                var live = UiControls.MakePill("Live", _palette.BgSubtle, _palette.TextSecondary);
                live.Margin = new Thickness(0, 0, 6, 4);
                titleLine.Children.Add(live);
            }
            else if (_provider == Providers.Claude)
            {
                var live = UiControls.MakeIconPill(Icons.Check(_palette.Accent, 11), "Live", _palette.AccentBg, _palette.Accent, _palette.AccentBorder);
                live.Margin = new Thickness(0, 0, 6, 4);
                titleLine.Children.Add(live);
            }
            if (_provider == Providers.Antigravity && _account.snapshot != null &&
                _account.snapshot.antigravityUsage != null && _account.snapshot.antigravityUsage.aiCreditsRemaining.HasValue)
            {
                var credChip = UiControls.MakeIconPill(
                    Icons.Zap(_palette.Info, 10.5),
                    "AI Credits: " + _account.snapshot.antigravityUsage.aiCreditsRemaining.Value.ToString("0.##", CultureInfo.InvariantCulture),
                    _palette.InfoSoft, _palette.Info);
                credChip.Margin = new Thickness(0, 0, 6, 4);
                titleLine.Children.Add(credChip);
            }
            titleRow.Children.Add(titleLine);
            idStack.Children.Add(titleRow);

            string fallbackIdentity = _provider == Providers.Grok
                ? "Signed-in Cursor / Grok account"
                : (_provider == Providers.Antigravity
                    ? "Google Antigravity account"
                    : (_provider == Providers.Claude ? "Signed-in Claude account" : "Signed-in ChatGPT account"));
            string subLine = "";
            if (!_hideEmails)
            {
                subLine = _account.email ?? fallbackIdentity;
                if (!string.IsNullOrWhiteSpace(_account.note))
                    subLine += " · " + _account.note;
            }
            else if (!string.IsNullOrWhiteSpace(_account.note))
            {
                subLine = _account.note;
            }
            if (!string.IsNullOrEmpty(subLine))
            {
                var subTb = UiControls.MakeText(subLine, 12.5, _palette.TextSecondary);
                subTb.TextWrapping = TextWrapping.Wrap;
                subTb.Margin = new Thickness(0, 4, 0, 0);
                idStack.Children.Add(subTb);
            }
            stack.Children.Add(idStack);

            if (_provider == Providers.Grok)
            {
                BuildGrokUsageSections(stack, norm, grokUsage, nowMs);
            }
            else if (_provider == Providers.Antigravity)
            {
                BuildAntigravityUsageSections(stack, norm, extraBuckets, nowMs);
            }
            else if (_provider == Providers.Claude)
            {
                BuildClaudeUsageSections(stack, norm, extraBuckets, nowMs);
            }
            else
            {
                BuildCodexUsageSections(stack, rl, norm, extraBuckets, usage, nowMs);
            }

            var editHdr = UiControls.MakeText("CUSTOMIZE LABEL & BADGE", 11, _palette.TextMuted, FontWeights.SemiBold);
            editHdr.Margin = new Thickness(0, 2, 0, 8);
            stack.Children.Add(editHdr);

            var form = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            form.Children.Add(UiControls.MakeText("Nickname", 12, _palette.TextSecondary, FontWeights.Medium));
            _labelBox = UiControls.MakeTextBox(_account.label, _palette);
            _labelBox.Margin = new Thickness(0, 5, 0, 12);
            form.Children.Add(_labelBox);

            form.Children.Add(UiControls.MakeText("Color Badge", 12, _palette.TextSecondary, FontWeights.Medium));
            _swatchesHost = new StackPanel { Margin = new Thickness(0, 7, 0, 12) };
            RebuildSwatches();
            form.Children.Add(_swatchesHost);

            form.Children.Add(UiControls.MakeText("Note", 12, _palette.TextSecondary, FontWeights.Medium));
            _noteBox = UiControls.MakeTextBox(_account.note ?? "", _palette);
            _noteBox.Margin = new Thickness(0, 5, 0, 0);
            form.Children.Add(_noteBox);
            stack.Children.Add(form);

            var divider = new Border { BorderBrush = _palette.BorderSubtle, BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(0, 0, 0, 10) };
            stack.Children.Add(divider);
            _deleteHost = new StackPanel();
            RebuildDeleteSection();
            stack.Children.Add(_deleteHost);

            scroll.Content = stack;
            Grid.SetRow(scroll, 0);
            root.Children.Add(scroll);

            var footer = new Border
            {
                BorderBrush = _palette.BorderSubtle,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(20, 8, 20, 12)
            };
            var footerStack = new StackPanel();
            _footerErrorText = UiControls.MakeText("", 12.5, _palette.Danger);
            _footerErrorText.TextWrapping = TextWrapping.Wrap;
            _footerError = new Border
            {
                Background = _palette.DangerSoft,
                BorderBrush = _palette.Danger,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 4, 0, 8),
                Visibility = Visibility.Collapsed,
                Child = _footerErrorText
            };
            footerStack.Children.Add(_footerError);

            var saveBtn = UiControls.MakeButton("Save", _palette, ButtonVariant.Default, delegate { SaveDetails(); });
            Panel buttonBar;
            if (_provider == Providers.Antigravity)
            {
                var updBtn = UiControls.MakeButton("Manual Override…", _palette, ButtonVariant.Default, delegate
                {
                    ClosePage();
                    if (_onUpdateAntigravity != null) _onUpdateAntigravity(_account.id);
                });
                var openAg = UiControls.MakeButton("Open Antigravity", _palette, ButtonVariant.Default, delegate
                {
                    try { AntigravityBridge.LaunchAntigravity(_customAntigravityPath); }
                    catch (Exception ex) { ShowDetailError(ex.Message); }
                });
                var closeBtn = UiControls.MakeButton("Close", _palette, ButtonVariant.Default, delegate { ClosePage(); });
                var refreshBtn = UiControls.MakeButton("Refresh Live", _palette, ButtonVariant.Primary, delegate
                {
                    string accId = _account.id;
                    var ignored = System.Threading.Tasks.Task.Run(async delegate
                    {
                        try { await _service.RefreshAccountAsync(accId).ConfigureAwait(false); } catch { }
                    });
                    GC.KeepAlive(ignored);
                    ClosePage();
                });
                if (_isActive)
                {
                    buttonBar = DialogHelpers.MakeRightButtonBar(refreshBtn, closeBtn, saveBtn, openAg, updBtn);
                }
                else
                {
                    var markBtn = UiControls.MakeButton("Set Active", _palette, ButtonVariant.Default, delegate
                    {
                        try
                        {
                            _service.SetActiveAccount(_account.id);
                            _onNotify("Marked " + _account.label + " as your active Antigravity account.", false);
                            if (!_closed) ClosePage();
                        }
                        catch (Exception ex) { ShowDetailError(ex.Message); }
                    }, false, "Mark this Antigravity account as active");
                    buttonBar = DialogHelpers.MakeRightButtonBar(refreshBtn, markBtn, closeBtn, saveBtn, openAg, updBtn);
                }
            }
            else
            {
                var refBtn = UiControls.MakeButton("Refresh", _palette, ButtonVariant.Default, delegate
                {
                    string accId = _account.id;
                    var ignored = System.Threading.Tasks.Task.Run(async delegate
                    {
                        try { await _service.RefreshAccountAsync(accId).ConfigureAwait(false); } catch { }
                    });
                    GC.KeepAlive(ignored);
                    ClosePage();
                });
                var reauthBtn = UiControls.MakeButton("Re-authenticate", _palette, ButtonVariant.Default, delegate
                {
                    ClosePage();
                    if (_onReauth != null) _onReauth(_account.id);
                });
                var closeBtn = UiControls.MakeButton("Close", _palette, _isActive ? ButtonVariant.Primary : ButtonVariant.Default, delegate { ClosePage(); });
                if (_isActive)
                {
                    buttonBar = DialogHelpers.MakeRightButtonBar(closeBtn, saveBtn, reauthBtn, refBtn);
                }
                else
                {
                    string authPath = _provider == Providers.Grok
                        ? "~/.grok/auth.json"
                        : (_provider == Providers.Claude ? "~/.claude/.credentials.json" : "~/.codex/auth.json");
                    string provWord = _provider == Providers.Grok
                        ? "Grok CLI"
                        : (_provider == Providers.Claude ? "Claude" : "Codex");
                    Button swBtn = null;
                    swBtn = UiControls.MakeButton("Set Active", _palette, ButtonVariant.Primary, async delegate
                    {
                        swBtn.IsEnabled = false;
                        swBtn.Content = "Switching…";
                        try
                        {
                            string accId = _account.id;
                            await System.Threading.Tasks.Task.Run(delegate { _service.SetActiveAccount(accId); });
                            _onNotify("Switched active " + provWord + " login to " + _account.label + ".", false);
                            if (!_closed) ClosePage();
                        }
                        catch (Exception ex)
                        {
                            ShowDetailError(ex.Message);
                            if (!_closed)
                            {
                                swBtn.Content = "Set Active";
                                swBtn.IsEnabled = true;
                            }
                        }
                    }, false, "Write this login to " + authPath);
                    buttonBar = DialogHelpers.MakeRightButtonBar(swBtn, closeBtn, saveBtn, reauthBtn, refBtn);
                }
            }

            footerStack.Children.Add(buttonBar);
            footer.Child = footerStack;
            Grid.SetRow(footer, 1);
            root.Children.Add(footer);
            _window.Content = root;
        }

        private void SaveDetails()
        {
            try
            {
                _service.UpdateAccountMetadata(_account.id, _labelBox.Text, _selectedColor, _noteBox.Text);
                if (_provider == Providers.Grok && _profileDirBox != null)
                    _service.SetCursorProfileDir(_account.id, _profileDirBox.Text);
                _onNotify("Saved account details.", false);
                ClosePage();
            }
            catch (Exception ex)
            {
                ShowDetailError(ex.Message);
            }
        }

        private void ShowDetailError(string message)
        {
            if (_footerError == null) return;
            if (string.IsNullOrEmpty(message))
            {
                _footerError.Visibility = Visibility.Collapsed;
            }
            else
            {
                _footerErrorText.Text = message;
                _footerError.Visibility = Visibility.Visible;
            }
            if (_window.IsLoaded) DialogHelpers.RefitToContent(_window);
        }

        private void BuildGrokUsageSections(StackPanel stack, NormalizedRateWindows norm, GrokUsageSnapshot gu, long nowMs)
        {
            var poolBox = new Border
            {
                Background = _palette.BgSubtle,
                BorderBrush = _palette.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14),
                Margin = new Thickness(0, 0, 0, 12)
            };
            var poolStack = new StackPanel();
            var hdrRow = new DockPanel();
            var dashBtn = UiControls.MakeContentButton(
                UiControls.MakeIconLabel(Icons.ExternalLink(_palette.Info, 11), "grok.com/dashboard", _palette.Info, 11.5, FontWeights.Medium),
                _palette, ButtonVariant.Ghost, delegate { DialogHelpers.OpenExternalUrl(GrokBridge.GrokDashboardUrl); }, true);
            DockPanel.SetDock(dashBtn, Dock.Right);
            hdrRow.Children.Add(dashBtn);
            var poolTitle = UiControls.MakeText("THE X SUBSCRIPTION · SHARED USAGE POOL", 11, _palette.TextMuted, FontWeights.SemiBold, false, true);
            poolTitle.VerticalAlignment = VerticalAlignment.Center;
            hdrRow.Children.Add(poolTitle);
            poolStack.Children.Add(hdrRow);

            var tileGrid = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            tileGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.25, GridUnitType.Star) });
            tileGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            tileGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var poolTile = MakeWindowTile(norm.WeeklyWindow, "Weekly Shared Pool", nowMs);
            Grid.SetColumn(poolTile, 0);
            tileGrid.Children.Add(poolTile);

            var creditTile = new Border
            {
                Background = _palette.BgSurface,
                BorderBrush = _palette.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 10, 12, 10)
            };
            var cs = new StackPanel();
            cs.Children.Add(UiControls.MakeText("Prepaid & On-Demand", 11.5, _palette.TextMuted));
            string balText = (gu != null && gu.prepaidBalance.HasValue)
                ? Scoring.FormatUsdAmount(gu.prepaidBalance)
                : "$0.00";
            var balTb = UiControls.MakeText(balText + " prepaid", 15, _palette.TextPrimary, FontWeights.SemiBold);
            balTb.Margin = new Thickness(0, 3, 0, 4);
            cs.Children.Add(balTb);
            string odLine = (gu != null && gu.onDemandCap.HasValue && gu.onDemandCap.Value > 0)
                ? string.Format("On-demand: {0} / {1}", Scoring.FormatUsdAmount(gu.onDemandUsed ?? 0), Scoring.FormatUsdAmount(gu.onDemandCap))
                : "For 3rd-party models & overages";
            cs.Children.Add(UiControls.MakeText(odLine, 11.5, _palette.TextSecondary, null, false, true));
            creditTile.Child = cs;
            Grid.SetColumn(creditTile, 2);
            tileGrid.Children.Add(creditTile);

            poolStack.Children.Add(tileGrid);

            if (gu != null && gu.productUsage != null && gu.productUsage.Count > 0)
            {
                var brHdr = UiControls.MakeText("PRODUCT BREAKDOWN", 11, _palette.TextMuted, FontWeights.SemiBold);
                brHdr.Margin = new Thickness(0, 12, 0, 6);
                poolStack.Children.Add(brHdr);

                foreach (var p in gu.productUsage)
                {
                    var rowB = new Border
                    {
                        Background = _palette.BgSurface,
                        BorderBrush = _palette.BorderSubtle,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(8),
                        Padding = new Thickness(10, 7, 10, 7),
                        Margin = new Thickness(0, 0, 0, 6)
                    };
                    var dp = new DockPanel();
                    var pctTb = UiControls.MakeText(p.usagePercent + "% of pool", 12, _palette.TextSecondary, FontWeights.Medium);
                    DockPanel.SetDock(pctTb, Dock.Right);
                    dp.Children.Add(pctTb);
                    dp.Children.Add(UiControls.MakeText(Scoring.FormatGrokProductName(p.product), 12.5, _palette.TextPrimary, FontWeights.SemiBold));
                    rowB.Child = dp;
                    poolStack.Children.Add(rowB);
                }
            }

            poolBox.Child = poolStack;
            stack.Children.Add(poolBox);

            var curBox = new Border
            {
                Background = _palette.BgSubtle,
                BorderBrush = _palette.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 11, 14, 11),
                Margin = new Thickness(0, 0, 0, 14)
            };
            var curStack = new StackPanel();
            var curHdr = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var launchBtn = UiControls.MakeContentButton(
                UiControls.MakeIconLabel(Icons.ExternalLink(_palette.Accent, 11), "Launch Cursor Profile", _palette.Accent, 12, FontWeights.SemiBold),
                _palette, ButtonVariant.SoftAccent, delegate
                {
                    try
                    {
                        if (_profileDirBox != null) _service.SetCursorProfileDir(_account.id, _profileDirBox.Text);
                        string dir = _service.LaunchCursorProfile(_account.id);
                        _onNotify("Launched Cursor with isolated profile for " + _account.label + ".", false);
                    }
                    catch (Exception ex) { ShowDetailError(ex.Message); }
                }, true);
            DockPanel.SetDock(launchBtn, Dock.Right);
            curHdr.Children.Add(launchBtn);
            var curTitle = UiControls.MakeText("ISOLATED CURSOR PROFILE", 11, _palette.TextMuted, FontWeights.SemiBold, false, true);
            curTitle.VerticalAlignment = VerticalAlignment.Center;
            curTitle.ToolTip = "Opens a separate Cursor window for this account.";
            curHdr.Children.Add(curTitle);
            curStack.Children.Add(curHdr);

            string profilePath = !string.IsNullOrWhiteSpace(_account.cursorProfileDir)
                ? _account.cursorProfileDir
                : GrokBridge.GetDefaultCursorProfileDir(_service.DataDir, _account.id, _account.label);
            _profileDirBox = UiControls.MakeTextBox(profilePath, _palette, false, true);
            curStack.Children.Add(_profileDirBox);

            var curHint = UiControls.MakeText("This folder is this account's Cursor window. It stays separate from your main Cursor.", 11.5, _palette.TextSecondary);
            curHint.TextWrapping = TextWrapping.Wrap;
            curHint.Margin = new Thickness(0, 6, 0, 0);
            curStack.Children.Add(curHint);

            curBox.Child = curStack;
            stack.Children.Add(curBox);
        }

        private void BuildAntigravityUsageSections(StackPanel stack, NormalizedRateWindows norm, List<RateLimitSnapshot> extraBuckets, long nowMs)
        {
            var rlBox = new Border
            {
                Background = _palette.BgSubtle,
                BorderBrush = _palette.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 10, 12, 11),
                Margin = new Thickness(0, 0, 0, 10)
            };
            var rlStack = new StackPanel();
            var agHdr = new DockPanel();
            var plansLink = UiControls.MakeContentButton(
                UiControls.MakeIconLabel(Icons.ExternalLink(_palette.Info, 11), "Google AI Plans", _palette.Info, 11.5, FontWeights.Medium),
                _palette, ButtonVariant.Ghost, delegate { DialogHelpers.OpenExternalUrl(AntigravityBridge.GoogleAiPlansUrl); }, true);
            DockPanel.SetDock(plansLink, Dock.Right);
            agHdr.Children.Add(plansLink);
            agHdr.Children.Add(UiControls.MakeText("GEMINI MODELS QUOTA", 11, _palette.TextMuted, FontWeights.SemiBold));
            rlStack.Children.Add(agHdr);

            var winGrid = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            winGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            winGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            winGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var pTile = MakeWindowTile(norm.ShortWindow, "5-Hour Limit", nowMs);
            Grid.SetColumn(pTile, 0);
            winGrid.Children.Add(pTile);

            var sTile = MakeWindowTile(norm.WeeklyWindow, "Weekly Limit", nowMs);
            Grid.SetColumn(sTile, 2);
            winGrid.Children.Add(sTile);
            rlStack.Children.Add(winGrid);

            if (extraBuckets.Count > 0)
            {
                var pBucket = extraBuckets[0];
                var pNorm = Scoring.NormalizeWindows(pBucket);
                var pHdr = UiControls.MakeText("PARTNER MODELS (CLAUDE / GPT)", 11, _palette.TextMuted, FontWeights.SemiBold);
                pHdr.Margin = new Thickness(0, 10, 0, 0);
                rlStack.Children.Add(pHdr);

                var pGrid = new Grid { Margin = new Thickness(0, 6, 0, 0) };
                pGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                pGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
                pGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var ppTile = MakeWindowTile(pNorm.ShortWindow, "5-Hour Limit", nowMs);
                Grid.SetColumn(ppTile, 0);
                pGrid.Children.Add(ppTile);

                var psTile = MakeWindowTile(pNorm.WeeklyWindow, "Weekly Limit", nowMs);
                Grid.SetColumn(psTile, 2);
                pGrid.Children.Add(psTile);
                rlStack.Children.Add(pGrid);
            }

            rlBox.Child = rlStack;
            stack.Children.Add(rlBox);
        }

        private void BuildClaudeUsageSections(StackPanel stack, NormalizedRateWindows norm, List<RateLimitSnapshot> extraBuckets, long nowMs)
        {
            var rlBox = new Border
            {
                Background = _palette.BgSubtle,
                BorderBrush = _palette.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14),
                Margin = new Thickness(0, 0, 0, 12)
            };
            var rlStack = new StackPanel();
            var hdr = new DockPanel();
            var claudeLink = UiControls.MakeContentButton(
                UiControls.MakeIconLabel(Icons.ExternalLink(_palette.Info, 11), "Claude Usage", _palette.Info, 11.5, FontWeights.Medium),
                _palette, ButtonVariant.Ghost, delegate { DialogHelpers.OpenExternalUrl("https://claude.ai/settings/usage"); }, true);
            DockPanel.SetDock(claudeLink, Dock.Right);
            hdr.Children.Add(claudeLink);
            hdr.Children.Add(UiControls.MakeText("RATE LIMIT WINDOWS", 11, _palette.TextMuted, FontWeights.SemiBold));
            rlStack.Children.Add(hdr);

            var winGrid = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            winGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            winGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            winGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var pTile = MakeWindowTile(norm.ShortWindow, "5-Hour Limit", nowMs);
            Grid.SetColumn(pTile, 0);
            winGrid.Children.Add(pTile);

            var sTile = MakeWindowTile(norm.WeeklyWindow, "Weekly Limit", nowMs);
            Grid.SetColumn(sTile, 2);
            winGrid.Children.Add(sTile);
            rlStack.Children.Add(winGrid);

            AddExtraBucketRows(rlStack, extraBuckets);

            rlBox.Child = rlStack;
            stack.Children.Add(rlBox);
        }

        private void AddExtraBucketRows(StackPanel rlStack, List<RateLimitSnapshot> extraBuckets)
        {
            if (extraBuckets == null || extraBuckets.Count == 0) return;
            var exHdr = UiControls.MakeText("ADDITIONAL MODEL BUCKETS", 11, _palette.TextMuted, FontWeights.SemiBold);
            exHdr.Margin = new Thickness(0, 12, 0, 6);
            rlStack.Children.Add(exHdr);
            foreach (var bucket in extraBuckets)
            {
                var bNorm = Scoring.NormalizeWindows(bucket);
                bool showUsed = string.Equals(_percentDisplay, "used", StringComparison.OrdinalIgnoreCase);
                int? pVal = showUsed ? Scoring.GetUsedPercent(bNorm.ShortWindow) : Scoring.GetRemainingPercent(bNorm.ShortWindow);
                int? sVal = showUsed ? Scoring.GetUsedPercent(bNorm.WeeklyWindow) : Scoring.GetRemainingPercent(bNorm.WeeklyWindow);
                string word = showUsed ? "used" : "left";
                var parts = new List<string>();
                if (pVal.HasValue) parts.Add(string.Format("5h: {0}% {1}", pVal.Value, word));
                if (sVal.HasValue) parts.Add(string.Format("Weekly: {0}% {1}", sVal.Value, word));

                var rowB = new Border
                {
                    Background = _palette.BgSurface,
                    BorderBrush = _palette.BorderSubtle,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(10, 7, 10, 7),
                    Margin = new Thickness(0, 0, 0, 6)
                };
                var dp = new DockPanel();
                var rightTb = UiControls.MakeText(string.Join(" · ", parts), 12, _palette.TextSecondary);
                DockPanel.SetDock(rightTb, Dock.Right);
                dp.Children.Add(rightTb);
                dp.Children.Add(UiControls.MakeText(bucket.limitName ?? bucket.limitId, 12.5, _palette.TextPrimary, FontWeights.SemiBold));
                rowB.Child = dp;
                rlStack.Children.Add(rowB);
            }
        }

        private void BuildCodexUsageSections(
            StackPanel stack,
            RateLimitSnapshot rl,
            NormalizedRateWindows norm,
            List<RateLimitSnapshot> extraBuckets,
            AccountTokenUsage usage,
            long nowMs)
        {
            double balVal = 0;
            bool hasPaid = rl != null && rl.credits != null && rl.credits.hasCredits &&
                !string.IsNullOrWhiteSpace(rl.credits.balance) &&
                double.TryParse(rl.credits.balance, NumberStyles.Any, CultureInfo.InvariantCulture, out balVal) && balVal > 0;
            bool hasUnlim = rl != null && rl.credits != null && rl.credits.unlimited;

            if (hasUnlim || hasPaid)
            {
                var chips = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
                if (hasUnlim)
                    chips.Children.Add(UiControls.MakePill("Unlimited credits", _palette.AccentBg, _palette.Accent));
                else if (hasPaid)
                    chips.Children.Add(UiControls.MakePill("Credits: " + rl.credits.balance, _palette.BgSubtle, _palette.TextSecondary));
                stack.Children.Add(chips);
            }

            var rlBox = new Border
            {
                Background = _palette.BgSubtle,
                BorderBrush = _palette.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14),
                Margin = new Thickness(0, 0, 0, 12)
            };
            var rlStack = new StackPanel();
            var codexHdr = new DockPanel();
            var codexLink = UiControls.MakeContentButton(
                UiControls.MakeIconLabel(Icons.ExternalLink(_palette.Info, 11), "Codex Usage", _palette.Info, 11.5, FontWeights.Medium),
                _palette, ButtonVariant.Ghost, delegate { DialogHelpers.OpenExternalUrl("https://chatgpt.com/codex/settings/usage"); }, true);
            DockPanel.SetDock(codexLink, Dock.Right);
            codexHdr.Children.Add(codexLink);
            codexHdr.Children.Add(UiControls.MakeText("RATE LIMIT WINDOWS", 11, _palette.TextMuted, FontWeights.SemiBold));
            rlStack.Children.Add(codexHdr);

            var winGrid = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            winGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            winGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            winGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var pTile = MakeWindowTile(norm.ShortWindow, "5-Hour Limit", nowMs);
            Grid.SetColumn(pTile, 0);
            winGrid.Children.Add(pTile);

            var sTile = MakeWindowTile(norm.WeeklyWindow, "Weekly Limit", nowMs);
            Grid.SetColumn(sTile, 2);
            winGrid.Children.Add(sTile);
            rlStack.Children.Add(winGrid);

            AddExtraBucketRows(rlStack, extraBuckets);

            rlBox.Child = rlStack;
            stack.Children.Add(rlBox);

            _bankedHost = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
            RebuildBankedResetSection();
            stack.Children.Add(_bankedHost);

            if (usage != null && usage.summary != null)
            {
                var uHdr = UiControls.MakeText("TOKEN USAGE HISTORY", 11, _palette.TextMuted, FontWeights.SemiBold);
                uHdr.Margin = new Thickness(0, 0, 0, 8);
                stack.Children.Add(uHdr);

                var statGrid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
                for (int c = 0; c < 4; c++)
                {
                    statGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    if (c < 3) statGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
                }

                AddStatTile(statGrid, 0, "Lifetime Tokens", Scoring.FormatCompactTokens(usage.summary.lifetimeTokens));
                AddStatTile(statGrid, 2, "Peak Daily", Scoring.FormatCompactTokens(usage.summary.peakDailyTokens));
                AddStatTile(statGrid, 4, "Current Streak", usage.summary.currentStreakDays.HasValue ? (usage.summary.currentStreakDays.Value + "d") : "-");
                AddStatTile(statGrid, 6, "Longest Streak", usage.summary.longestStreakDays.HasValue ? (usage.summary.longestStreakDays.Value + "d") : "-");
                stack.Children.Add(statGrid);

                if (usage.dailyUsageBuckets != null && usage.dailyUsageBuckets.Count > 0)
                {
                    var recent = usage.dailyUsageBuckets.Skip(Math.Max(0, usage.dailyUsageBuckets.Count - 21)).ToList();
                    long maxTok = Math.Max(1, recent.Max(b => b.tokens));

                    var chartBox = new Border
                    {
                        Background = _palette.BgSubtle,
                        BorderBrush = _palette.BorderSubtle,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(12),
                        Padding = new Thickness(12),
                        Margin = new Thickness(0, 0, 0, 14)
                    };
                    var chartStack = new StackPanel();
                    chartStack.Children.Add(UiControls.MakeText(
                        string.Format("Recent active days ({0} days · hover bar for exact tokens)", recent.Count),
                        11.5, _palette.TextSecondary));

                    var barsGrid = new Grid { Height = 84, Margin = new Thickness(0, 10, 0, 6) };
                    for (int i = 0; i < recent.Count; i++)
                    {
                        barsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        var b = recent[i];
                        double h = Math.Max(4.0, (b.tokens / (double)maxTok) * 76.0);
                        var bar = new Border
                        {
                            Height = h,
                            Background = _palette.Accent,
                            Opacity = 0.85,
                            CornerRadius = new CornerRadius(3, 3, 1, 1),
                            Margin = new Thickness(2, 0, 2, 0),
                            VerticalAlignment = VerticalAlignment.Bottom,
                            ToolTip = string.Format("{0}: {1:N0} tokens", Scoring.FormatShortDate(b.startDate), b.tokens)
                        };
                        Grid.SetColumn(bar, i);
                        barsGrid.Children.Add(bar);
                    }
                    chartStack.Children.Add(barsGrid);

                    var axis = new DockPanel();
                    var rightDate = UiControls.MakeText(Scoring.FormatShortDate(recent[recent.Count - 1].startDate), 11, _palette.TextMuted);
                    DockPanel.SetDock(rightDate, Dock.Right);
                    axis.Children.Add(rightDate);
                    axis.Children.Add(UiControls.MakeText(Scoring.FormatShortDate(recent[0].startDate), 11, _palette.TextMuted));
                    chartStack.Children.Add(axis);

                    chartBox.Child = chartStack;
                    stack.Children.Add(chartBox);
                }
            }
        }

        private void RebuildBankedResetSection()
        {
            _bankedHost.Children.Clear();
            long count = Scoring.GetBankedResetCount(_account);
            var available = Scoring.GetAvailableResetCredits(_account);

            var box = new Border
            {
                Background = count > 0 ? _palette.BankedBg : _palette.BgSubtle,
                BorderBrush = count > 0 ? _palette.BankedBorder : _palette.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 11, 14, 11)
            };

            var stack = new StackPanel();
            var top = new DockPanel();

            if (count > 0)
            {
                if (!_confirmRedeem)
                {
                    var useBtn = UiControls.MakeContentButton(
                        UiControls.MakeIconLabel(Icons.Zap(_palette.Banked, 12), "Use Banked Reset", _palette.Banked, 12, FontWeights.SemiBold),
                        _palette, ButtonVariant.Default, delegate
                        {
                            _confirmRedeem = true;
                            RebuildBankedResetSection();
                        }, true);
                    useBtn.IsEnabled = !_redeeming;
                    DockPanel.SetDock(useBtn, Dock.Right);
                    top.Children.Add(useBtn);
                }
                else
                {
                    var cBtns = new StackPanel { Orientation = Orientation.Horizontal };
                    var okBtn = UiControls.MakeButton(_redeeming ? "Redeeming…" : "Confirm Reset", _palette, ButtonVariant.Primary, async delegate
                    {
                        _redeeming = true;
                        RebuildBankedResetSection();
                        try
                        {
                            string creditId = available.Count > 0 ? available[0].id : null;
                            var res = await _service.ConsumeBankedResetAsync(_account.id, creditId);
                            string msg = res.outcome == "reset"
                                ? ("Redeemed banked reset for " + _account.label + "!")
                                : ("Banked reset response: " + res.outcome);
                            _onNotify(msg, res.outcome != "reset");
                            if (!_closed) ClosePage();
                        }
                        catch (Exception ex)
                        {
                            _redeeming = false;
                            _confirmRedeem = false;
                            ShowDetailError(ex.Message);
                            if (!_closed) RebuildBankedResetSection();
                        }
                    }, true);
                    okBtn.IsEnabled = !_redeeming;
                    okBtn.Margin = new Thickness(0, 0, 6, 0);
                    cBtns.Children.Add(okBtn);

                    var cancelBtn = UiControls.MakeButton("Cancel", _palette, ButtonVariant.Default, delegate
                    {
                        _confirmRedeem = false;
                        RebuildBankedResetSection();
                    }, true);
                    cancelBtn.IsEnabled = !_redeeming;
                    cBtns.Children.Add(cancelBtn);
                    DockPanel.SetDock(cBtns, Dock.Right);
                    top.Children.Add(cBtns);
                }
            }

            var left = new StackPanel();
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
            titleRow.Children.Add(new Border { Margin = new Thickness(0, 0, 6, 0), Child = Icons.Zap(count > 0 ? _palette.Banked : _palette.TextMuted, 13) });
            titleRow.Children.Add(UiControls.MakeText(
                count > 0 ? string.Format("{0} Banked {1} Available", count, count == 1 ? "Reset" : "Resets") : "Banked Resets",
                13, count > 0 ? _palette.TextPrimary : _palette.TextSecondary, FontWeights.SemiBold));
            left.Children.Add(titleRow);

            string detailLine;
            if (count == 0)
            {
                detailLine = "No earned Codex rate-limit reset credits on this account right now.";
            }
            else if (available.Count > 0)
            {
                var first = available[0];
                string desc = !string.IsNullOrWhiteSpace(first.title) ? first.title : "Codex rate-limit reset credit";
                if (first.expiresAt.HasValue && first.expiresAt.Value > 0)
                {
                    var expLocal = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(first.expiresAt.Value).ToLocalTime();
                    desc += " · Expires " + expLocal.ToString("MMM d, yyyy", CultureInfo.CurrentCulture);
                }
                detailLine = desc;
            }
            else
            {
                detailLine = "Redeem a reset credit to clear eligible rate-limit windows early.";
            }
            var descTb = UiControls.MakeText(detailLine, 12, _palette.TextSecondary);
            descTb.TextWrapping = TextWrapping.Wrap;
            descTb.Margin = new Thickness(0, 3, 12, 0);
            left.Children.Add(descTb);

            top.Children.Add(left);
            stack.Children.Add(top);
            box.Child = stack;
            _bankedHost.Children.Add(box);
        }

        private Border MakeWindowTile(RateLimitWindow win, string fallbackLabel, long nowMs)
        {
            var card = new Border
            {
                Background = _palette.BgSurface,
                BorderBrush = _palette.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 10, 12, 10)
            };
            var s = new StackPanel();
            s.Children.Add(UiControls.MakeText(Scoring.GetWindowLabel(win, fallbackLabel), 11.5, _palette.TextMuted));

            if (win == null)
            {
                var emptyVal = UiControls.MakeText("Not applicable", 14, _palette.TextMuted, FontWeights.Medium);
                emptyVal.Margin = new Thickness(0, 4, 0, 4);
                s.Children.Add(emptyVal);
                s.Children.Add(UiControls.MakeText("No separate window on this plan", 11.5, _palette.TextMuted));
                card.Child = s;
                return card;
            }

            int? rem = Scoring.GetRemainingPercent(win);
            int? used = Scoring.GetUsedPercent(win);
            var tier = Scoring.GetHealthTier(rem);
            var st = Scoring.FormatWindowStatus(win, nowMs);

            string pctStr = !rem.HasValue
                ? "-"
                : (_percentDisplay == "used" ? (used.Value + "% used") : (rem.Value + "% remaining"));

            var vTb = UiControls.MakeText(pctStr, 15, _palette.HealthTextBrush(tier), FontWeights.SemiBold);
            vTb.Margin = new Thickness(0, 3, 0, 4);
            s.Children.Add(vTb);

            string sub = st == null
                ? "No active window"
                : (st.IsFreshReady
                    ? ("Ready · " + st.ExactLocal)
                    : (st.IsPast ? st.ExactLocal : string.Format("Resets {0} ({1})", st.ExactLocal, st.Label)));
            var subBrush = (st != null && st.IsFreshReady)
                ? _palette.Accent
                : ((st != null && st.IsPast) ? _palette.Info : _palette.TextSecondary);
            s.Children.Add(UiControls.MakeText(sub, 11.5, subBrush));
            card.Child = s;
            return card;
        }

        private void AddStatTile(Grid grid, int col, string label, string value)
        {
            var b = new Border
            {
                Background = _palette.BgSubtle,
                BorderBrush = _palette.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 9, 10, 9)
            };
            var s = new StackPanel();
            s.Children.Add(UiControls.MakeText(label, 11, _palette.TextMuted));
            var val = UiControls.MakeText(value, 15, _palette.TextPrimary, FontWeights.SemiBold);
            val.Margin = new Thickness(0, 2, 0, 0);
            s.Children.Add(val);
            b.Child = s;
            Grid.SetColumn(b, col);
            grid.Children.Add(b);
        }

        private void RebuildSwatches()
        {
            _swatchesHost.Children.Clear();
            _swatchesHost.Children.Add(UiControls.MakeColorSwatches(_selectedColor, _palette, delegate (string c)
            {
                _selectedColor = c;
                RebuildSwatches();
            }));
        }

        private void RebuildDeleteSection()
        {
            _deleteHost.Children.Clear();
            if (!_confirmDelete)
            {
                var btn = UiControls.MakeButton("Remove Account", _palette, ButtonVariant.Danger, delegate
                {
                    _confirmDelete = true;
                    RebuildDeleteSection();
                }, true);
                btn.HorizontalAlignment = HorizontalAlignment.Left;
                _deleteHost.Children.Add(btn);
            }
            else
            {
                var box = new Border
                {
                    Background = _palette.DangerSoft,
                    BorderBrush = _palette.Danger,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(12, 10, 12, 10)
                };
                var dp = new DockPanel();
                var btns = new StackPanel { Orientation = Orientation.Horizontal };
                var confirmBtn = UiControls.MakeButton("Confirm Remove", _palette, ButtonVariant.Danger, delegate
                {
                    try
                    {
                        _service.DeleteAccount(_account.id);
                        _onNotify("Removed " + _account.label + ".", false);
                        ClosePage();
                    }
                    catch (Exception ex) { ShowDetailError(ex.Message); }
                }, true);
                confirmBtn.Margin = new Thickness(0, 0, 8, 0);
                btns.Children.Add(confirmBtn);
                btns.Children.Add(UiControls.MakeButton("Cancel", _palette, ButtonVariant.Default, delegate
                {
                    _confirmDelete = false;
                    RebuildDeleteSection();
                }, true));
                DockPanel.SetDock(btns, Dock.Right);
                dp.Children.Add(btns);

                string msgText = _provider == Providers.Antigravity
                    ? ("Remove " + _account.label + " from Quota Desk?")
                    : ("Remove " + _account.label + " and wipe its encrypted token from this app?");
                var msg = UiControls.MakeText(msgText, 12, _palette.TextPrimary);
                msg.TextWrapping = TextWrapping.Wrap;
                msg.Margin = new Thickness(0, 0, 12, 0);
                dp.Children.Add(msg);
                box.Child = dp;
                _deleteHost.Children.Add(box);
            }
        }
    }

    public sealed class PassphraseDialog
    {
        private readonly Window _window;
        private readonly ThemePalette _palette;
        private readonly bool _confirmMode;
        private PasswordBox _pass1;
        private PasswordBox _pass2;
        private TextBlock _errorTb;
        private Border _errorBox;

        public string Passphrase { get; private set; }

        public PassphraseDialog(
            Window owner,
            ThemePalette palette,
            string title,
            string subtitle,
            string confirmButtonText,
            bool confirmMode)
        {
            _palette = palette;
            _confirmMode = confirmMode;
            _window = DialogHelpers.CreateStyledDialog(owner, title, 440, confirmMode ? 320 : 250, palette);

            var root = new Grid { Background = palette.BgSurface };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var stack = new StackPanel { Margin = new Thickness(20, 18, 20, 14) };
            var sub = UiControls.MakeText(subtitle, 12.5, palette.TextSecondary);
            sub.TextWrapping = TextWrapping.Wrap;
            sub.Margin = new Thickness(0, 0, 0, 12);
            stack.Children.Add(sub);

            _errorTb = UiControls.MakeText("", 12, palette.Danger);
            _errorTb.TextWrapping = TextWrapping.Wrap;
            _errorBox = new Border
            {
                Background = palette.DangerSoft,
                BorderBrush = palette.Danger,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 0, 0, 10),
                Visibility = Visibility.Collapsed,
                Child = _errorTb
            };
            stack.Children.Add(_errorBox);

            stack.Children.Add(UiControls.MakeText(confirmMode ? "Create Passphrase (min. 6 characters)" : "Backup Passphrase", 12, palette.TextSecondary, FontWeights.Medium));
            _pass1 = UiControls.MakePasswordBox(palette);
            _pass1.Margin = new Thickness(0, 5, 0, confirmMode ? 12 : 0);
            stack.Children.Add(_pass1);

            if (confirmMode)
            {
                stack.Children.Add(UiControls.MakeText("Confirm Passphrase", 12, palette.TextSecondary, FontWeights.Medium));
                _pass2 = UiControls.MakePasswordBox(palette);
                _pass2.Margin = new Thickness(0, 5, 0, 0);
                stack.Children.Add(_pass2);
            }

            Grid.SetRow(stack, 0);
            root.Children.Add(stack);

            var footer = new Border
            {
                BorderBrush = palette.BorderSubtle,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(20, 12, 20, 12)
            };
            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancelBtn = UiControls.MakeButton("Cancel", palette, ButtonVariant.Default, delegate { _window.DialogResult = false; ClosePage(); });
            cancelBtn.Margin = new Thickness(0, 0, 8, 0);
            btns.Children.Add(cancelBtn);

            RoutedEventHandler submit = delegate
            {
                string p1 = _pass1.Password ?? "";
                if (confirmMode)
                {
                    if (p1.Trim().Length < 6)
                    {
                        ShowError("Passphrase must be at least 6 characters.");
                        return;
                    }
                    string p2 = _pass2 != null ? (_pass2.Password ?? "") : "";
                    if (!string.Equals(p1, p2, StringComparison.Ordinal))
                    {
                        ShowError("Passphrases do not match.");
                        return;
                    }
                }
                else if (string.IsNullOrEmpty(p1))
                {
                    ShowError("Enter the backup passphrase.");
                    return;
                }
                Passphrase = p1;
                _window.DialogResult = true;
                ClosePage();
            };

            var okBtn = UiControls.MakeButton(confirmButtonText, palette, ButtonVariant.Primary, submit);
            btns.Children.Add(okBtn);
            footer.Child = btns;
            Grid.SetRow(footer, 1);
            root.Children.Add(footer);

            KeyEventHandler onEnter = delegate (object s, KeyEventArgs e)
            {
                if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    submit(s, new RoutedEventArgs());
                }
            };
            _pass1.KeyDown += onEnter;
            if (_pass2 != null) _pass2.KeyDown += onEnter;
            _window.Loaded += delegate { _pass1.Focus(); };
            _window.Content = root;
        }

        private void ShowError(string msg)
        {
            _errorTb.Text = msg;
            _errorBox.Visibility = Visibility.Visible;
            if (_window.IsLoaded) DialogHelpers.RefitToContent(_window);
        }

        private void ClosePage()
        {
            _window.Close();
        }

        public bool ShowDialog()
        {
            return _window.ShowDialog() == true;
        }
    }

    public sealed class SettingsDialog
    {
        private readonly Window _window;
        private readonly AccountService _service;
        private readonly Action<string, bool> _onNotify;
        private DashboardState _state;
        private ThemePalette _palette;
        private string _activeTab = "general";
        private string _backupTab = Providers.Codex;
        private string _installingToolId;
        private string _installStatusText;
        private bool _installStatusError;
        private string _settingsNotice;
        private bool _settingsNoticeError;
        private bool _closed;
        private readonly Window _hostWindow;
        private Action _embeddedClose;
        private Border _embedHost;
        private bool _checkedUpdatesInSettings;
        private UpdateStage _lastSettingsUpdateStage = UpdateStage.Idle;
        private TextBlock _settingsUpdateStatusTb;
        private ColumnDefinition _settingsUpdateFillCol;
        private ColumnDefinition _settingsUpdateRestCol;

        public SettingsDialog(
            Window owner,
            AccountService service,
            DashboardState state,
            ThemePalette palette,
            Action<string, bool> onNotify,
            string initialTab = null)
        {
            _hostWindow = owner;
            _service = service;
            _state = state;
            _palette = palette;
            _onNotify = onNotify;

            if (!string.IsNullOrEmpty(initialTab) &&
                (initialTab == "general" || initialTab == "tools" || initialTab == "backups"))
            {
                _activeTab = initialTab;
            }
            if (state != null && state.settings != null && state.settings.activeProvider == Providers.Grok)
                _backupTab = Providers.Grok;

            _window = DialogHelpers.CreateStyledDialog(owner, "Settings & Backups · Quota Desk", 640, 560, palette);
            _window.Closed += delegate
            {
                _closed = true;
                AppUpdater.StateChanged -= OnUpdaterStateChanged;
            };
            AppUpdater.StateChanged += OnUpdaterStateChanged;
            BuildLayout();
        }

        private void OnUpdaterStateChanged(UpdateState st)
        {
            if (_closed || st == null) return;
            var owner = OwnerWindow;
            if (owner == null) return;
            var op = owner.Dispatcher.BeginInvoke(new Action(delegate
            {
                if (_closed) return;
                if (st.Stage == UpdateStage.Checking || st.Stage == UpdateStage.Idle)
                    _checkedUpdatesInSettings = true;

                if (_activeTab != "general")
                {
                    _lastSettingsUpdateStage = st.Stage;
                    return;
                }

                if (st.Stage == UpdateStage.Downloading && _lastSettingsUpdateStage == UpdateStage.Downloading)
                {
                    string pctText = st.DownloadPercent >= 0 ? (" " + st.DownloadPercent + "%") : "…";
                    string ver = !string.IsNullOrEmpty(st.LatestVersion) ? (" v" + st.LatestVersion) : "";
                    if (_settingsUpdateStatusTb != null)
                        _settingsUpdateStatusTb.Text = "Downloading Quota Desk" + ver + "…" + pctText;
                    if (_settingsUpdateFillCol != null && _settingsUpdateRestCol != null)
                    {
                        int pct = st.DownloadPercent >= 0 ? Math.Max(2, Math.Min(100, st.DownloadPercent)) : 35;
                        _settingsUpdateFillCol.Width = new GridLength(pct, GridUnitType.Star);
                        _settingsUpdateRestCol.Width = new GridLength(Math.Max(0, 100 - pct), GridUnitType.Star);
                    }
                    return;
                }

                _lastSettingsUpdateStage = st.Stage;
                BuildLayout();
            }));
            GC.KeepAlive(op);
        }

        public void ShowDialog()
        {
            _window.ShowDialog();
        }

        public UIElement DetachForEmbedding(Action onClosed)
        {
            _embeddedClose = delegate
            {
                _closed = true;
                AppUpdater.StateChanged -= OnUpdaterStateChanged;
                if (onClosed != null) onClosed();
            };
            var content = _window.Content as UIElement;
            _window.Content = null;
            _embedHost = new Border { Background = _palette.BgSurface };
            _embedHost.Child = content;
            return _embedHost;
        }

        public void CloseFromHost()
        {
            ClosePage();
        }

        private void ClosePage()
        {
            if (_embeddedClose != null)
            {
                var cb = _embeddedClose;
                _embeddedClose = null;
                cb();
                return;
            }
            if (_closed) return;
            _window.Close();
        }

        private Window OwnerWindow
        {
            get { return _hostWindow != null ? _hostWindow : _window; }
        }

        private void SetPageRoot(UIElement root)
        {
            if (_embedHost != null) _embedHost.Child = root;
            else _window.Content = root;
        }

        private void RefreshStateAndRender()
        {
            _state = _service.GetDashboardState();
            string pref = (_state != null && _state.settings != null) ? _state.settings.theme : "dark";
            _palette = ThemePalette.ForPreference(pref);
            if (_embedHost != null)
            {
                _embedHost.Background = _palette.BgSurface;
            }
            else
            {
                _window.Background = _palette.BgSurface;
                _window.Foreground = _palette.TextPrimary;
                UiControls.ApplyModernScrollBars(_window, _palette);
                ThemePalette.ApplyWindowTitleBarTheme(_window, _palette.IsDark);
            }
            BuildLayout();
        }

        private async void HandleInstallTool(string toolId, string displayName)
        {
            if (!string.IsNullOrEmpty(_installingToolId) || _closed) return;
            _installingToolId = toolId;
            _installStatusError = false;
            _installStatusText = "Starting official " + displayName + " installer…";
            BuildLayout();

            try
            {
                var res = await CliInstaller.InstallAsync(toolId, delegate (string line)
                {
                    var op = _window.Dispatcher.BeginInvoke(new Action(delegate
                    {
                        if (_closed || _installingToolId != toolId) return;
                        _installStatusText = line;
                        BuildLayout();
                    }));
                    GC.KeepAlive(op);
                });

                _installingToolId = null;
                if (res.Success)
                {
                    _installStatusError = false;
                    _installStatusText = "Installed " + displayName + " (" + (res.BinaryInfo != null && !string.IsNullOrEmpty(res.BinaryInfo.version) ? res.BinaryInfo.version : "ready") + ").";
                    _service.NotifyEnvironmentChanged();
                    _onNotify("Installed " + displayName + "!", false);
                    if (!_closed) RefreshStateAndRender();
                }
                else
                {
                    _installStatusError = true;
                    _installStatusText = res.Error ?? ("Failed to install " + displayName + ".");
                    _onNotify(_installStatusText, true);
                    if (!_closed) RefreshStateAndRender();
                }
            }
            catch (Exception ex)
            {
                _installingToolId = null;
                _installStatusError = true;
                _installStatusText = ex.Message;
                _onNotify("Install failed: " + ex.Message, true);
                if (!_closed) RefreshStateAndRender();
            }
        }

        private void HandleExportPortableVault()
        {
            int count = _state != null && _state.accounts != null ? _state.accounts.Count : 0;
            if (count == 0)
            {
                ShowSettingsNotice("Add at least one account before exporting a backup.", true);
                return;
            }

            var passDlg = new PassphraseDialog(
                OwnerWindow, _palette,
                "Export Encrypted Vault · Quota Desk",
                "Choose a strong passphrase to encrypt all " + count + " accounts and OAuth tokens with AES-256 so you can safely transfer them to another PC.",
                "Choose File & Export",
                true);
            if (!passDlg.ShowDialog()) return;

            var saveDlg = new SaveFileDialog
            {
                Title = "Export Encrypted Quota Desk Vault",
                FileName = "usage-checker-" + DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".ucbackup",
                DefaultExt = ".ucbackup",
                Filter = "Quota Desk Encrypted Backup (*.ucbackup)|*.ucbackup|All Files (*.*)|*.*"
            };
            if (saveDlg.ShowDialog(OwnerWindow) != true) return;

            try
            {
                var res = _service.ExportPortableBackup(saveDlg.FileName, passDlg.Passphrase);
                ShowSettingsNotice(string.Format(
                    "Exported {0} accounts ({1} encrypted tokens) to {2}.",
                    res.AccountCount, res.TokenCount, System.IO.Path.GetFileName(res.FilePath)), false);
            }
            catch (Exception ex)
            {
                ShowSettingsNotice(ex.Message, true);
            }
        }

        private void HandleImportPortableVault()
        {
            var openDlg = new OpenFileDialog
            {
                Title = "Import Encrypted Quota Desk Vault",
                DefaultExt = ".ucbackup",
                Filter = "Quota Desk Encrypted Backup (*.ucbackup)|*.ucbackup|All Files (*.*)|*.*"
            };
            if (openDlg.ShowDialog(OwnerWindow) != true) return;

            var passDlg = new PassphraseDialog(
                OwnerWindow, _palette,
                "Import Encrypted Vault · Quota Desk",
                "Enter the passphrase used when exporting \"" + System.IO.Path.GetFileName(openDlg.FileName) + "\". Accounts will be merged and re-encrypted into this PC's Windows DPAPI vault.",
                "Unlock & Import",
                false);
            if (!passDlg.ShowDialog()) return;

            try
            {
                var res = _service.ImportPortableBackup(openDlg.FileName, passDlg.Passphrase);
                int total = res.AddedCount + res.UpdatedCount;
                ShowSettingsNotice(string.Format(
                    "Imported {0} account(s) ({1} added, {2} updated, {3} tokens secured locally).",
                    total, res.AddedCount, res.UpdatedCount, res.RestoredTokens), false);
                RefreshStateAndRender();
            }
            catch (Exception ex)
            {
                ShowSettingsNotice(ex.Message, true);
            }
        }

        private void BuildLayout()
        {
            bool hideEmails = _state == null || _state.settings == null || !_state.settings.hideEmails.HasValue || _state.settings.hideEmails.Value;
            int totalBackups = (_state.backups != null ? _state.backups.Count : 0) +
                (_state.grokBackups != null ? _state.grokBackups.Count : 0);

            var root = new Grid { Background = _palette.BgSurface };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var tabBarWrap = new Border
            {
                Padding = new Thickness(20, 16, 20, 12),
                BorderBrush = _palette.BorderSubtle,
                BorderThickness = new Thickness(0, 0, 0, 1)
            };
            string[] tabKeys = new[] { "general", "tools", "backups" };
            string[] tabLabels = new[]
            {
                "General",
                "Tools & CLIs",
                totalBackups > 0 ? string.Format("Backups ({0})", totalBackups) : "Backups"
            };
            int activeIdx = Math.Max(0, Array.IndexOf(tabKeys, _activeTab));
            var topSeg = UiControls.MakeSegmentedSwitch(tabLabels, activeIdx, _palette, delegate (int idx)
            {
                _activeTab = tabKeys[idx];
                BuildLayout();
            }, false, true);
            tabBarWrap.Child = topSeg;
            Grid.SetRow(tabBarWrap, 0);
            root.Children.Add(tabBarWrap);

            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            var body = new StackPanel { Margin = new Thickness(20, 16, 20, 16) };

            if (_activeTab == "tools")
            {
                BuildToolsTab(body);
            }
            else if (_activeTab == "backups")
            {
                BuildBackupsTab(body, hideEmails);
            }
            else
            {
                BuildGeneralTab(body, hideEmails);
            }

            if (!string.IsNullOrEmpty(_settingsNotice))
            {
                var noticeTb = UiControls.MakeText(_settingsNotice, 12.5, _settingsNoticeError ? _palette.Danger : _palette.Accent);
                noticeTb.TextWrapping = TextWrapping.Wrap;
                var notice = new Border
                {
                    Background = _settingsNoticeError ? _palette.DangerSoft : _palette.AccentBg,
                    BorderBrush = _settingsNoticeError ? _palette.Danger : _palette.AccentBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(12, 8, 12, 8),
                    Margin = new Thickness(0, 0, 0, 14),
                    Child = noticeTb
                };
                body.Children.Insert(0, notice);
            }

            scroll.Content = body;
            Grid.SetRow(scroll, 1);
            root.Children.Add(scroll);

            var footer = new Border
            {
                BorderBrush = _palette.BorderSubtle,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(20, 12, 20, 12)
            };
            var doneBtn = UiControls.MakeButton("Done", _palette, ButtonVariant.Primary, delegate { ClosePage(); });
            doneBtn.MinWidth = 76;
            doneBtn.HorizontalAlignment = HorizontalAlignment.Right;
            footer.Child = doneBtn;
            Grid.SetRow(footer, 2);
            root.Children.Add(footer);

            SetPageRoot(root);
            if (_embedHost == null && _window.IsLoaded) DialogHelpers.RefitToContent(_window);
        }

        private void ShowSettingsNotice(string message, bool isError)
        {
            _settingsNotice = message;
            _settingsNoticeError = isError;
            if (!_closed) BuildLayout();
        }

        private void AddChoiceRow(StackPanel stack, string title, string description, UIElement control, Thickness margin)
        {
            var block = new StackPanel { Margin = margin };
            block.Children.Add(UiControls.MakeText(title, 13, _palette.TextPrimary, FontWeights.SemiBold));
            var desc = UiControls.MakeText(description, 12, _palette.TextSecondary);
            desc.TextWrapping = TextWrapping.Wrap;
            desc.Margin = new Thickness(0, 2, 0, 8);
            block.Children.Add(desc);
            if (control != null)
            {
                control.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
                block.Children.Add(control);
            }
            stack.Children.Add(block);
        }

        private void BuildGeneralTab(StackPanel stack, bool hideEmails)
        {
            stack.Children.Add(UiControls.MakeText("LOOK AND PRIVACY", 11, _palette.TextMuted, FontWeights.SemiBold));

            bool sysDark = ThemePalette.SystemPrefersDark();
            int themeIdx = _state.settings.theme == "light" ? 1 : (_state.settings.theme == "system" ? 2 : 0);
            var themeSeg = UiControls.MakeSegmentedSwitch(
                new[] { "Dark", "Light", sysDark ? "System (Dark)" : "System (Light)" },
                themeIdx, _palette, delegate (int idx)
                {
                    string next = idx == 1 ? "light" : (idx == 2 ? "system" : "dark");
                    _service.UpdateSettings(s => s.theme = next);
                    RefreshStateAndRender();
                });
            AddChoiceRow(stack, "Theme", "Dark, light, or match Windows.", themeSeg, new Thickness(0, 12, 0, 14));

            int pctIdx = _state.settings.percentDisplay == "used" ? 1 : 0;
            var pctSeg = UiControls.MakeSegmentedSwitch(
                new[] { "% Remaining", "% Used" },
                pctIdx, _palette, delegate (int idx)
                {
                    _service.UpdateSettings(s => s.percentDisplay = (idx == 1 ? "used" : "remaining"));
                    RefreshStateAndRender();
                });
            AddChoiceRow(stack, "Quota numbers", "Show how much is left, or how much is used.", pctSeg, new Thickness(0, 0, 0, 14));

            var privSeg = UiControls.MakeSegmentedSwitch(
                new[] { "Hidden", "Visible" },
                hideEmails ? 0 : 1, _palette, delegate (int idx)
                {
                    _service.UpdateSettings(s => s.hideEmails = (idx == 0));
                    RefreshStateAndRender();
                });
            AddChoiceRow(stack, "Email addresses", "Hide them on screen.", privSeg, new Thickness(0, 0, 0, 14));

            int[] arValues = new[] { 0, 5, 15, 30 };
            int arIdx = Math.Max(0, Array.IndexOf(arValues, _state.settings.autoRefreshMins));
            var arSeg = UiControls.MakeSegmentedSwitch(
                new[] { "Off", "5m", "15m", "30m" },
                arIdx, _palette, delegate (int idx)
                {
                    _service.UpdateSettings(s => s.autoRefreshMins = arValues[idx]);
                    RefreshStateAndRender();
                });
            AddChoiceRow(stack, "Auto-refresh", "Update quotas while this app is open. Pauses when minimized.", arSeg, new Thickness(0, 0, 0, 16));

            AddDivider(stack);

            stack.Children.Add(UiControls.MakeText("SAVED LOGINS", 11, _palette.TextMuted, FontWeights.SemiBold));
            var secBox = new Border
            {
                Background = _palette.BgSubtle,
                BorderBrush = _palette.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 12, 14, 12),
                Margin = new Thickness(0, 10, 0, 0)
            };
            var secStack = new StackPanel();
            secStack.Children.Add(UiControls.MakeText(
                _state.encryptionAvailable ? "Logins are encrypted on this PC" : "Encryption is unavailable",
                13, _state.encryptionAvailable ? _palette.Accent : _palette.Danger, FontWeights.SemiBold));
            var secDesc = UiControls.MakeText(
                "Codex and Grok sign-ins stay on this computer. They are only unlocked while signing in or refreshing.",
                12, _palette.TextSecondary);
            secDesc.TextWrapping = TextWrapping.Wrap;
            secDesc.Margin = new Thickness(0, 5, 0, 0);
            secStack.Children.Add(secDesc);
            secBox.Child = secStack;
            stack.Children.Add(secBox);

            stack.Children.Add(BuildUpdatesSection());
        }

        private StackPanel BuildUpdatesSection()
        {
            _settingsUpdateStatusTb = null;
            _settingsUpdateFillCol = null;
            _settingsUpdateRestCol = null;

            var wrap = new StackPanel { Margin = new Thickness(0, 16, 0, 0) };
            var hdr = UiControls.MakeText("UPDATES", 11, _palette.TextMuted, FontWeights.SemiBold);
            hdr.Margin = new Thickness(0, 0, 0, 10);
            wrap.Children.Add(hdr);

            var st = AppUpdater.GetCurrentState();
            _lastSettingsUpdateStage = st.Stage;
            string ver = !string.IsNullOrEmpty(st.LatestVersion) ? (" v" + st.LatestVersion) : "";

            string statusText;
            SolidColorBrush statusColor = _palette.TextSecondary;
            if (st.Stage == UpdateStage.Checking)
            {
                statusText = "Checking GitHub for a newer release…";
            }
            else if (st.Stage == UpdateStage.Available)
            {
                statusText = "Update" + ver + " is available to download.";
                statusColor = _palette.Info;
            }
            else if (st.Stage == UpdateStage.Downloading)
            {
                string pctText = st.DownloadPercent >= 0 ? (" " + st.DownloadPercent + "%") : "…";
                statusText = "Downloading Quota Desk" + ver + "…" + pctText;
                statusColor = _palette.Info;
            }
            else if (st.Stage == UpdateStage.Installing)
            {
                statusText = "Installing Quota Desk" + ver + " in the background…";
                statusColor = _palette.Accent;
            }
            else if (st.Stage == UpdateStage.ReadyToRestart)
            {
                statusText = "Quota Desk" + ver + " is installed. Restart to open the new app.";
                statusColor = _palette.Accent;
            }
            else if (st.Stage == UpdateStage.Error)
            {
                statusText = !string.IsNullOrEmpty(st.ErrorMessage) ? ("Update failed: " + st.ErrorMessage) : "Update failed.";
                statusColor = _palette.Danger;
            }
            else
            {
                statusText = _checkedUpdatesInSettings
                    ? "You are on the latest version."
                    : "Automatically checks GitHub Releases on launch.";
            }

            var box = new Border
            {
                Background = _palette.BgSubtle,
                BorderBrush = st.Stage == UpdateStage.ReadyToRestart ? _palette.AccentBorder : _palette.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 12, 14, 12)
            };

            var boxStack = new StackPanel();
            var topDock = new DockPanel { LastChildFill = true };

            var btnWrap = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            Button actionBtn = null;
            if (st.Stage == UpdateStage.Available)
            {
                actionBtn = UiControls.MakeButton("Download update", _palette, ButtonVariant.Primary, delegate
                {
                    var ignored = AppUpdater.DownloadAndInstallAsync();
                    GC.KeepAlive(ignored);
                }, true);
            }
            else if (st.Stage == UpdateStage.Downloading)
            {
                actionBtn = UiControls.MakeButton("Downloading…", _palette, ButtonVariant.Default, delegate { }, true);
                actionBtn.IsEnabled = false;
            }
            else if (st.Stage == UpdateStage.Installing)
            {
                actionBtn = UiControls.MakeButton("Installing…", _palette, ButtonVariant.Default, delegate { }, true);
                actionBtn.IsEnabled = false;
            }
            else if (st.Stage == UpdateStage.ReadyToRestart)
            {
                actionBtn = UiControls.MakeButton("Restart to update", _palette, ButtonVariant.Primary, delegate
                {
                    try
                    {
                        AppUpdater.RestartToUpdate();
                        Application.Current.Shutdown();
                    }
                    catch (Exception ex)
                    {
                        ShowSettingsNotice(ex.Message, true);
                    }
                }, true);
            }
            else if (st.Stage == UpdateStage.Checking)
            {
                actionBtn = UiControls.MakeButton("Checking…", _palette, ButtonVariant.Default, delegate { }, true);
                actionBtn.IsEnabled = false;
            }
            else if (st.Stage == UpdateStage.Error)
            {
                actionBtn = UiControls.MakeButton("Retry update", _palette, ButtonVariant.Danger, delegate
                {
                    if (!string.IsNullOrEmpty(st.AssetUrl))
                    {
                        var ignored = AppUpdater.DownloadAndInstallAsync();
                        GC.KeepAlive(ignored);
                    }
                    else
                    {
                        var ignored = AppUpdater.CheckForUpdatesAsync(true);
                        GC.KeepAlive(ignored);
                    }
                }, true);
            }
            else
            {
                actionBtn = UiControls.MakeButton("Check for updates", _palette, ButtonVariant.Default, delegate
                {
                    _checkedUpdatesInSettings = true;
                    var ignored = AppUpdater.CheckForUpdatesAsync(true);
                    GC.KeepAlive(ignored);
                }, true);
            }

            if (actionBtn != null)
            {
                actionBtn.Margin = new Thickness(8, 2, 0, 2);
                btnWrap.Children.Add(actionBtn);
            }
            DockPanel.SetDock(btnWrap, Dock.Right);
            topDock.Children.Add(btnWrap);

            var infoStack = new StackPanel();
            infoStack.Children.Add(UiControls.MakeText("Quota Desk v" + AppRelease.Version, 13, _palette.TextPrimary, FontWeights.SemiBold));
            _settingsUpdateStatusTb = UiControls.MakeText(statusText, 12, statusColor);
            _settingsUpdateStatusTb.TextWrapping = TextWrapping.Wrap;
            _settingsUpdateStatusTb.Margin = new Thickness(0, 4, 0, 0);
            infoStack.Children.Add(_settingsUpdateStatusTb);
            topDock.Children.Add(infoStack);

            boxStack.Children.Add(topDock);

            if (st.Stage == UpdateStage.Downloading || st.Stage == UpdateStage.Installing)
            {
                int pct = st.Stage == UpdateStage.Installing
                    ? 100
                    : (st.DownloadPercent >= 0 ? Math.Max(2, Math.Min(100, st.DownloadPercent)) : 35);
                var track = new Border
                {
                    Height = 4,
                    CornerRadius = new CornerRadius(2),
                    Background = _palette.BgApp,
                    Margin = new Thickness(0, 10, 0, 0)
                };
                var barGrid = new Grid();
                _settingsUpdateFillCol = new ColumnDefinition { Width = new GridLength(pct, GridUnitType.Star) };
                _settingsUpdateRestCol = new ColumnDefinition { Width = new GridLength(Math.Max(0, 100 - pct), GridUnitType.Star) };
                barGrid.ColumnDefinitions.Add(_settingsUpdateFillCol);
                barGrid.ColumnDefinitions.Add(_settingsUpdateRestCol);
                var fill = new Border
                {
                    Background = st.Stage == UpdateStage.Installing ? _palette.Accent : _palette.Info,
                    CornerRadius = new CornerRadius(2)
                };
                Grid.SetColumn(fill, 0);
                barGrid.Children.Add(fill);
                track.Child = barGrid;
                boxStack.Children.Add(track);
            }

            box.Child = boxStack;
            wrap.Children.Add(box);
            return wrap;
        }

        private void BuildToolsTab(StackPanel stack)
        {
            var topHdr = new DockPanel();
            var rescanBtn = UiControls.MakeContentButton(
                UiControls.MakeIconLabel(Icons.Refresh(_palette.TextSecondary, 11.5), "Re-scan", _palette.TextSecondary, 11.5, FontWeights.Medium),
                _palette, ButtonVariant.Ghost, delegate
                {
                    _service.NotifyEnvironmentChanged();
                    RefreshStateAndRender();
                }, true, "Re-detect installed CLIs");
            rescanBtn.IsEnabled = string.IsNullOrEmpty(_installingToolId);
            DockPanel.SetDock(rescanBtn, Dock.Right);
            topHdr.Children.Add(rescanBtn);
            topHdr.Children.Add(UiControls.MakeText("APPS THIS USES", 11, _palette.TextMuted, FontWeights.SemiBold));
            stack.Children.Add(topHdr);

            var hint = UiControls.MakeText(
                "These apps sign you in, read quotas, and open a separate Cursor window per account.",
                12, _palette.TextSecondary);
            hint.TextWrapping = TextWrapping.Wrap;
            hint.Margin = new Thickness(0, 4, 0, 12);
            stack.Children.Add(hint);

            stack.Children.Add(MakeToolRow(
                "codex",
                "Codex",
                _state.codexBinary,
                _state.settings.customCodexPath,
                "Select codex.exe or codex.cmd",
                "Codex Executable (*.exe;*.cmd;*.js)|*.exe;*.cmd;*.js|All Files (*.*)|*.*",
                delegate (string p) { _service.UpdateSettings(s => s.customCodexPath = p); }));

            stack.Children.Add(MakeToolRow(
                "grok",
                "Grok",
                _state.grokBinary,
                _state.settings.customGrokPath,
                "Select grok.exe",
                "Grok Executable (*.exe;*.cmd)|*.exe;*.cmd|All Files (*.*)|*.*",
                delegate (string p) { _service.UpdateSettings(s => s.customGrokPath = p); }));

            stack.Children.Add(MakeToolRow(
                "cursor",
                "Cursor",
                _state.cursorBinary,
                _state.settings.customCursorPath,
                "Select Cursor.exe or cursor.cmd",
                "Cursor Executable (*.exe;*.cmd)|*.exe;*.cmd|All Files (*.*)|*.*",
                delegate (string p) { _service.UpdateSettings(s => s.customCursorPath = p); }));

            stack.Children.Add(MakeToolRow(
                "claude",
                "Claude",
                _state.claudeBinary,
                _state.settings.customClaudePath,
                "Select claude.exe",
                "Claude Executable (*.exe)|*.exe|All Files (*.*)|*.*",
                delegate (string p) { _service.UpdateSettings(s => s.customClaudePath = p); }));

            stack.Children.Add(MakeToolRow(
                "antigravity",
                "Antigravity",
                _state.antigravityBinary,
                _state.settings.customAntigravityPath,
                "Select agy.exe or Antigravity.exe",
                "Antigravity Executable (*.exe;*.cmd)|*.exe;*.cmd|All Files (*.*)|*.*",
                delegate (string p) { _service.UpdateSettings(s => s.customAntigravityPath = p); }));

            if (!string.IsNullOrEmpty(_installStatusText))
            {
                var statusBox = new Border
                {
                    Background = _installStatusError ? _palette.DangerSoft : _palette.BgSubtle,
                    BorderBrush = _installStatusError ? _palette.Danger : _palette.BorderSubtle,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(12, 8, 12, 8),
                    Margin = new Thickness(0, 4, 0, 0)
                };
                var stTb = UiControls.MakeText(
                    _installStatusText, 11.5,
                    _installStatusError ? _palette.Danger : _palette.TextSecondary,
                    null, true, false);
                stTb.TextWrapping = TextWrapping.Wrap;
                statusBox.Child = stTb;
                stack.Children.Add(statusBox);
            }
        }

        private Border MakeToolRow(
            string toolId,
            string title,
            CodexBinaryInfo info,
            string customPath,
            string dialogTitle,
            string filter,
            Action<string> onUpdatePath)
        {
            bool found = info != null && info.found;
            var spec = CliInstaller.GetSpec(toolId);
            bool isInstallingThis = string.Equals(_installingToolId, toolId, StringComparison.OrdinalIgnoreCase);
            bool anyInstalling = !string.IsNullOrEmpty(_installingToolId);

            var card = new Border
            {
                Background = _palette.BgSubtle,
                BorderBrush = _palette.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(13, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 9)
            };

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var left = new StackPanel
            {
                Margin = new Thickness(0, 0, 0, 8),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center
            };
            var l1 = new DockPanel { LastChildFill = true };
            var badge = UiControls.MakePill(
                found ? (info.version ?? "Detected") : (isInstallingThis ? "Installing…" : "Not found"),
                found ? _palette.AccentBg : (isInstallingThis ? _palette.InfoSoft : _palette.DangerSoft),
                found ? _palette.Accent : (isInstallingThis ? _palette.Info : _palette.Danger),
                null, 10.5);
            badge.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(badge, Dock.Right);
            l1.Children.Add(badge);
            var titleTb = UiControls.MakeText(title, 12.5, _palette.TextPrimary, FontWeights.SemiBold, false, true);
            titleTb.VerticalAlignment = VerticalAlignment.Center;
            l1.Children.Add(titleTb);
            left.Children.Add(l1);

            string sub = found ? info.path : (info != null ? info.error : "Not detected");
            var subTb = UiControls.MakeText(sub, 11, _palette.TextMuted, null, found, true);
            subTb.HorizontalAlignment = HorizontalAlignment.Left;
            subTb.Margin = new Thickness(0, 4, 0, 0);
            subTb.ToolTip = sub;
            left.Children.Add(subTb);

            Grid.SetRow(left, 0);
            grid.Children.Add(left);

            var btns = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (!found && spec != null)
            {
                if (spec.SupportsOneClickInstall)
                {
                    var instBtn = UiControls.MakeButton(
                        isInstallingThis ? "Installing…" : "Install",
                        _palette, ButtonVariant.Primary,
                        delegate { HandleInstallTool(toolId, spec.DisplayName); },
                        true, "Install via official script: " + spec.PowerShellCommand);
                    instBtn.MinWidth = 72;
                    instBtn.IsEnabled = !anyInstalling;
                    instBtn.Margin = new Thickness(0, 0, 6, 2);
                    btns.Children.Add(instBtn);
                }
                else if (!string.IsNullOrEmpty(spec.DownloadPageUrl))
                {
                    var dlBtn = UiControls.MakeButton(
                        "Download",
                        _palette, ButtonVariant.SoftAccent,
                        delegate { DialogHelpers.OpenExternalUrl(spec.DownloadPageUrl); },
                        true, "Open " + spec.DownloadPageUrl);
                    dlBtn.MinWidth = 76;
                    dlBtn.Margin = new Thickness(0, 0, 6, 2);
                    btns.Children.Add(dlBtn);
                }
            }
            if (!string.IsNullOrWhiteSpace(customPath))
            {
                var rst = UiControls.MakeButton("Reset", _palette, ButtonVariant.Ghost, delegate
                {
                    onUpdatePath("");
                    _onNotify("Reset " + title + " to auto-detect.", false);
                    RefreshStateAndRender();
                }, true);
                rst.IsEnabled = !anyInstalling;
                rst.Margin = new Thickness(0, 0, 4, 2);
                btns.Children.Add(rst);
            }
            var chooseBtn = UiControls.MakeButton("Choose…", _palette, ButtonVariant.Default, delegate
            {
                var dlg = new OpenFileDialog { Title = dialogTitle, Filter = filter };
                if (dlg.ShowDialog(OwnerWindow) == true)
                {
                    onUpdatePath(dlg.FileName);
                    _onNotify("Updated " + title + " path.", false);
                    RefreshStateAndRender();
                }
            }, true);
            chooseBtn.MinWidth = 76;
            chooseBtn.IsEnabled = !anyInstalling;
            chooseBtn.Margin = new Thickness(0, 0, 0, 2);
            btns.Children.Add(chooseBtn);

            Grid.SetRow(btns, 1);
            grid.Children.Add(btns);

            card.Child = grid;
            return card;
        }

        private void BuildBackupsTab(StackPanel stack, bool hideEmails)
        {
            int accCount = _state != null && _state.accounts != null ? _state.accounts.Count : 0;

            stack.Children.Add(UiControls.MakeText("MOVE TO ANOTHER PC", 11, _palette.TextMuted, FontWeights.SemiBold));
            var transferCard = new Border
            {
                Background = _palette.BgSubtle,
                BorderBrush = _palette.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 12, 14, 12),
                Margin = new Thickness(0, 8, 0, 16)
            };
            var trStack = new StackPanel();
            var trTop = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            trTop.Children.Add(UiControls.MakeText("All accounts in one file", 13, _palette.TextPrimary, FontWeights.SemiBold));
            trStack.Children.Add(trTop);

            var trDesc = UiControls.MakeText(
                "Saves every account into one password-protected file. Open that file on the new PC and use the same password.",
                12, _palette.TextSecondary);
            trDesc.TextWrapping = TextWrapping.Wrap;
            trDesc.Margin = new Thickness(0, 5, 0, 12);
            trStack.Children.Add(trDesc);

            var trBtns = new StackPanel { Orientation = Orientation.Horizontal };
            var expBtn = UiControls.MakeButton("Export…", _palette, ButtonVariant.Primary, delegate { HandleExportPortableVault(); }, true);
            expBtn.IsEnabled = accCount > 0;
            expBtn.Margin = new Thickness(0, 0, 8, 0);
            trBtns.Children.Add(expBtn);

            var impBtn = UiControls.MakeButton("Import…", _palette, ButtonVariant.Default, delegate { HandleImportPortableVault(); }, true);
            trBtns.Children.Add(impBtn);
            trStack.Children.Add(trBtns);

            transferCard.Child = trStack;
            stack.Children.Add(transferCard);

            AddDivider(stack);

            int cCount = _state.backups != null ? _state.backups.Count : 0;
            int gCount = _state.grokBackups != null ? _state.grokBackups.Count : 0;

            stack.Children.Add(UiControls.MakeText("LOGIN BACKUPS", 11, _palette.TextMuted, FontWeights.SemiBold));
            var hint = UiControls.MakeText(
                "A backup is saved before each Switch.",
                12, _palette.TextSecondary);
            hint.Margin = new Thickness(0, 4, 0, 12);
            stack.Children.Add(hint);

            var subSeg = UiControls.MakeSegmentedSwitch(
                new[] { string.Format("Codex · {0}", cCount), string.Format("Grok · {0}", gCount) },
                _backupTab == Providers.Grok ? 1 : 0,
                _palette,
                delegate (int idx)
                {
                    _backupTab = idx == 1 ? Providers.Grok : Providers.Codex;
                    BuildLayout();
                }, false, true);
            subSeg.Margin = new Thickness(0, 0, 0, 14);
            stack.Children.Add(subSeg);

            bool isGrok = _backupTab == Providers.Grok;
            var list = isGrok ? _state.grokBackups : _state.backups;
            string authPathLabel = isGrok ? "~/.grok/auth.json" : "~/.codex/auth.json";

            if (list == null || list.Count == 0)
            {
                var emptyBox = new Border
                {
                    Background = _palette.BgSubtle,
                    BorderBrush = _palette.BorderSubtle,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(16, 18, 16, 18)
                };
                var empty = UiControls.MakeText(
                    "No backups yet for " + authPathLabel + ". A backup of your current login is saved automatically the first time you click Switch.",
                    12.5, _palette.TextSecondary);
                empty.TextWrapping = TextWrapping.Wrap;
                emptyBox.Child = empty;
                stack.Children.Add(emptyBox);
                return;
            }

            var epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            foreach (var backup in list)
            {
                var bItem = backup;
                var row = new Border
                {
                    Background = _palette.BgSubtle,
                    BorderBrush = _palette.BorderSubtle,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(12, 9, 12, 9),
                    Margin = new Thickness(0, 0, 0, 8)
                };
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
                var line1 = new DockPanel();
                string bEmail = hideEmails ? Scoring.MaskEmail(bItem.email) : (bItem.email ?? "Unknown account");
                var pill = UiControls.MakePill(bItem.reason ?? "backup", _palette.BgSurface, _palette.TextSecondary, null, 10.5);
                pill.Margin = new Thickness(8, 0, 0, 0);
                DockPanel.SetDock(pill, Dock.Right);
                line1.Children.Add(pill);
                var emailTb = UiControls.MakeText(bEmail, 12.5, _palette.TextPrimary, FontWeights.SemiBold, false, true);
                emailTb.VerticalAlignment = VerticalAlignment.Center;
                emailTb.ToolTip = bEmail;
                line1.Children.Add(emailTb);
                info.Children.Add(line1);

                string ts = epoch.AddMilliseconds(bItem.createdAt).ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
                var tsTb = UiControls.MakeText(ts, 11, _palette.TextMuted);
                tsTb.HorizontalAlignment = HorizontalAlignment.Left;
                tsTb.Margin = new Thickness(0, 3, 0, 0);
                info.Children.Add(tsTb);
                Grid.SetColumn(info, 0);
                grid.Children.Add(info);

                var restBtn = UiControls.MakeButton("Restore", _palette, ButtonVariant.Default, delegate
                {
                    try
                    {
                        _service.RestoreBackup(bItem.filename, isGrok ? Providers.Grok : Providers.Codex);
                        ShowSettingsNotice("Restored " + authPathLabel + " from backup.", false);
                        RefreshStateAndRender();
                    }
                    catch (Exception ex) { ShowSettingsNotice(ex.Message, true); }
                }, true);
                restBtn.MinWidth = 76;
                Grid.SetColumn(restBtn, 1);
                grid.Children.Add(restBtn);

                row.Child = grid;
                stack.Children.Add(row);
            }
        }

        private void AddDivider(StackPanel stack)
        {
            stack.Children.Add(new Border
            {
                BorderBrush = _palette.BorderSubtle,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Margin = new Thickness(0, 0, 0, 14)
            });
        }
    }
}

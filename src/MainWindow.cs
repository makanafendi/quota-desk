using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace CodexUsage
{
    public sealed class MainWindow : Window
    {
        private readonly AccountService _service;
        private readonly bool _skipInitialRefresh;
        private DashboardState _state;
        private ThemePalette _palette;
        private string _switchingId;

        private readonly DispatcherTimer _clockTimer;
        private readonly DispatcherTimer _autoRefreshTimer;
        private readonly List<Action<long>> _countdownUpdaters = new List<Action<long>>();
        private readonly HashSet<string> _autoRefreshedResets = new HashSet<string>();
        private readonly Grid _rootGrid;
        private readonly Border _headerBorder;
        private readonly ScrollViewer _mainScroll;
        private readonly StackPanel _mainContent;
        private readonly StackPanel _toastHost;
        private readonly Grid _pageLayer;
        private Grid _pageGrid;
        private Border _pageBar;
        private Action _requestPageClose;
        private bool _syncingAntigravity;
        private long _lastActivatedCheckMs;
        private bool _updateCheckStarted;
        private bool _updateBannerDismissed;
        private bool _updateNotified;
        private UpdateStage _lastRenderedUpdateStage = UpdateStage.Idle;
        private TextBlock _updateHeaderText;
        private TextBlock _updateBannerTitle;
        private ColumnDefinition _updateProgressFillCol;
        private ColumnDefinition _updateProgressRestCol;
        private readonly Dictionary<string, ControlTemplate> _providerTabTemplates = new Dictionary<string, ControlTemplate>();
        private DashboardState _pendingRenderState;
        private bool _renderScheduled;
        private string _lastLayoutKey;

        private sealed class ResponsiveLayout
        {
            public double Width;
            public bool HeaderTwoRow;
            public bool CompactTabs;
            public bool StripStacked;
            public bool ListStacked;
            public int CardCols;
            public string Key;
        }

        public MainWindow(AccountService service, bool skipInitialRefresh = false)
        {
            _service = service;
            _skipInitialRefresh = skipInitialRefresh;
            _palette = ThemePalette.ForPreference("dark");

            Title = "Quota Desk";
            Width = 1000;
            Height = 620;
            MinWidth = 520;
            MinHeight = 460;
            ResizeMode = ResizeMode.CanResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ApplySavedWindowBounds();
            FontFamily = UiControls.UiFont;
            Background = _palette.BgApp;
            Foreground = _palette.TextPrimary;
            UiControls.ApplyModernScrollBars(this, _palette);

            _rootGrid = new Grid { Background = _palette.BgApp };
            _rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            _headerBorder = new Border
            {
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(18, 10, 18, 10)
            };
            Grid.SetRow(_headerBorder, 0);
            _rootGrid.Children.Add(_headerBorder);

            _mainScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            _mainContent = new StackPanel
            {
                MaxWidth = 1240,
                Margin = new Thickness(18, 14, 18, 16)
            };
            _mainScroll.Content = _mainContent;
            Grid.SetRow(_mainScroll, 1);
            _rootGrid.Children.Add(_mainScroll);

            _toastHost = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 20, 20),
                IsHitTestVisible = true
            };
            Grid.SetRowSpan(_toastHost, 2);

            _pageLayer = new Grid { Background = _palette.BgApp, Visibility = Visibility.Collapsed };
            Grid.SetRowSpan(_pageLayer, 2);
            _rootGrid.Children.Add(_pageLayer);
            _rootGrid.Children.Add(_toastHost);

            Content = _rootGrid;

            _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            _clockTimer.Tick += delegate
            {
                if (WindowState == WindowState.Minimized) return;
                long nowMs = JsonUtil.UnixNowMs();
                foreach (var updater in _countdownUpdaters)
                {
                    updater(nowMs);
                }
                UpdateClockCadence();
                CheckDueResetsForAutoRefresh(nowMs);
            };

            _autoRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(15) };
            _autoRefreshTimer.Tick += delegate
            {
                if (WindowState == WindowState.Minimized || _state == null || _state.accounts == null || _state.accounts.Count == 0)
                    return;
                if (_syncingAntigravity || _state.accounts.Any(a => a.status == "refreshing"))
                    return;
                TriggerRefreshAllLive();
            };

            SourceInitialized += delegate
            {
                ThemePalette.ApplyWindowTitleBarTheme(this, _palette.IsDark);
            };
            StateChanged += delegate
            {
                if (WindowState == WindowState.Minimized)
                {
                    _clockTimer.Stop();
                    _autoRefreshTimer.Stop();
                }
                else
                {
                    long nowMs = JsonUtil.UnixNowMs();
                    foreach (var updater in _countdownUpdaters)
                    {
                        updater(nowMs);
                    }
                    UpdateClockCadence();
                    _clockTimer.Start();
                    UpdateAutoRefreshTimer();
                    CheckDueResetsForAutoRefresh(nowMs);
                }
            };
            KeyDown += OnMainKeyDown;
            Loaded += OnMainLoaded;
            SizeChanged += OnMainSizeChanged;
            Activated += OnMainActivated;
            SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;
            Closing += delegate
            {
                try
                {
                    bool isMax = WindowState == WindowState.Maximized;
                    double saveW = isMax ? RestoreBounds.Width : ActualWidth;
                    double saveH = isMax ? RestoreBounds.Height : ActualHeight;
                    if (WindowState == WindowState.Minimized && RestoreBounds.Width >= MinWidth && RestoreBounds.Height >= MinHeight)
                    {
                        saveW = RestoreBounds.Width;
                        saveH = RestoreBounds.Height;
                        isMax = false;
                    }
                    _service.SaveWindowBounds(saveW, saveH, isMax);
                }
                catch { }
            };
            Closed += delegate
            {
                _clockTimer.Stop();
                _autoRefreshTimer.Stop();
                SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;
                _service.StateChanged -= OnServiceStateChanged;
                AppUpdater.StateChanged -= OnUpdaterStateChanged;
                _service.CancelAllLoginsSync();
            };

            _service.StateChanged += OnServiceStateChanged;
            AppUpdater.StateChanged += OnUpdaterStateChanged;
        }

        private void OnSystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (e.Category != UserPreferenceCategory.General) return;
            var op = Dispatcher.BeginInvoke(new Action(delegate
            {
                if (_state != null && _state.settings != null &&
                    string.Equals(_state.settings.theme, "system", StringComparison.OrdinalIgnoreCase))
                {
                    ApplyThemeAndRender();
                }
            }));
            GC.KeepAlive(op);
        }

        private void OnMainActivated(object sender, EventArgs e)
        {
            long nowMs = JsonUtil.UnixNowMs();
            if (nowMs - _lastActivatedCheckMs < 1200) return;
            _lastActivatedCheckMs = nowMs;
            var ignored = Task.Run(delegate
            {
                try { _service.RefreshIfExternalAuthChanged(); } catch { }
            });
            GC.KeepAlive(ignored);
        }

        private void ApplySavedWindowBounds()
        {
            try
            {
                double? savedW;
                double? savedH;
                bool savedMax;
                _service.GetSavedWindowBounds(out savedW, out savedH, out savedMax);
                var work = SystemParameters.WorkArea;
                double maxW = Math.Max(420, work.Width - 24);
                double maxH = Math.Max(360, work.Height - 24);
                if (savedW.HasValue && savedW.Value >= MinWidth)
                    Width = Math.Min(savedW.Value, maxW);
                if (savedH.HasValue && savedH.Value >= MinHeight)
                    Height = Math.Min(savedH.Value, maxH);
                if (savedMax)
                    WindowState = WindowState.Maximized;
            }
            catch { }
        }

        private void CheckDueResetsForAutoRefresh(long nowMs)
        {
            if (_skipInitialRefresh || WindowState == WindowState.Minimized || _state == null || _state.accounts == null)
                return;

            long nowSec = nowMs / 1000L;
            var due = Scoring.FindDueExhaustedResets(_state.accounts, nowSec, _autoRefreshedResets);
            bool refreshSignedInAntigravity = false;
            foreach (var item in due)
            {
                string accId = item.Item1;
                string key = item.Item2;
                var acc = _state.accounts.FirstOrDefault(a => a.id == accId);
                if (acc == null) continue;
                string prov = Providers.Normalize(acc.provider);
                bool canRefresh = (prov == Providers.Grok)
                    || (prov == Providers.Codex && _state.codexBinary != null && _state.codexBinary.found)
                    || (prov == Providers.Antigravity && _state.antigravityBinary != null && _state.antigravityBinary.found)
                    || (prov == Providers.Claude && _state.claudeBinary != null && _state.claudeBinary.found);
                if (!canRefresh) continue;

                if (prov == Providers.Antigravity)
                {
                    if (_autoRefreshedResets.Add(key))
                        refreshSignedInAntigravity = true;
                    continue;
                }

                if (_autoRefreshedResets.Add(key))
                    TriggerRefreshOne(accId);
            }

            if (refreshSignedInAntigravity)
                TriggerRefreshSignedInAntigravityQuiet();
        }

        private void TriggerRefreshSignedInAntigravityQuiet()
        {
            var ignored = Task.Run(async delegate
            {
                try
                {
                    await _service.RefreshSignedInAntigravityIfMatchedAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    var op = Dispatcher.BeginInvoke(new Action(delegate { ShowToast(ex.Message, true); }));
                    GC.KeepAlive(op);
                }
            });
            GC.KeepAlive(ignored);
        }

        private string ActiveProvider
        {
            get
            {
                if (_state == null || _state.settings == null) return Providers.Codex;
                return Providers.Normalize(_state.settings.activeProvider);
            }
        }

        private bool HideEmails
        {
            get
            {
                if (_state == null || _state.settings == null || !_state.settings.hideEmails.HasValue)
                    return true;
                return _state.settings.hideEmails.Value;
            }
        }

        private void OnMainKeyDown(object sender, KeyEventArgs e)
        {
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
            if (e.Key == Key.Escape && _pageLayer.Visibility == Visibility.Visible)
            {
                e.Handled = true;
                CloseInAppPage();
                return;
            }
            if (e.Key == Key.F5 || (e.Key == Key.R && ctrl))
            {
                e.Handled = true;
                TriggerRefreshActiveTab();
            }
            else if (ctrl && e.Key == Key.D1)
            {
                e.Handled = true;
                _service.UpdateSettings(s => s.activeProvider = Providers.Codex);
            }
            else if (ctrl && e.Key == Key.D2)
            {
                e.Handled = true;
                _service.UpdateSettings(s => s.activeProvider = Providers.Grok);
            }
            else if (ctrl && e.Key == Key.D3)
            {
                e.Handled = true;
                _service.UpdateSettings(s => s.activeProvider = Providers.Antigravity);
            }
            else if (ctrl && e.Key == Key.D4)
            {
                e.Handled = true;
                _service.UpdateSettings(s => s.activeProvider = Providers.Claude);
            }
            else if (ctrl && e.Key == Key.N)
            {
                e.Handled = true;
                OpenAddDialog(null);
            }
            else if (ctrl && e.Key == Key.OemComma)
            {
                e.Handled = true;
                OpenSettingsDialog();
            }
        }

        private void OnMainLoaded(object sender, RoutedEventArgs e)
        {
            _state = _service.GetDashboardState(true);
            ApplyThemeAndRender();
            UpdateClockCadence();
            _clockTimer.Start();
            UpdateAutoRefreshTimer();
            StartUpdateCheck();

            var warmTask = _service.WarmBinaryCacheAsync().ContinueWith(delegate (Task<DashboardState> t)
            {
                if (t.IsFaulted || t.IsCanceled || t.Result == null) return;
                var fresh = t.Result;
                var op = Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (_skipInitialRefresh || fresh.accounts == null) return;
                    bool hasLiveAccounts = fresh.accounts.Any(a =>
                    {
                        string p = Providers.Normalize(a.provider);
                        return (p == Providers.Codex && fresh.codexBinary != null && fresh.codexBinary.found) ||
                               (p == Providers.Grok) ||
                               (p == Providers.Antigravity && fresh.antigravityBinary != null && fresh.antigravityBinary.found) ||
                               (p == Providers.Claude && fresh.claudeBinary != null && fresh.claudeBinary.found);
                    });
                    if (hasLiveAccounts)
                    {
                        TriggerRefreshAllLive();
                    }
                }));
                GC.KeepAlive(op);
            });
            GC.KeepAlive(warmTask);
        }

        private void OnMainSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_state == null || !IsLoaded) return;
            if (_pageLayer.Visibility == Visibility.Visible) return;
            var layout = GetLayout();
            if (!string.Equals(layout.Key, _lastLayoutKey, StringComparison.Ordinal))
            {
                RenderAll();
            }
        }

        private void OnServiceStateChanged(DashboardState next)
        {
            _pendingRenderState = next;
            if (_renderScheduled) return;
            _renderScheduled = true;
            var op = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate
            {
                _renderScheduled = false;
                var latest = _pendingRenderState;
                if (latest == null) return;
                _state = latest;
                ApplyThemeAndRender();
                UpdateClockCadence();
                UpdateAutoRefreshTimer();
            }));
            GC.KeepAlive(op);
        }

        private ResponsiveLayout GetLayout()
        {
            double w = ActualWidth > 1 ? ActualWidth : Width;
            if (double.IsNaN(w) || w < 1) w = 1000;
            bool compactTabs = w < 620;
            bool headerTwoRow = w < 940;
            bool stripStacked = w < 680;
            bool listStacked = w < 760;
            int cardCols = w >= 880 ? 3 : (w >= 580 ? 2 : 1);
            return new ResponsiveLayout
            {
                Width = w,
                HeaderTwoRow = headerTwoRow,
                CompactTabs = compactTabs,
                StripStacked = stripStacked,
                ListStacked = listStacked,
                CardCols = cardCols,
                Key = string.Format("{0}:{1}:{2}:{3}:{4}", headerTwoRow, compactTabs, stripStacked, listStacked, cardCols)
            };
        }

        private void UpdateAutoRefreshTimer()
        {
            if (WindowState == WindowState.Minimized || _state == null || _state.settings == null)
            {
                _autoRefreshTimer.Stop();
                return;
            }
            int mins = _state.settings.autoRefreshMins;
            if (mins <= 0)
            {
                _autoRefreshTimer.Stop();
                return;
            }
            var target = TimeSpan.FromMinutes(mins);
            if (_autoRefreshTimer.Interval != target)
            {
                _autoRefreshTimer.Stop();
                _autoRefreshTimer.Interval = target;
            }
            if (!_autoRefreshTimer.IsEnabled)
                _autoRefreshTimer.Start();
        }

        private void UpdateClockCadence()
        {
            if (_state == null || _state.accounts == null) return;
            long nowMs = JsonUtil.UnixNowMs();
            bool needsSeconds = false;
            foreach (var acc in _state.accounts)
            {
                if (acc.snapshot == null) continue;
                if (WindowNeedsSeconds(acc.snapshot.rateLimits, nowMs))
                {
                    needsSeconds = true;
                    break;
                }
                if (acc.snapshot.rateLimitsByLimitId != null)
                {
                    foreach (var kv in acc.snapshot.rateLimitsByLimitId)
                    {
                        if (WindowNeedsSeconds(kv.Value, nowMs))
                        {
                            needsSeconds = true;
                            break;
                        }
                    }
                    if (needsSeconds) break;
                }
            }
            var target = needsSeconds ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(30);
            if (_clockTimer.Interval != target) _clockTimer.Interval = target;
        }

        private static bool WindowNeedsSeconds(RateLimitSnapshot rl, long nowMs)
        {
            if (rl == null) return false;
            var norm = Scoring.NormalizeWindows(rl);
            var pCd = Scoring.FormatWindowStatus(norm.ShortWindow, nowMs);
            var sCd = Scoring.FormatWindowStatus(norm.WeeklyWindow, nowMs);
            return (pCd != null && pCd.NeedsSecondTicks) || (sCd != null && sCd.NeedsSecondTicks);
        }

        private void ApplyThemeAndRender()
        {
            string pref = (_state != null && _state.settings != null) ? _state.settings.theme : "dark";
            _palette = ThemePalette.ForPreference(pref);
            Background = _palette.BgApp;
            _rootGrid.Background = _palette.BgApp;
            Foreground = _palette.TextPrimary;
            UiControls.ApplyModernScrollBars(this, _palette);
            ThemePalette.ApplyWindowTitleBarTheme(this, _palette.IsDark);
            RestyleOpenPage();
            RenderAll();
        }

        private void TriggerRefreshAllLive()
        {
            var ignored = Task.Run(async delegate
            {
                try { await _service.RefreshAllAsync().ConfigureAwait(false); }
                catch (Exception ex)
                {
                    var op = Dispatcher.BeginInvoke(new Action(delegate { ShowToast(ex.Message, true); }));
                    GC.KeepAlive(op);
                }
            });
            GC.KeepAlive(ignored);
        }

        private void TriggerRefreshActiveTab()
        {
            string prov = ActiveProvider;
            if (prov == Providers.Antigravity)
            {
                TriggerSyncAntigravityLive();
                return;
            }
            var provAccounts = Scoring.FilterByProvider(_state != null ? _state.accounts : null, prov);
            if (provAccounts.Count == 0) return;

            var ignored = Task.Run(async delegate
            {
                try { await _service.RefreshProviderAsync(prov).ConfigureAwait(false); }
                catch (Exception ex)
                {
                    var op = Dispatcher.BeginInvoke(new Action(delegate { ShowToast(ex.Message, true); }));
                    GC.KeepAlive(op);
                }
            });
            GC.KeepAlive(ignored);
        }

        private void TriggerSyncAntigravityLive()
        {
            if (_syncingAntigravity) return;
            _syncingAntigravity = true;
            RenderAll();

            var ignored = Task.Run(async delegate
            {
                try
                {
                    var agAccs = Scoring.FilterByProvider(_state != null ? _state.accounts : null, Providers.Antigravity);
                    if (agAccs.Count == 0)
                    {
                        var res = await _service.SyncActiveAntigravityAsync().ConfigureAwait(false);
                        var op = Dispatcher.BeginInvoke(new Action(delegate
                        {
                            _syncingAntigravity = false;
                            ShowToast("Synced live Antigravity quota (" + Scoring.FormatPlanLabel(res.account.planType, Providers.Antigravity) + ")!", false);
                            RenderAll();
                        }));
                        GC.KeepAlive(op);
                    }
                    else
                    {
                        await _service.RefreshProviderAsync(Providers.Antigravity).ConfigureAwait(false);
                        var op = Dispatcher.BeginInvoke(new Action(delegate
                        {
                            _syncingAntigravity = false;
                            RenderAll();
                        }));
                        GC.KeepAlive(op);
                    }
                }
                catch (Exception ex)
                {
                    var op = Dispatcher.BeginInvoke(new Action(delegate
                    {
                        _syncingAntigravity = false;
                        ShowToast(ex.Message, true);
                        RenderAll();
                    }));
                    GC.KeepAlive(op);
                }
            });
            GC.KeepAlive(ignored);
        }

        private void TriggerRefreshOne(string accountId)
        {
            var ignored = Task.Run(async delegate
            {
                try { await _service.RefreshAccountAsync(accountId).ConfigureAwait(false); }
                catch (Exception ex)
                {
                    var op = Dispatcher.BeginInvoke(new Action(delegate { ShowToast(ex.Message, true); }));
                    GC.KeepAlive(op);
                }
            });
            GC.KeepAlive(ignored);
        }

        private void HandleSetActive(string accountId)
        {
            _switchingId = accountId;
            RenderAll();
            var ignored = Task.Run(delegate
            {
                try
                {
                    _service.SetActiveAccount(accountId);
                    var op = Dispatcher.BeginInvoke(new Action(delegate
                    {
                        _switchingId = null;
                        var acc = _state != null ? _state.accounts.FirstOrDefault(a => a.id == accountId) : null;
                        string provWord = (acc != null && Providers.Normalize(acc.provider) == Providers.Grok) ? "Grok CLI" : "Codex";
                        ShowToast("Switched active " + provWord + " login to " + (acc != null ? acc.label : "account") + ".", false);
                        RenderAll();
                    }));
                    GC.KeepAlive(op);
                }
                catch (Exception ex)
                {
                    var op = Dispatcher.BeginInvoke(new Action(delegate
                    {
                        _switchingId = null;
                        ShowToast(ex.Message, true);
                        RenderAll();
                    }));
                    GC.KeepAlive(op);
                }
            });
            GC.KeepAlive(ignored);
        }

        private void HandleLaunchCursorProfile(string accountId, string label)
        {
            try
            {
                string dir = _service.LaunchCursorProfile(accountId);
                ShowToast("Opening Cursor for " + (label ?? "this account") + ".", false);
                var ignored = Task.Run(async delegate
                {
                    for (int i = 0; i < 16; i++)
                    {
                        if (GrokBridge.FocusCursorProfileWindow(dir))
                        {
                            var op = Dispatcher.BeginInvoke(new Action(delegate
                            {
                                GrokBridge.FocusCursorProfileWindow(dir);
                            }));
                            GC.KeepAlive(op);
                            return;
                        }
                        await Task.Delay(250).ConfigureAwait(false);
                    }
                });
                GC.KeepAlive(ignored);
            }
            catch (Exception ex)
            {
                ShowToast(ex.Message, true);
            }
        }

        private void HandleImportActive(string provider)
        {
            string prov = Providers.Normalize(provider);
            var ignored = Task.Run(async delegate
            {
                try
                {
                    var res = prov == Providers.Grok
                        ? await _service.ImportActiveGrokAsync().ConfigureAwait(false)
                        : await _service.ImportActiveCodexAsync().ConfigureAwait(false);
                    string pathWord = prov == Providers.Grok ? "~/.grok" : "~/.codex";
                    var op = Dispatcher.BeginInvoke(new Action(delegate
                    {
                        ShowToast(res.wasUpdated
                            ? ("Refreshed " + res.account.label + " from " + pathWord + ".")
                            : ("Imported " + res.account.label + " from " + pathWord + "!"), false);
                    }));
                    GC.KeepAlive(op);
                }
                catch (Exception ex)
                {
                    var op = Dispatcher.BeginInvoke(new Action(delegate { ShowToast(ex.Message, true); }));
                    GC.KeepAlive(op);
                }
            });
            GC.KeepAlive(ignored);
        }

        private void HandleMoveAccount(string accountId, int delta)
        {
            if (_state == null) return;
            var provAccs = Scoring.FilterByProvider(_state.accounts, ActiveProvider);
            var custom = Scoring.SortAccounts(provAccs, "custom", JsonUtil.UnixNowSec());
            int idx = custom.FindIndex(a => a.id == accountId);
            int target = idx + delta;
            if (idx < 0 || target < 0 || target >= custom.Count) return;
            var ids = custom.Select(a => a.id).ToList();
            string moved = ids[idx];
            ids.RemoveAt(idx);
            ids.Insert(target, moved);
            _service.ReorderAccounts(ids);
        }

        public void OpenAddDialog(AccountRecord reauthAccount = null)
        {
            string prov = reauthAccount != null ? Providers.Normalize(reauthAccount.provider) : ActiveProvider;
            string defaultColor = Scoring.PickNextUnusedColor(
                Scoring.FilterByProvider(_state != null ? _state.accounts : null, prov));
            string customAg = (_state != null && _state.settings != null) ? _state.settings.customAntigravityPath : "";
            var dlg = new AddAccountDialog(
                this, _service, _palette, prov, reauthAccount,
                _state.activeCodex, _state.activeGrok, _state.antigravityBinary, customAg,
                HideEmails, defaultColor,
                ShowToast);
            ShowInAppPage(dlg.DetachForEmbedding(HideInAppPage), delegate { dlg.CloseFromHost(); });
        }

        public void OpenAntigravityEditor(
            AccountRecord existing = null,
            string prefillLabel = null,
            string prefillColor = null,
            string prefillNote = null)
        {
            string customAg = (_state != null && _state.settings != null) ? _state.settings.customAntigravityPath : "";
            string defaultColor = !string.IsNullOrEmpty(prefillColor)
                ? prefillColor
                : (existing != null
                    ? existing.color
                    : Scoring.PickNextUnusedColor(Scoring.FilterByProvider(_state != null ? _state.accounts : null, Providers.Antigravity)));
            var dlg = new AntigravityEditorDialog(this, _service, _palette, existing, customAg, defaultColor, ShowToast, prefillLabel, prefillNote);
            dlg.ShowDialog();
        }

        public void OpenDetailDialog(string accountId)
        {
            var acc = _state != null ? _state.accounts.FirstOrDefault(a => a.id == accountId) : null;
            if (acc == null) return;
            string prov = Providers.Normalize(acc.provider);
            bool isActive = prov == Providers.Grok
                ? (_state.activeGrok != null && _state.activeGrok.matchedAccountId == acc.id)
                : (prov == Providers.Codex && _state.activeCodex != null && _state.activeCodex.matchedAccountId == acc.id);

            string customAg = (_state.settings != null) ? _state.settings.customAntigravityPath : "";
            var dlg = new AccountDetailDialog(
                this, _service, _palette, acc, isActive, _state.settings.percentDisplay, HideEmails, customAg,
                delegate (string id)
                {
                    var target = _state.accounts.FirstOrDefault(a => a.id == id);
                    if (target != null) OpenAddDialog(target);
                },
                delegate (string id)
                {
                    var target = _state.accounts.FirstOrDefault(a => a.id == id);
                    if (target != null) OpenAntigravityEditor(target);
                },
                ShowToast);
            dlg.ShowDialog();
        }

        public void OpenSettingsDialog(string initialTab = null)
        {
            var dlg = new SettingsDialog(this, _service, _state, _palette, ShowToast, initialTab);
            ShowInAppPage(dlg.DetachForEmbedding(HideInAppPage), delegate { dlg.CloseFromHost(); });
        }

        private void ShowInAppPage(UIElement body, Action requestClose)
        {
            if (_requestPageClose != null)
                CloseInAppPage();

            _requestPageClose = requestClose;
            _pageLayer.Children.Clear();
            _pageGrid = new Grid();
            _pageGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _pageGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            _pageBar = new Border
            {
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(16, 10, 16, 10)
            };
            Grid.SetRow(_pageBar, 0);
            _pageGrid.Children.Add(_pageBar);
            RestyleOpenPage();
            var page = _pageGrid;

            body.SetValue(Grid.RowProperty, 1);
            page.Children.Add(body);
            _pageLayer.Children.Add(page);
            _pageLayer.Visibility = Visibility.Visible;
            page.Focusable = true;
            page.Focus();
        }

        private void CloseInAppPage()
        {
            var request = _requestPageClose;
            _requestPageClose = null;
            if (request != null) request();
            else HideInAppPage();
        }

        private void HideInAppPage()
        {
            _requestPageClose = null;
            _pageBar = null;
            _pageGrid = null;
            _pageLayer.Children.Clear();
            _pageLayer.Visibility = Visibility.Collapsed;
            if (_state != null) RenderAll();
        }

        private void RestyleOpenPage()
        {
            if (_pageBar == null && _pageGrid == null) return;
            _pageLayer.Background = _palette.BgApp;
            if (_pageGrid != null) _pageGrid.Background = _palette.BgApp;
            if (_pageBar == null) return;
            _pageBar.Background = _palette.BgHeader;
            _pageBar.BorderBrush = _palette.BorderSubtle;
            var back = UiControls.MakeContentButton(
                UiControls.MakeIconLabel(Icons.ArrowLeft(_palette.TextPrimary, 14), "Back", _palette.TextPrimary, 12.5, FontWeights.SemiBold),
                _palette, ButtonVariant.Default, delegate { CloseInAppPage(); },
                false, "Back to accounts");
            back.HorizontalAlignment = HorizontalAlignment.Left;
            _pageBar.Child = back;
        }

        public void ShowToast(string text, bool isError)
        {
            while (_toastHost.Children.Count >= 3)
            {
                _toastHost.Children.RemoveAt(0);
            }

            var card = new Border
            {
                Background = _palette.BgSurface,
                BorderBrush = isError ? _palette.Danger : _palette.AccentBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(13, 9, 13, 9),
                Margin = new Thickness(0, 6, 0, 0),
                MaxWidth = 380,
                Cursor = Cursors.Hand,
                ToolTip = "Click to dismiss"
            };
            var tb = UiControls.MakeText(text, 12.5, _palette.TextPrimary);
            tb.TextWrapping = TextWrapping.Wrap;
            card.Child = tb;
            _toastHost.Children.Add(card);

            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(4200) };
            Action dismiss = delegate
            {
                timer.Stop();
                _toastHost.Children.Remove(card);
            };
            card.MouseLeftButtonUp += delegate { dismiss(); };
            timer.Tick += delegate { dismiss(); };
            timer.Start();
        }

        private void RenderAll()
        {
            if (_state == null) return;
            var layout = GetLayout();
            _lastLayoutKey = layout.Key;
            _mainContent.Margin = layout.CompactTabs
                ? new Thickness(12, 12, 12, 14)
                : new Thickness(18, 14, 18, 16);
            RenderHeader(layout);
            RenderMainBody(layout);
        }

        private void RenderHeader(ResponsiveLayout layout)
        {
            _headerBorder.Background = _palette.BgHeader;
            _headerBorder.BorderBrush = _palette.BorderSubtle;
            _headerBorder.Padding = new Thickness(layout.CompactTabs ? 12 : 18, 10, layout.CompactTabs ? 12 : 18, 10);

            long nowSec = JsonUtil.UnixNowSec();
            string prov = ActiveProvider;
            var codexAccs = Scoring.FilterByProvider(_state.accounts, Providers.Codex);
            var grokAccs = Scoring.FilterByProvider(_state.accounts, Providers.Grok);
            var agAccs = Scoring.FilterByProvider(_state.accounts, Providers.Antigravity);
            var claudeAccs = Scoring.FilterByProvider(_state.accounts, Providers.Claude);
            var activeTabAccs = prov == Providers.Grok
                ? grokAccs
                : (prov == Providers.Antigravity ? agAccs : (prov == Providers.Claude ? claudeAccs : codexAccs));

            bool hideEmails = HideEmails;
            bool isRefreshingTab = activeTabAccs.Any(a => a.status == "refreshing") ||
                (prov == Providers.Antigravity && _syncingAntigravity);
            bool showQuickImportCodex = prov == Providers.Codex && _state.activeCodex != null && _state.activeCodex.exists && string.IsNullOrEmpty(_state.activeCodex.matchedAccountId);
            bool showQuickImportGrok = prov == Providers.Grok && _state.activeGrok != null && _state.activeGrok.exists && string.IsNullOrEmpty(_state.activeGrok.matchedAccountId);

            var rightControls = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            if (activeTabAccs.Count > 0)
            {
                var sortBtn = MakeSortDropdown();
                sortBtn.Margin = new Thickness(0, 2, 6, 2);
                rightControls.Children.Add(sortBtn);

                int viewIdx = _state.settings.viewMode == "grid" ? 1 : 0;
                var viewSeg = UiControls.MakeIconSegmentedSwitch(
                    new[]
                    {
                        Icons.ListView(viewIdx == 0 ? _palette.TextPrimary : _palette.TextMuted, 14),
                        Icons.GridView(viewIdx == 1 ? _palette.TextPrimary : _palette.TextMuted, 13)
                    },
                    new[] { "Compact list view", "Cards view" },
                    viewIdx, _palette,
                    delegate (int idx) { _service.UpdateSettings(s => s.viewMode = (idx == 1 ? "grid" : "table")); });
                viewSeg.Margin = new Thickness(0, 2, 8, 2);
                rightControls.Children.Add(viewSeg);

                var sep = MakeHeaderSeparator();
                sep.Margin = new Thickness(0, 2, 8, 2);
                rightControls.Children.Add(sep);
            }

            if (_state.accounts.Count > 0)
            {
                var eyeBtn = UiControls.MakeContentButton(
                    hideEmails ? Icons.EyeOff(_palette.TextPrimary, 14) : Icons.Eye(_palette.TextSecondary, 14),
                    _palette,
                    hideEmails ? ButtonVariant.Default : ButtonVariant.Ghost,
                    delegate { _service.UpdateSettings(s => s.hideEmails = !hideEmails); },
                    false,
                    hideEmails ? "Emails hidden (share-safe) · click to show" : "Emails visible · click to hide",
                    32);
                eyeBtn.Margin = new Thickness(0, 2, 6, 2);
                rightControls.Children.Add(eyeBtn);
            }

            if (showQuickImportCodex || showQuickImportGrok)
            {
                string impTip = showQuickImportGrok ? "Import ~/.grok/auth.json" : "Import ~/.codex/auth.json";
                var imp = UiControls.MakeContentButton(
                    UiControls.MakeIconLabel(Icons.Download(_palette.Info, 13), "Import", _palette.Info, 12.5, FontWeights.Medium),
                    _palette, ButtonVariant.Info, delegate { HandleImportActive(prov); }, false, impTip);
                imp.Margin = new Thickness(0, 2, 6, 2);
                rightControls.Children.Add(imp);
            }

            bool canRefreshTab = prov == Providers.Antigravity
                ? (_state.antigravityBinary != null && _state.antigravityBinary.found)
                : (prov == Providers.Claude
                    ? (_state.claudeBinary != null && _state.claudeBinary.found)
                    : (activeTabAccs.Count > 0));
            var refBtn = UiControls.MakeContentButton(
                isRefreshingTab
                    ? (object)UiControls.MakeText("…", 13, _palette.TextSecondary, FontWeights.SemiBold)
                    : Icons.Refresh(_palette.TextPrimary, 14),
                _palette, ButtonVariant.Default, delegate { TriggerRefreshActiveTab(); },
                false, prov == Providers.Antigravity ? "Sync live Antigravity quota (F5)" : (prov == Providers.Claude ? "Sync Claude quota (F5)" : "Refresh active tab (F5)"), 32);
            refBtn.IsEnabled = !isRefreshingTab && canRefreshTab;
            refBtn.Margin = new Thickness(0, 2, 6, 2);
            rightControls.Children.Add(refBtn);

            string addTip = prov == Providers.Antigravity
                ? "Add Antigravity account (Ctrl+N)"
                : (prov == Providers.Grok
                    ? "Add Cursor / Grok account (Ctrl+N)"
                    : (prov == Providers.Claude ? "Add the Claude account on this PC (Ctrl+N)" : "Add Codex account (Ctrl+N)"));
            var addBtn = UiControls.MakeContentButton(
                UiControls.MakeIconLabel(Icons.Plus(_palette.PrimaryBtnFg, 12), "Add", _palette.PrimaryBtnFg, 12.5, FontWeights.SemiBold),
                _palette, ButtonVariant.Primary, delegate { OpenAddDialog(null); }, false, addTip);
            addBtn.Margin = new Thickness(0, 2, 4, 2);
            rightControls.Children.Add(addBtn);

            _updateHeaderText = null;
            var updatePill = MakeUpdateHeaderControl(AppUpdater.GetCurrentState(), layout);
            if (updatePill != null)
            {
                updatePill.Margin = new Thickness(0, 2, 4, 2);
                rightControls.Children.Add(updatePill);
            }

            var setBtn = UiControls.MakeContentButton(
                Icons.Settings(_palette.TextSecondary, 15),
                _palette, ButtonVariant.Ghost, delegate { OpenSettingsDialog(); },
                false, "Settings & Backups (Ctrl+,)", 32);
            setBtn.Margin = new Thickness(0, 2, 0, 2);
            rightControls.Children.Add(setBtn);

            var tabsBar = MakeProviderTabs(codexAccs, grokAccs, agAccs, claudeAccs, nowSec, layout);

            if (layout.HeaderTwoRow)
            {
                var stacked = new StackPanel { MaxWidth = 1240 };
                stacked.Children.Add(tabsBar);
                rightControls.Margin = new Thickness(0, 6, 0, 0);
                rightControls.HorizontalAlignment = HorizontalAlignment.Left;
                stacked.Children.Add(rightControls);
                _headerBorder.Child = stacked;
            }
            else
            {
                var inner = new DockPanel { MaxWidth = 1240 };
                DockPanel.SetDock(rightControls, Dock.Right);
                inner.Children.Add(rightControls);
                inner.Children.Add(tabsBar);
                _headerBorder.Child = inner;
            }
        }

        private Border MakeHeaderSeparator()
        {
            return new Border
            {
                Width = 1,
                Height = 18,
                Background = _palette.BorderSubtle,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        private Border MakeProviderTabs(
            List<AccountRecord> codexAccs,
            List<AccountRecord> grokAccs,
            List<AccountRecord> agAccs,
            List<AccountRecord> claudeAccs,
            long nowSec,
            ResponsiveLayout layout)
        {
            var container = new Border
            {
                Background = _palette.BgSubtle,
                BorderBrush = _palette.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(2),
                MinHeight = 34,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left
            };

            var panel = new WrapPanel { Orientation = Orientation.Horizontal };
            string current = ActiveProvider;
            bool compact = layout != null && layout.CompactTabs;

            int codexReady = Scoring.CountReadyAccounts(codexAccs, nowSec);
            int grokReady = Scoring.CountReadyAccounts(grokAccs, nowSec);
            int agReady = Scoring.CountReadyAccounts(agAccs, nowSec);
            int claudeReady = Scoring.CountReadyAccounts(claudeAccs, nowSec);

            panel.Children.Add(MakeProviderTabButton(
                "Codex",
                codexAccs.Count > 0 ? string.Format("{0}/{1}", codexReady, codexAccs.Count) : null,
                codexAccs.Count > 0 && codexReady == 0,
                current == Providers.Codex,
                delegate { _service.UpdateSettings(s => s.activeProvider = Providers.Codex); },
                "Codex / ChatGPT accounts (Ctrl+1)",
                false,
                compact));

            panel.Children.Add(MakeProviderTabButton(
                "Cursor / Grok",
                grokAccs.Count > 0 ? string.Format("{0}/{1}", grokReady, grokAccs.Count) : null,
                grokAccs.Count > 0 && grokReady == 0,
                current == Providers.Grok,
                delegate { _service.UpdateSettings(s => s.activeProvider = Providers.Grok); },
                "Cursor & Grok X Subscription accounts (Ctrl+2)",
                true,
                compact));

            panel.Children.Add(MakeProviderTabButton(
                "Antigravity",
                agAccs.Count > 0 ? string.Format("{0}/{1}", agReady, agAccs.Count) : null,
                agAccs.Count > 0 && agReady == 0,
                current == Providers.Antigravity,
                delegate { _service.UpdateSettings(s => s.activeProvider = Providers.Antigravity); },
                "Google Antigravity live quota sync (Ctrl+3)",
                true,
                compact));

            panel.Children.Add(MakeProviderTabButton(
                "Claude",
                claudeAccs.Count > 0 ? string.Format("{0}/{1}", claudeReady, claudeAccs.Count) : null,
                claudeAccs.Count > 0 && claudeReady == 0,
                current == Providers.Claude,
                delegate { _service.UpdateSettings(s => s.activeProvider = Providers.Claude); },
                "Claude Pro or Max quota (Ctrl+4)",
                true,
                compact));

            container.Child = panel;
            return container;
        }

        private Button MakeProviderTabButton(
            string label,
            string badgeText,
            bool badgeWarn,
            bool isActive,
            RoutedEventHandler onClick,
            string tooltip,
            bool addLeftGap,
            bool compact)
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            content.Children.Add(UiControls.MakeText(
                label, compact ? 12 : 12.5,
                isActive ? _palette.TextPrimary : _palette.TextSecondary,
                isActive ? FontWeights.SemiBold : FontWeights.Medium));

            if (!string.IsNullOrEmpty(badgeText))
            {
                var badge = new Border
                {
                    Background = isActive ? _palette.BgSubtle : _palette.BgApp,
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(5, 1, 5, 1),
                    Margin = new Thickness(compact ? 4 : 6, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = UiControls.MakeText(
                        badgeText, 10.5,
                        badgeWarn ? _palette.Warn : (isActive ? _palette.Accent : _palette.TextMuted),
                        FontWeights.SemiBold)
                };
                content.Children.Add(badge);
            }

            var btn = new Button
            {
                Content = content,
                Height = 28,
                Padding = new Thickness(compact ? 8 : 11, 0, compact ? 8 : 11, 0),
                Background = isActive ? _palette.BgSurface : Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = tooltip,
                FocusVisualStyle = null
            };
            btn.Margin = addLeftGap ? new Thickness(2, 1, 0, 1) : new Thickness(0, 1, 0, 1);

            string tplKey = (_palette.IsDark ? "D:" : "L:") + (isActive ? "1" : "0");
            ControlTemplate tpl;
            if (!_providerTabTemplates.TryGetValue(tplKey, out tpl))
            {
                tpl = new ControlTemplate(typeof(Button));
                var bd = new FrameworkElementFactory(typeof(Border));
                bd.Name = "bd";
                bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
                bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
                bd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Button.PaddingProperty));
                var cp = new FrameworkElementFactory(typeof(ContentPresenter));
                cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
                cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
                bd.AppendChild(cp);
                tpl.VisualTree = bd;

                if (!isActive)
                {
                    var hoverTrig = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
                    hoverTrig.Setters.Add(new Setter(Border.BackgroundProperty, _palette.BgSubtleHover, "bd"));
                    tpl.Triggers.Add(hoverTrig);
                }

                tpl.Seal();
                _providerTabTemplates[tplKey] = tpl;
            }

            btn.Template = tpl;
            btn.Click += onClick;
            return btn;
        }

        private Button MakeSortDropdown()
        {
            string[] sortKeys = new[] { "best", "soonest_reset", "custom", "name" };
            string[] sortLabels = new[] { "Best available", "Soonest reset", "Custom order", "Name" };
            int curSort = Math.Max(0, Array.IndexOf(sortKeys, _state.settings.sortMode));

            var sortContent = new DockPanel { MinWidth = 104 };
            var chev = Icons.ChevronDown(_palette.TextMuted, 12);
            DockPanel.SetDock(chev, Dock.Right);
            sortContent.Children.Add(chev);
            var sortLbl = UiControls.MakeText(sortLabels[curSort], 12, _palette.TextPrimary, FontWeights.Medium);
            sortLbl.Margin = new Thickness(0, 0, 8, 0);
            sortContent.Children.Add(sortLbl);

            Button sortBtn = null;
            Popup sortPopup = null;
            sortBtn = UiControls.MakeContentButton(sortContent, _palette, ButtonVariant.Default, delegate
            {
                if (sortPopup != null && sortPopup.IsOpen)
                {
                    sortPopup.IsOpen = false;
                    return;
                }
                var popPanel = new StackPanel();
                for (int i = 0; i < sortKeys.Length; i++)
                {
                    int idx = i;
                    bool selected = idx == curSort;
                    var itemRow = new DockPanel { MinWidth = 148 };
                    if (selected)
                    {
                        var chk = Icons.Check(_palette.Accent, 12);
                        DockPanel.SetDock(chk, Dock.Right);
                        itemRow.Children.Add(chk);
                    }
                    itemRow.Children.Add(UiControls.MakeText(
                        sortLabels[idx], 12.5,
                        selected ? _palette.TextPrimary : _palette.TextSecondary,
                        selected ? FontWeights.SemiBold : FontWeights.Normal));

                    var itemBtn = UiControls.MakeContentButton(itemRow, _palette, ButtonVariant.Ghost, delegate
                    {
                        if (sortPopup != null) sortPopup.IsOpen = false;
                        _service.UpdateSettings(s => s.sortMode = sortKeys[idx]);
                    }, true);
                    itemBtn.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                    itemBtn.Padding = new Thickness(10, 0, 10, 0);
                    popPanel.Children.Add(itemBtn);
                }

                var popBorder = new Border
                {
                    Background = _palette.BgSurface,
                    BorderBrush = _palette.BorderStrong,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(4),
                    Child = popPanel
                };

                sortPopup = new Popup
                {
                    PlacementTarget = sortBtn,
                    Placement = PlacementMode.Bottom,
                    VerticalOffset = 4,
                    StaysOpen = false,
                    AllowsTransparency = true,
                    Child = popBorder
                };
                sortPopup.IsOpen = true;
            });
            sortBtn.Margin = new Thickness(0, 0, 6, 0);
            return sortBtn;
        }

        private void OnUpdaterStateChanged(UpdateState st)
        {
            if (st == null) return;
            var op = Dispatcher.BeginInvoke(new Action(delegate
            {
                if (st.Stage == UpdateStage.Available && _lastRenderedUpdateStage != UpdateStage.Available)
                {
                    _updateBannerDismissed = false;
                }
                else if (st.Stage == UpdateStage.ReadyToRestart && _lastRenderedUpdateStage != UpdateStage.ReadyToRestart)
                {
                    _updateBannerDismissed = false;
                    if (!_updateNotified)
                    {
                        _updateNotified = true;
                        ShowToast("Update installed. Click Restart to update to launch v" + (st.LatestVersion ?? "new") + ".", false);
                    }
                }
                else if (st.Stage == UpdateStage.Downloading && _lastRenderedUpdateStage == UpdateStage.Downloading)
                {
                    UpdateLiveDownloadProgress(st);
                    return;
                }

                _lastRenderedUpdateStage = st.Stage;
                if (_pageLayer.Visibility != Visibility.Visible) RenderAll();
            }));
            GC.KeepAlive(op);
        }

        private void UpdateLiveDownloadProgress(UpdateState st)
        {
            string pctText = st.DownloadPercent >= 0 ? (st.DownloadPercent + "%") : "…";
            if (_updateHeaderText != null)
                _updateHeaderText.Text = st.DownloadPercent >= 0 ? ("↓ " + pctText) : "Downloading…";
            if (_updateBannerTitle != null)
            {
                string ver = !string.IsNullOrEmpty(st.LatestVersion) ? (" v" + st.LatestVersion) : "";
                _updateBannerTitle.Text = "Downloading Quota Desk" + ver + "… " + pctText;
            }
            if (_updateProgressFillCol != null && _updateProgressRestCol != null)
            {
                int pct = st.DownloadPercent >= 0 ? Math.Max(2, Math.Min(100, st.DownloadPercent)) : 35;
                _updateProgressFillCol.Width = new GridLength(pct, GridUnitType.Star);
                _updateProgressRestCol.Width = new GridLength(Math.Max(0, 100 - pct), GridUnitType.Star);
            }
        }

        private FrameworkElement MakeUpdateHeaderControl(UpdateState st, ResponsiveLayout layout)
        {
            if (st == null) return null;
            string ver = !string.IsNullOrEmpty(st.LatestVersion) ? (" v" + st.LatestVersion) : "";

            if (st.Stage == UpdateStage.Available)
            {
                string lbl = layout != null && layout.CompactTabs ? "Update" : ("Update" + ver);
                return UiControls.MakeContentButton(
                    UiControls.MakeIconLabel(Icons.Download(_palette.Info, 12), lbl, _palette.Info, 12, FontWeights.SemiBold),
                    _palette, ButtonVariant.Info,
                    delegate { TriggerUpdateDownloadAndInstall(); },
                    true,
                    "Download & install Quota Desk" + ver);
            }
            if (st.Stage == UpdateStage.Downloading)
            {
                string pct = st.DownloadPercent >= 0 ? ("↓ " + st.DownloadPercent + "%") : "Downloading…";
                _updateHeaderText = UiControls.MakeText(pct, 12, _palette.Info, FontWeights.SemiBold);
                var pill = new Border
                {
                    Background = _palette.InfoSoft,
                    BorderBrush = _palette.Info,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(9, 0, 9, 0),
                    Height = 28,
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = "Downloading Quota Desk" + ver + "…",
                    Child = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        VerticalAlignment = VerticalAlignment.Center,
                        Children = { _updateHeaderText }
                    }
                };
                return pill;
            }
            if (st.Stage == UpdateStage.Installing)
            {
                var instPill = new Border
                {
                    Background = _palette.AccentBg,
                    BorderBrush = _palette.AccentBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(9, 0, 9, 0),
                    Height = 28,
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = "Installing Quota Desk" + ver + " in the background…",
                    Child = UiControls.MakeIconLabel(Icons.Refresh(_palette.Accent, 11), "Installing…", _palette.Accent, 12, FontWeights.SemiBold)
                };
                return instPill;
            }
            if (st.Stage == UpdateStage.ReadyToRestart)
            {
                return UiControls.MakeContentButton(
                    UiControls.MakeIconLabel(Icons.Refresh(_palette.PrimaryBtnFg, 11), "Restart to update", _palette.PrimaryBtnFg, 12, FontWeights.SemiBold),
                    _palette, ButtonVariant.Primary,
                    delegate { TriggerRestartToUpdate(); },
                    true,
                    "Close this app and launch Quota Desk" + ver);
            }
            if (st.Stage == UpdateStage.Error)
            {
                return UiControls.MakeContentButton(
                    UiControls.MakeIconLabel(Icons.Refresh(_palette.Danger, 11), "Retry update", _palette.Danger, 12, FontWeights.SemiBold),
                    _palette, ButtonVariant.Danger,
                    delegate { TriggerUpdateDownloadAndInstall(); },
                    true,
                    !string.IsNullOrEmpty(st.ErrorMessage) ? st.ErrorMessage : "Retry update");
            }
            return null;
        }

        private void TriggerUpdateDownloadAndInstall()
        {
            var ignored = AppUpdater.DownloadAndInstallAsync();
            GC.KeepAlive(ignored);
        }

        private void TriggerRestartToUpdate()
        {
            try
            {
                AppUpdater.RestartToUpdate();
                Application.Current.Shutdown();
            }
            catch (Exception ex)
            {
                ShowToast(ex.Message, true);
            }
        }

        private void StartUpdateCheck()
        {
            if (_updateCheckStarted) return;
            _updateCheckStarted = true;
            var ignored = Task.Run(async delegate
            {
                try { await AppUpdater.CheckForUpdatesAsync(false).ConfigureAwait(false); }
                catch { }
            });
            GC.KeepAlive(ignored);
        }

        private void AddUpdateBanner()
        {
            _updateBannerTitle = null;
            _updateProgressFillCol = null;
            _updateProgressRestCol = null;

            var st = AppUpdater.GetCurrentState();
            _lastRenderedUpdateStage = st.Stage;
            if (_updateBannerDismissed) return;
            if (st.Stage != UpdateStage.Available &&
                st.Stage != UpdateStage.Downloading &&
                st.Stage != UpdateStage.Installing &&
                st.Stage != UpdateStage.ReadyToRestart &&
                st.Stage != UpdateStage.Error)
            {
                return;
            }

            string ver = !string.IsNullOrEmpty(st.LatestVersion) ? (" v" + st.LatestVersion) : "";
            string titleMsg;
            string subMsg = null;
            Brush bg = _palette.BgSurface;
            Brush border = _palette.BorderStrong;
            Brush accent = _palette.Accent;

            if (st.Stage == UpdateStage.Available)
            {
                titleMsg = "Quota Desk" + ver + " is available.";
                subMsg = "Download and install in the background, then restart when ready.";
                bg = _palette.InfoSoft;
                border = _palette.Info;
                accent = _palette.Info;
            }
            else if (st.Stage == UpdateStage.Downloading)
            {
                string pctText = st.DownloadPercent >= 0 ? (" " + st.DownloadPercent + "%") : "…";
                titleMsg = "Downloading Quota Desk" + ver + "…" + pctText;
                subMsg = "Fetching installer package.";
                bg = _palette.InfoSoft;
                border = _palette.Info;
                accent = _palette.Info;
            }
            else if (st.Stage == UpdateStage.Installing)
            {
                titleMsg = "Installing Quota Desk" + ver + "…";
                subMsg = "Applying the update in the background. You can keep using the app.";
                bg = _palette.AccentBg;
                border = _palette.AccentBorder;
                accent = _palette.Accent;
            }
            else if (st.Stage == UpdateStage.ReadyToRestart)
            {
                titleMsg = "Quota Desk" + ver + " is installed and ready.";
                subMsg = "Restart now to close this version and open the new app.";
                bg = _palette.AccentBg;
                border = _palette.AccentBorder;
                accent = _palette.Accent;
            }
            else
            {
                titleMsg = "Update failed" + (!string.IsNullOrEmpty(st.ErrorMessage) ? (": " + st.ErrorMessage) : ".");
                subMsg = "Click Retry update to try again.";
                bg = _palette.DangerSoft;
                border = _palette.Danger;
                accent = _palette.Danger;
            }

            var outerStack = new StackPanel();
            var layout = GetLayout();
            var topArea = new DockPanel { LastChildFill = true };

            var actionWrap = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            if (st.Stage == UpdateStage.Available)
            {
                var dlBtn = UiControls.MakeContentButton(
                    UiControls.MakeIconLabel(Icons.Download(_palette.PrimaryBtnFg, 12), "Download update", _palette.PrimaryBtnFg, 12.5, FontWeights.SemiBold),
                    _palette, ButtonVariant.Primary, delegate { TriggerUpdateDownloadAndInstall(); }, true);
                dlBtn.Margin = new Thickness(0, 2, 6, 2);
                actionWrap.Children.Add(dlBtn);

                var hideBtn = UiControls.MakeButton("Later", _palette, ButtonVariant.Ghost, delegate
                {
                    _updateBannerDismissed = true;
                    RenderAll();
                }, true);
                hideBtn.Margin = new Thickness(0, 2, 0, 2);
                actionWrap.Children.Add(hideBtn);
            }
            else if (st.Stage == UpdateStage.ReadyToRestart)
            {
                var restartBtn = UiControls.MakeContentButton(
                    UiControls.MakeIconLabel(Icons.Refresh(_palette.PrimaryBtnFg, 12), "Restart to update", _palette.PrimaryBtnFg, 12.5, FontWeights.SemiBold),
                    _palette, ButtonVariant.Primary, delegate { TriggerRestartToUpdate(); }, true);
                restartBtn.Margin = new Thickness(0, 2, 0, 2);
                actionWrap.Children.Add(restartBtn);
            }
            else if (st.Stage == UpdateStage.Error)
            {
                var retryBtn = UiControls.MakeButton("Retry update", _palette, ButtonVariant.Danger, delegate { TriggerUpdateDownloadAndInstall(); }, true);
                retryBtn.Margin = new Thickness(0, 2, 6, 2);
                actionWrap.Children.Add(retryBtn);

                var hideBtn = UiControls.MakeButton("Dismiss", _palette, ButtonVariant.Ghost, delegate
                {
                    _updateBannerDismissed = true;
                    RenderAll();
                }, true);
                hideBtn.Margin = new Thickness(0, 2, 0, 2);
                actionWrap.Children.Add(hideBtn);
            }

            var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            _updateBannerTitle = UiControls.MakeText(titleMsg, 13, _palette.TextPrimary, FontWeights.SemiBold);
            _updateBannerTitle.TextWrapping = TextWrapping.Wrap;
            textStack.Children.Add(_updateBannerTitle);
            if (!string.IsNullOrEmpty(subMsg))
            {
                var subTb = UiControls.MakeText(subMsg, 11.5, _palette.TextSecondary);
                subTb.TextWrapping = TextWrapping.Wrap;
                subTb.Margin = new Thickness(0, 2, 0, 0);
                textStack.Children.Add(subTb);
            }

            if (actionWrap.Children.Count > 0)
            {
                if (layout.StripStacked)
                {
                    var stacked = new StackPanel();
                    stacked.Children.Add(textStack);
                    actionWrap.Margin = new Thickness(0, 8, 0, 0);
                    stacked.Children.Add(actionWrap);
                    outerStack.Children.Add(stacked);
                }
                else
                {
                    DockPanel.SetDock(actionWrap, Dock.Right);
                    actionWrap.Margin = new Thickness(12, 0, 0, 0);
                    topArea.Children.Add(actionWrap);
                    topArea.Children.Add(textStack);
                    outerStack.Children.Add(topArea);
                }
            }
            else
            {
                outerStack.Children.Add(textStack);
            }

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
                    Margin = new Thickness(0, 9, 0, 0),
                    SnapsToDevicePixels = true
                };
                var barGrid = new Grid();
                _updateProgressFillCol = new ColumnDefinition { Width = new GridLength(pct, GridUnitType.Star) };
                _updateProgressRestCol = new ColumnDefinition { Width = new GridLength(Math.Max(0, 100 - pct), GridUnitType.Star) };
                barGrid.ColumnDefinitions.Add(_updateProgressFillCol);
                barGrid.ColumnDefinitions.Add(_updateProgressRestCol);
                var fill = new Border
                {
                    Background = accent,
                    CornerRadius = new CornerRadius(2)
                };
                Grid.SetColumn(fill, 0);
                barGrid.Children.Add(fill);
                track.Child = barGrid;
                outerStack.Children.Add(track);
            }

            var banner = new Border
            {
                Background = bg,
                BorderBrush = border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(14, 10, 14, 10),
                Margin = new Thickness(0, 0, 0, 12),
                Child = outerStack
            };
            _mainContent.Children.Add(banner);
        }

        private void RenderMainBody(ResponsiveLayout layout)
        {
            _mainContent.Children.Clear();
            _countdownUpdaters.Clear();
            AddUpdateBanner();
            long nowMs = JsonUtil.UnixNowMs();
            long nowSec = nowMs / 1000;
            string prov = ActiveProvider;

            if (!_state.encryptionAvailable && prov != Providers.Antigravity && prov != Providers.Claude)
            {
                AddAlertBanner("Windows DPAPI credential encryption is unavailable.", false);
            }

            if (prov == Providers.Grok)
            {
                RenderGrokTab(nowMs, nowSec, layout);
            }
            else if (prov == Providers.Antigravity)
            {
                RenderAntigravityTab(nowMs, nowSec, layout);
            }
            else if (prov == Providers.Claude)
            {
                RenderClaudeTab(nowMs, nowSec, layout);
            }
            else
            {
                RenderCodexTab(nowMs, nowSec, layout);
            }
        }

        private void RenderClaudeTab(long nowMs, long nowSec, ResponsiveLayout layout)
        {
            if (_service.IsBinaryCacheWarm && (_state.claudeBinary == null || !_state.claudeBinary.found))
            {
                AddAlertBanner(
                    _state.claudeBinary != null && !string.IsNullOrEmpty(_state.claudeBinary.error)
                        ? _state.claudeBinary.error
                        : "Claude Code was not found.",
                    true);
            }

            var claudeAccounts = Scoring.FilterByProvider(_state.accounts, Providers.Claude);
            if (claudeAccounts.Count == 0)
            {
                RenderClaudeEmptyState(layout);
                return;
            }

            var sorted = Scoring.SortAccounts(claudeAccounts, _state.settings.sortMode, nowSec);
            var best = Scoring.PickBestAccount(claudeAccounts, nowSec);
            string bestId = best != null ? best.Account.id : null;

            RenderBestStrip(claudeAccounts, best, null, Providers.Claude, nowMs, nowSec, layout);

            if (_state.settings.viewMode == "grid")
                RenderCompactCards(sorted, null, bestId, Providers.Claude, nowMs, layout);
            else
                RenderCompactList(sorted, null, bestId, Providers.Claude, nowMs, layout);

            if (_state.settings.sortMode == "custom")
                AddReorderHint();
        }

        private void RenderClaudeEmptyState(ResponsiveLayout layout)
        {
            bool claudeFound = _state.claudeBinary != null && _state.claudeBinary.found;
            var buttons = new List<Button>();
            if (claudeFound)
            {
                var syncBtn = UiControls.MakeContentButton(
                    UiControls.MakeIconLabel(Icons.Refresh(_palette.PrimaryBtnFg, 13), "Sync Active Claude", _palette.PrimaryBtnFg, 12.5, FontWeights.SemiBold),
                    _palette, ButtonVariant.Primary, delegate { TriggerRefreshActiveTab(); });
                buttons.Add(syncBtn);
            }
            buttons.Add(UiControls.MakeContentButton(
                UiControls.MakeIconLabel(Icons.Plus(claudeFound ? _palette.TextPrimary : _palette.PrimaryBtnFg, 12), "Add Account", claudeFound ? _palette.TextPrimary : _palette.PrimaryBtnFg, 12.5, FontWeights.SemiBold),
                _palette, claudeFound ? ButtonVariant.Default : ButtonVariant.Primary, delegate { OpenAddDialog(null); }));

            RenderProviderEmptyState(
                "All your Claude accounts in one glance",
                "Sync your local Claude Code sign-in (~/.claude/.credentials.json) to monitor 5-hour and weekly quota limits, model-specific Opus/Sonnet buckets, and live reset timers.",
                buttons,
                layout);
        }

        private void RenderCodexTab(long nowMs, long nowSec, ResponsiveLayout layout)
        {
            if (_service.IsBinaryCacheWarm && (_state.codexBinary == null || !_state.codexBinary.found))
            {
                AddAlertBanner(
                    _state.codexBinary != null && !string.IsNullOrEmpty(_state.codexBinary.error)
                        ? _state.codexBinary.error
                        : "Codex CLI was not found.",
                    true);
            }

            var codexAccounts = Scoring.FilterByProvider(_state.accounts, Providers.Codex);
            if (codexAccounts.Count == 0)
            {
                RenderCodexEmptyState(layout);
                return;
            }

            var sorted = Scoring.SortAccounts(codexAccounts, _state.settings.sortMode, nowSec);
            var best = Scoring.PickBestAccount(codexAccounts, nowSec);
            string activeId = _state.activeCodex != null ? _state.activeCodex.matchedAccountId : null;
            string bestId = best != null ? best.Account.id : null;

            RenderBestStrip(codexAccounts, best, activeId, Providers.Codex, nowMs, nowSec, layout);

            if (_state.settings.viewMode == "grid")
                RenderCompactCards(sorted, activeId, bestId, Providers.Codex, nowMs, layout);
            else
                RenderCompactList(sorted, activeId, bestId, Providers.Codex, nowMs, layout);

            if (_state.settings.sortMode == "custom")
                AddReorderHint();
        }

        private void RenderCodexEmptyState(ResponsiveLayout layout)
        {
            var buttons = new List<Button>();
            bool hasActive = _state.activeCodex != null && _state.activeCodex.exists;
            if (hasActive)
            {
                string impLabel = HideEmails ? "Import ~/.codex (Active)" : ("Import ~/.codex (" + (_state.activeCodex.email ?? "Active") + ")");
                buttons.Add(UiControls.MakeContentButton(
                    UiControls.MakeIconLabel(Icons.Download(_palette.PrimaryBtnFg, 13), impLabel, _palette.PrimaryBtnFg, 12.5, FontWeights.SemiBold),
                    _palette, ButtonVariant.Primary, delegate { HandleImportActive(Providers.Codex); }));
            }
            buttons.Add(UiControls.MakeContentButton(
                UiControls.MakeIconLabel(Icons.Plus(hasActive ? _palette.TextPrimary : _palette.PrimaryBtnFg, 12), "Add Account", hasActive ? _palette.TextPrimary : _palette.PrimaryBtnFg, 12.5, FontWeights.SemiBold),
                _palette, hasActive ? ButtonVariant.Default : ButtonVariant.Primary,
                delegate { OpenAddDialog(null); }));

            RenderProviderEmptyState(
                "All your Codex accounts in one glance",
                "Link each ChatGPT / Codex account once with OAuth Link or Device Code, or import your active ~/.codex login, to check 5-hour & weekly limits, banked resets, and switch in one click.",
                buttons,
                layout);
        }

        private void RenderGrokTab(long nowMs, long nowSec, ResponsiveLayout layout)
        {
            if (_service.IsBinaryCacheWarm && (_state.grokBinary == null || !_state.grokBinary.found))
            {
                AddAlertBanner(
                    _state.grokBinary != null && !string.IsNullOrEmpty(_state.grokBinary.error)
                        ? _state.grokBinary.error
                        : "Grok CLI (grok.exe) was not found.",
                    true);
            }

            var grokAccounts = Scoring.FilterByProvider(_state.accounts, Providers.Grok);
            if (grokAccounts.Count == 0)
            {
                RenderGrokEmptyState(layout);
                return;
            }

            var sorted = Scoring.SortAccounts(grokAccounts, _state.settings.sortMode, nowSec);
            var best = Scoring.PickBestAccount(grokAccounts, nowSec);
            string activeId = _state.activeGrok != null ? _state.activeGrok.matchedAccountId : null;
            string bestId = best != null ? best.Account.id : null;

            RenderBestStrip(grokAccounts, best, activeId, Providers.Grok, nowMs, nowSec, layout);

            if (_state.settings.viewMode == "grid")
                RenderGrokCards(sorted, activeId, bestId, nowMs, layout);
            else
                RenderGrokCompactList(sorted, activeId, bestId, nowMs, layout);

            if (_state.settings.sortMode == "custom")
                AddReorderHint();
        }

        private void RenderGrokEmptyState(ResponsiveLayout layout)
        {
            var buttons = new List<Button>();
            bool hasActive = _state.activeGrok != null && _state.activeGrok.exists;
            if (hasActive)
            {
                string impLabel = HideEmails ? "Import ~/.grok (Active)" : ("Import ~/.grok (" + (_state.activeGrok.email ?? "Active") + ")");
                buttons.Add(UiControls.MakeContentButton(
                    UiControls.MakeIconLabel(Icons.Download(_palette.PrimaryBtnFg, 13), impLabel, _palette.PrimaryBtnFg, 12.5, FontWeights.SemiBold),
                    _palette, ButtonVariant.Primary, delegate { HandleImportActive(Providers.Grok); }));
            }
            buttons.Add(UiControls.MakeContentButton(
                UiControls.MakeIconLabel(Icons.Plus(hasActive ? _palette.TextPrimary : _palette.PrimaryBtnFg, 12), "Add Account", hasActive ? _palette.TextPrimary : _palette.PrimaryBtnFg, 12.5, FontWeights.SemiBold),
                _palette, hasActive ? ButtonVariant.Default : ButtonVariant.Primary,
                delegate { OpenAddDialog(null); }));
            buttons.Add(UiControls.MakeContentButton(
                UiControls.MakeIconLabel(Icons.ExternalLink(_palette.TextSecondary, 12), "grok.com/dashboard", _palette.TextSecondary, 12, FontWeights.Medium),
                _palette, ButtonVariant.Ghost, delegate { DialogHelpers.OpenExternalUrl(GrokBridge.GrokDashboardUrl); }));

            RenderProviderEmptyState(
                "All your Cursor / Grok accounts in one glance",
                "Connect each of your X Subscription accounts once via Grok CLI Device Code or OAuth Link to track your unified weekly pool, product breakdown, prepaid balance, swap ~/.grok/auth.json, and launch isolated Cursor profiles.",
                buttons,
                layout);
        }

        private void RenderProviderEmptyState(string title, string description, List<Button> buttons, ResponsiveLayout layout)
        {
            var card = MakeEmptyCardShell(layout);
            var s = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            s.Children.Add(new Border { Margin = new Thickness(0, 0, 0, 14), Child = Icons.BrandMark(46) });

            var h = UiControls.MakeText(title, 17, _palette.TextPrimary, FontWeights.SemiBold);
            h.TextWrapping = TextWrapping.Wrap;
            h.TextAlignment = TextAlignment.Center;
            h.HorizontalAlignment = HorizontalAlignment.Center;
            s.Children.Add(h);

            var p = UiControls.MakeText(description, 13, _palette.TextSecondary);
            p.TextWrapping = TextWrapping.Wrap;
            p.TextAlignment = TextAlignment.Center;
            p.Margin = new Thickness(0, 8, 0, 18);
            s.Children.Add(p);

            var btns = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            if (buttons != null)
            {
                foreach (var btn in buttons)
                {
                    if (btn == null) continue;
                    btn.Margin = new Thickness(4);
                    btns.Children.Add(btn);
                }
            }

            s.Children.Add(btns);
            card.Child = s;
            _mainContent.Children.Add(card);
        }

        private void RenderGrokCompactList(List<AccountRecord> accounts, string activeId, string bestId, long nowMs, ResponsiveLayout layout)
        {
            var panel = new Border
            {
                Background = _palette.BgSurface,
                BorderBrush = _palette.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(15),
                ClipToBounds = true
            };

            var stack = new StackPanel();
            string pctWord = _state.settings.percentDisplay == "used" ? "used" : "left";
            bool canReorder = _state.settings.sortMode == "custom";
            bool hideEmails = HideEmails;

            if (!layout.ListStacked)
            {
                var hdrBorder = new Border
                {
                    BorderBrush = _palette.BorderSubtle,
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    Padding = new Thickness(16, 10, 16, 10)
                };
                var hdrGrid = MakeGrokRowGrid();
                AddToGrid(hdrGrid, 0, UiControls.MakeText("Account", 11, _palette.TextMuted, FontWeights.SemiBold));
                AddToGrid(hdrGrid, 1, UiControls.MakeText("Weekly Pool (" + pctWord + ")", 11, _palette.TextMuted, FontWeights.SemiBold));
                AddToGrid(hdrGrid, 2, UiControls.MakeText("Breakdown", 11, _palette.TextMuted, FontWeights.SemiBold));
                var stHdr = UiControls.MakeText("Status", 11, _palette.TextMuted, FontWeights.SemiBold);
                stHdr.HorizontalAlignment = HorizontalAlignment.Right;
                stHdr.Margin = new Thickness(0, 0, 22, 0);
                AddToGrid(hdrGrid, 3, stHdr);
                hdrBorder.Child = hdrGrid;
                stack.Children.Add(hdrBorder);
            }

            for (int i = 0; i < accounts.Count; i++)
            {
                var acc = accounts[i];
                int idx = i;
                bool isActive = acc.id == activeId;
                bool isBest = acc.id == bestId;
                bool isRefreshing = acc.status == "refreshing";
                var rl = acc.snapshot != null ? acc.snapshot.rateLimits : null;
                var norm = Scoring.NormalizeWindows(rl);
                var gu = acc.snapshot != null ? acc.snapshot.grokUsage : null;

                var rowBg = isActive ? _palette.BgActiveRow : _palette.BgSurface;
                var rowHover = isActive ? _palette.BgActiveRowHover : _palette.BgSurfaceHover;

                var rowOuter = new Grid { Background = rowBg, Cursor = Cursors.Hand };
                if (isActive)
                {
                    rowOuter.Children.Add(new Border
                    {
                        Width = 3,
                        Background = _palette.Accent,
                        CornerRadius = new CornerRadius(0, 2, 2, 0),
                        HorizontalAlignment = HorizontalAlignment.Left,
                        Margin = new Thickness(0, 8, 0, 8)
                    });
                }

                var rowBorder = new Border
                {
                    BorderBrush = _palette.BorderSubtle,
                    BorderThickness = new Thickness(0, 0, 0, i < accounts.Count - 1 ? 1 : 0),
                    Padding = new Thickness(16, hideEmails ? 13 : 11, 14, hideEmails ? 13 : 11)
                };

                var grokPills = new List<UIElement>();
                if (isBest)
                {
                    var bp = UiControls.MakePill("Best", _palette.BgSubtleHover, _palette.TextPrimary);
                    bp.Margin = new Thickness(0, 2, 5, 2);
                    grokPills.Add(bp);
                }
                if (gu != null && gu.prepaidBalance.HasValue && gu.prepaidBalance.Value > 0)
                {
                    var pp = UiControls.MakePill(Scoring.FormatUsdAmount(gu.prepaidBalance), _palette.InfoSoft, _palette.Info, null, 10.5);
                    pp.Margin = new Thickness(0, 2, 5, 2);
                    pp.ToolTip = "Prepaid balance for third-party models & overages";
                    grokPills.Add(pp);
                }
                var idCell = MakeListIdentityCell(
                    acc.color,
                    acc.label,
                    Scoring.FormatPlanLabel(acc.planType, Providers.Grok),
                    grokPills,
                    !hideEmails ? (acc.email ?? "Signed-in X Subscription") : null);

                UIElement col1El, col2El;
                if (acc.status == "auth_expired")
                {
                    var exPill = UiControls.MakePill("Expired", _palette.DangerSoft, _palette.Danger);
                    exPill.HorizontalAlignment = HorizontalAlignment.Left;
                    col1El = exPill;
                    col2El = UiControls.MakeText("-", 12, _palette.TextMuted);
                }
                else if (acc.status == "error")
                {
                    var ep = UiControls.MakePill("Refresh error", _palette.DangerSoft, _palette.Danger);
                    ep.HorizontalAlignment = HorizontalAlignment.Left;
                    ep.ToolTip = acc.errorMessage;
                    col1El = ep;
                    col2El = UiControls.MakeText("-", 12, _palette.TextMuted);
                }
                else
                {
                    col1El = MakeInlineMeter(norm.WeeklyWindow, nowMs, layout.ListStacked ? 0 : 22);
                    col2El = MakeGrokBreakdownElement(gu);
                }

                var acts = new WrapPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = layout.ListStacked ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center
                };
                if (canReorder)
                {
                    var upBtn = UiControls.MakeContentButton(Icons.ArrowUp(_palette.TextSecondary, 12), _palette, ButtonVariant.Ghost, delegate { HandleMoveAccount(acc.id, -1); }, true, "Move up", 26);
                    upBtn.IsEnabled = idx > 0;
                    upBtn.Margin = new Thickness(0, 2, 2, 2);
                    acts.Children.Add(upBtn);

                    var dnBtn = UiControls.MakeContentButton(Icons.ArrowDown(_palette.TextSecondary, 12), _palette, ButtonVariant.Ghost, delegate { HandleMoveAccount(acc.id, 1); }, true, "Move down", 26);
                    dnBtn.IsEnabled = idx < accounts.Count - 1;
                    dnBtn.Margin = new Thickness(0, 2, 4, 2);
                    acts.Children.Add(dnBtn);
                }

                var refOne = UiControls.MakeContentButton(
                    isRefreshing ? (object)UiControls.MakeText("…", 12, _palette.TextSecondary) : Icons.Refresh(_palette.TextSecondary, 13),
                    _palette, ButtonVariant.Ghost, delegate { TriggerRefreshOne(acc.id); }, true, "Refresh account", 28);
                refOne.IsEnabled = !isRefreshing;
                refOne.Opacity = isRefreshing ? 1.0 : 0.45;
                refOne.Margin = new Thickness(0, 2, 6, 2);
                acts.Children.Add(refOne);

                if (_state.cursorBinary != null && _state.cursorBinary.found)
                {
                    var curBtn = UiControls.MakeContentButton(
                        UiControls.MakeIconLabel(Icons.ExternalLink(_palette.TextSecondary, 11), "Cursor", _palette.TextSecondary, 11.5, FontWeights.Medium),
                        _palette, ButtonVariant.Ghost, delegate { HandleLaunchCursorProfile(acc.id, acc.label); },
                        true, "Open Cursor for " + acc.label);
                    curBtn.Margin = new Thickness(0, 2, 6, 2);
                    acts.Children.Add(curBtn);
                }

                if (acc.status == "auth_expired")
                {
                    var reBtn = UiControls.MakeButton("Re-auth", _palette, ButtonVariant.Danger, delegate { OpenAddDialog(acc); }, true);
                    reBtn.MinWidth = 74;
                    reBtn.Margin = new Thickness(0, 2, 0, 2);
                    acts.Children.Add(reBtn);
                }
                else if (isActive)
                {
                    var actPill = UiControls.MakeActiveBadge(_palette, 74);
                    actPill.ToolTip = "Currently active in ~/.grok/auth.json";
                    actPill.Margin = new Thickness(0, 2, 0, 2);
                    acts.Children.Add(actPill);
                }
                else
                {
                    var swBtn = UiControls.MakeButton(
                        _switchingId == acc.id ? "…" : "Switch",
                        _palette, ButtonVariant.Default, delegate { HandleSetActive(acc.id); }, true,
                        "Set active in ~/.grok/auth.json");
                    swBtn.MinWidth = 74;
                    swBtn.IsEnabled = _switchingId == null;
                    swBtn.Margin = new Thickness(0, 2, 0, 2);
                    acts.Children.Add(swBtn);
                }

                var chevron = new Border
                {
                    Margin = new Thickness(8, 2, 0, 2),
                    Opacity = 0.28,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = Icons.ChevronRight(_palette.TextSecondary, 13)
                };
                acts.Children.Add(chevron);

                if (layout.ListStacked)
                {
                    rowBorder.Child = BuildStackedListRow(idCell, acts, "Weekly Pool (" + pctWord + ")", col1El, "Breakdown", col2El, layout.CompactTabs);
                }
                else
                {
                    var g = MakeGrokRowGrid();
                    AddToGrid(g, 0, idCell);
                    AddToGrid(g, 1, col1El);
                    AddToGrid(g, 2, col2El);
                    AddToGrid(g, 3, acts);
                    rowBorder.Child = g;
                }
                rowOuter.Children.Add(rowBorder);

                rowOuter.MouseEnter += delegate
                {
                    rowOuter.Background = rowHover;
                    refOne.Opacity = 1.0;
                    chevron.Opacity = 0.85;
                };
                rowOuter.MouseLeave += delegate
                {
                    rowOuter.Background = rowBg;
                    if (!isRefreshing) refOne.Opacity = 0.45;
                    chevron.Opacity = 0.28;
                };
                rowOuter.MouseLeftButtonUp += delegate (object s, MouseButtonEventArgs e)
                {
                    var dep = e.OriginalSource as DependencyObject;
                    while (dep != null && dep != rowOuter)
                    {
                        if (dep is Button) return;
                        dep = VisualTreeHelper.GetParent(dep);
                    }
                    OpenDetailDialog(acc.id);
                };

                stack.Children.Add(rowOuter);
            }

            panel.Child = stack;
            _mainContent.Children.Add(panel);
        }

        private FrameworkElement MakeGrokBreakdownElement(GrokUsageSnapshot gu)
        {
            if (gu == null) return UiControls.MakeText("-", 12, _palette.TextMuted);
            if (gu.productUsage == null || gu.productUsage.Count == 0)
            {
                string lbl = gu.creditUsagePercent <= 0 ? "Fresh weekly pool" : "Unified pool";
                return UiControls.MakeText(lbl, 12, _palette.TextMuted);
            }

            var wrap = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            int shown = Math.Min(2, gu.productUsage.Count);
            for (int i = 0; i < shown; i++)
            {
                var p = gu.productUsage[i];
                var pill = UiControls.MakePill(
                    string.Format("{0} {1}%", Scoring.FormatGrokProductName(p.product), p.usagePercent),
                    _palette.BgSubtle, _palette.TextSecondary, null, 10.5);
                pill.Margin = new Thickness(0, 2, 5, 2);
                wrap.Children.Add(pill);
            }
            if (gu.productUsage.Count > 2)
            {
                var more = UiControls.MakeText("+" + (gu.productUsage.Count - 2), 11, _palette.TextMuted);
                more.Margin = new Thickness(2, 2, 0, 2);
                wrap.Children.Add(more);
            }
            return wrap;
        }

        private Grid MakeGrokRowGrid()
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.85, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.20, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.25, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            return g;
        }

        private void RenderGrokCards(List<AccountRecord> accounts, string activeId, string bestId, long nowMs, ResponsiveLayout layout)
        {
            bool canReorder = _state.settings.sortMode == "custom";
            bool hideEmails = HideEmails;
            int cols = layout.CardCols;
            int rows = (int)Math.Ceiling(accounts.Count / (double)cols);

            var grid = new Grid();
            for (int c = 0; c < cols; c++)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                if (c < cols - 1) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            }
            for (int r = 0; r < rows; r++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                if (r < rows - 1) grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(12) });
            }

            for (int i = 0; i < accounts.Count; i++)
            {
                var acc = accounts[i];
                int idx = i;
                bool isActive = acc.id == activeId;
                bool isBest = acc.id == bestId;
                bool isRefreshing = acc.status == "refreshing";
                var rl = acc.snapshot != null ? acc.snapshot.rateLimits : null;
                var norm = Scoring.NormalizeWindows(rl);
                var gu = acc.snapshot != null ? acc.snapshot.grokUsage : null;

                var normalBg = isActive ? _palette.BgActiveRow : _palette.BgSurface;
                var hoverBg = isActive ? _palette.BgActiveRowHover : _palette.BgSurfaceHover;
                var normalBorder = isActive ? _palette.AccentBorder : _palette.BorderSubtle;

                var card = new Border
                {
                    Background = normalBg,
                    BorderBrush = normalBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(15),
                    Padding = new Thickness(16, 15, 16, 13),
                    Cursor = Cursors.Hand
                };
                var body = new Grid();
                body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                var hdrStack = new StackPanel();
                var topRow = new DockPanel();
                var rightBadges = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
                if (gu != null && gu.prepaidBalance.HasValue && gu.prepaidBalance.Value > 0)
                {
                    var pp = UiControls.MakePill(Scoring.FormatUsdAmount(gu.prepaidBalance), _palette.InfoSoft, _palette.Info, null, 10.5);
                    pp.Margin = new Thickness(0, 1, isBest ? 5 : 0, 1);
                    rightBadges.Children.Add(pp);
                }
                if (isBest)
                {
                    var bp = UiControls.MakePill("Best", _palette.BgSubtleHover, _palette.TextPrimary);
                    bp.Margin = new Thickness(0, 1, 0, 1);
                    rightBadges.Children.Add(bp);
                }
                if (rightBadges.Children.Count > 0)
                {
                    DockPanel.SetDock(rightBadges, Dock.Right);
                    topRow.Children.Add(rightBadges);
                }

                topRow.Children.Add(MakeCardTitleGroup(acc.color, acc.label, Scoring.FormatPlanLabel(acc.planType, Providers.Grok)));
                hdrStack.Children.Add(topRow);

                if (!hideEmails)
                {
                    var emailTb = UiControls.MakeText(acc.email ?? "Signed-in X Subscription", 12, _palette.TextMuted, null, false, true);
                    emailTb.Margin = new Thickness(16, 2, 0, 12);
                    emailTb.HorizontalAlignment = HorizontalAlignment.Left;
                    hdrStack.Children.Add(emailTb);
                }
                else
                {
                    topRow.Margin = new Thickness(0, 0, 0, 12);
                }
                Grid.SetRow(hdrStack, 0);
                body.Children.Add(hdrStack);

                var midStack = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
                if (acc.status == "auth_expired")
                {
                    midStack.Children.Add(MakeCardErrorBanner("Session expired", "Re-auth", ButtonVariant.Danger, delegate { OpenAddDialog(acc); }));
                }
                else if (acc.status == "error")
                {
                    var eb = MakeCardErrorBanner("Refresh failed", "Retry", ButtonVariant.Default, delegate { TriggerRefreshOne(acc.id); });
                    eb.ToolTip = acc.errorMessage;
                    midStack.Children.Add(eb);
                }
                else
                {
                    midStack.Children.Add(MakeCardMeter(norm.WeeklyWindow, "7d", nowMs));
                    var brWrap = new Border { Margin = new Thickness(0, 9, 0, 12), Child = MakeGrokBreakdownElement(gu) };
                    midStack.Children.Add(brWrap);
                }
                Grid.SetRow(midStack, 1);
                body.Children.Add(midStack);

                var foot = new DockPanel { LastChildFill = true };
                var rightFoot = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
                if (_state.cursorBinary != null && _state.cursorBinary.found)
                {
                    var curBtn = UiControls.MakeContentButton(
                        UiControls.MakeIconLabel(Icons.ExternalLink(_palette.TextSecondary, 11), "Cursor", _palette.TextSecondary, 11.5, FontWeights.Medium),
                        _palette, ButtonVariant.Ghost, delegate { HandleLaunchCursorProfile(acc.id, acc.label); },
                        true, "Open Cursor for " + acc.label);
                    curBtn.Margin = new Thickness(0, 2, 6, 2);
                    rightFoot.Children.Add(curBtn);
                }
                if (isActive)
                {
                    var pill = UiControls.MakeActiveBadge(_palette, 74);
                    pill.ToolTip = "Currently active in ~/.grok/auth.json";
                    pill.Margin = new Thickness(0, 2, 0, 2);
                    rightFoot.Children.Add(pill);
                }
                else
                {
                    var sw = UiControls.MakeButton(
                        _switchingId == acc.id ? "…" : "Switch",
                        _palette, ButtonVariant.Default, delegate { HandleSetActive(acc.id); }, true);
                    sw.MinWidth = 74;
                    sw.IsEnabled = _switchingId == null && acc.status != "auth_expired";
                    sw.Margin = new Thickness(0, 2, 0, 2);
                    rightFoot.Children.Add(sw);
                }
                DockPanel.SetDock(rightFoot, Dock.Right);
                foot.Children.Add(rightFoot);

                var leftFoot = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var rf = UiControls.MakeContentButton(
                    isRefreshing ? (object)UiControls.MakeText("…", 12, _palette.TextSecondary) : Icons.Refresh(_palette.TextSecondary, 13),
                    _palette, ButtonVariant.Ghost, delegate { TriggerRefreshOne(acc.id); }, true, "Refresh", 28);
                rf.IsEnabled = !isRefreshing;
                rf.Opacity = isRefreshing ? 1.0 : 0.55;
                rf.Margin = new Thickness(0, 2, 0, 2);
                leftFoot.Children.Add(rf);

                if (canReorder)
                {
                    var up = UiControls.MakeContentButton(Icons.ArrowUp(_palette.TextSecondary, 12), _palette, ButtonVariant.Ghost, delegate { HandleMoveAccount(acc.id, -1); }, true, "Move up", 26);
                    up.IsEnabled = idx > 0;
                    up.Margin = new Thickness(0, 2, 0, 2);
                    leftFoot.Children.Add(up);
                    var dn = UiControls.MakeContentButton(Icons.ArrowDown(_palette.TextSecondary, 12), _palette, ButtonVariant.Ghost, delegate { HandleMoveAccount(acc.id, 1); }, true, "Move down", 26);
                    dn.IsEnabled = idx < accounts.Count - 1;
                    dn.Margin = new Thickness(0, 2, 0, 2);
                    leftFoot.Children.Add(dn);
                }

                var detailsHint = UiControls.MakeText("Details", 11.5, _palette.TextMuted);
                detailsHint.Margin = new Thickness(4, 2, 0, 2);
                detailsHint.Opacity = 0.0;
                leftFoot.Children.Add(detailsHint);

                foot.Children.Add(leftFoot);
                Grid.SetRow(foot, 2);
                body.Children.Add(foot);
                card.Child = body;

                card.MouseEnter += delegate
                {
                    card.Background = hoverBg;
                    if (!isActive) card.BorderBrush = _palette.BorderStrong;
                    rf.Opacity = 1.0;
                    detailsHint.Opacity = 0.85;
                };
                card.MouseLeave += delegate
                {
                    card.Background = normalBg;
                    card.BorderBrush = normalBorder;
                    if (!isRefreshing) rf.Opacity = 0.55;
                    detailsHint.Opacity = 0.0;
                };
                card.MouseLeftButtonUp += delegate (object s, MouseButtonEventArgs e)
                {
                    var dep = e.OriginalSource as DependencyObject;
                    while (dep != null && dep != card)
                    {
                        if (dep is Button) return;
                        dep = VisualTreeHelper.GetParent(dep);
                    }
                    OpenDetailDialog(acc.id);
                };

                Grid.SetColumn(card, (i % cols) * 2);
                Grid.SetRow(card, (i / cols) * 2);
                grid.Children.Add(card);
            }

            _mainContent.Children.Add(grid);
        }

        private void RenderAntigravityTab(long nowMs, long nowSec, ResponsiveLayout layout)
        {
            var agAccountsRaw = Scoring.FilterByProvider(_state.accounts, Providers.Antigravity);
            bool agCliFound = _state.antigravityBinary != null && _state.antigravityBinary.found;
            bool agDesktopFound = AntigravityBridge.FindAntigravityDesktopExecutable(_state.settings.customAntigravityPath) != null;

            if (_service.IsBinaryCacheWarm && !agCliFound)
            {
                AddAlertBanner(
                    _state.antigravityBinary != null && !string.IsNullOrEmpty(_state.antigravityBinary.error)
                        ? _state.antigravityBinary.error
                        : "Antigravity CLI (agy.exe) not found. Install it for automatic live quota sync.",
                    true);
            }

            if (agAccountsRaw.Count == 0)
            {
                RenderAntigravityEmptyState(agCliFound, layout);
                return;
            }

            var agAccounts = Scoring.SortAccounts(agAccountsRaw, _state.settings.sortMode, nowSec);
            RenderAntigravitySummaryStrip(agAccounts, agCliFound, agDesktopFound, nowMs, nowSec, layout);

            foreach (var errAcc in agAccounts)
            {
                if (errAcc.status == "error" && !string.IsNullOrEmpty(errAcc.errorMessage))
                {
                    AddAlertBanner(errAcc.label + ": " + errAcc.errorMessage, false);
                }
            }

            if (_state.settings.viewMode == "grid")
                RenderAntigravityCards(agAccounts, agCliFound, agDesktopFound, nowMs, layout);
            else
                RenderAntigravityCompactList(agAccounts, agCliFound, agDesktopFound, nowMs, layout);

            if (_state.settings.sortMode == "custom" && agAccounts.Count > 1)
                AddReorderHint();
        }

        private void RenderAntigravitySummaryStrip(
            List<AccountRecord> agAccounts,
            bool agCliFound,
            bool agDesktopFound,
            long nowMs,
            long nowSec,
            ResponsiveLayout layout)
        {
            var rightGroup = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            int readyCount = Scoring.CountReadyAccounts(agAccounts, nowSec);
            if (agAccounts.Count > 0)
            {
                var readyPill = UiControls.MakePill(
                    string.Format("{0}/{1} ready", readyCount, agAccounts.Count),
                    _palette.BgSubtle,
                    readyCount > 0 ? _palette.TextSecondary : _palette.Warn);
                readyPill.Margin = new Thickness(0, 2, 0, 2);
                rightGroup.Children.Add(readyPill);

                double totalCredits = 0;
                bool hasCredits = false;
                foreach (var a in agAccounts)
                {
                    var info = a.snapshot != null ? a.snapshot.antigravityUsage : null;
                    if (info != null && info.aiCreditsRemaining.HasValue && info.aiCreditsRemaining.Value > 0)
                    {
                        totalCredits += info.aiCreditsRemaining.Value;
                        hasCredits = true;
                    }
                }
                if (hasCredits)
                {
                    var credPill = UiControls.MakeIconPill(
                        Icons.Zap(_palette.Info, 10.5),
                        "AI Credits: " + totalCredits.ToString("0.##", CultureInfo.InvariantCulture),
                        _palette.InfoSoft, _palette.Info, null, 11);
                    credPill.Margin = new Thickness(6, 2, 0, 2);
                    rightGroup.Children.Add(credPill);
                }

                rightGroup.Children.Add(new Border
                {
                    Width = 1,
                    Height = 16,
                    Background = _palette.BorderSubtle,
                    Margin = new Thickness(10, 2, 10, 2),
                    VerticalAlignment = VerticalAlignment.Center
                });

                if (readyCount == 0 && agCliFound)
                {
                    var syncBtn = UiControls.MakeContentButton(
                        UiControls.MakeIconLabel(Icons.Refresh(_palette.Accent, 11), _syncingAntigravity ? "Syncing…" : "Refresh", _palette.Accent, 12, FontWeights.SemiBold),
                        _palette, ButtonVariant.SoftAccent, delegate { TriggerSyncAntigravityLive(); }, true, "Sync live Antigravity quota");
                    syncBtn.MinWidth = 84;
                    syncBtn.IsEnabled = !_syncingAntigravity;
                    syncBtn.Margin = new Thickness(0, 2, 0, 2);
                    rightGroup.Children.Add(syncBtn);
                }
                else if (agDesktopFound || agCliFound)
                {
                    var openBtn = UiControls.MakeContentButton(
                        UiControls.MakeIconLabel(Icons.ExternalLink(_palette.Accent, 11), "Open", _palette.Accent, 12, FontWeights.SemiBold),
                        _palette, ButtonVariant.SoftAccent, delegate
                        {
                            try { AntigravityBridge.LaunchAntigravity(_state.settings.customAntigravityPath); }
                            catch (Exception ex) { ShowToast(ex.Message, true); }
                        }, true, "Open Google Antigravity");
                    openBtn.MinWidth = 84;
                    openBtn.Margin = new Thickness(0, 2, 0, 2);
                    rightGroup.Children.Add(openBtn);
                }
                else
                {
                    var editBtn = UiControls.MakeContentButton(
                        UiControls.MakeIconLabel(Icons.Edit(_palette.Accent, 11), "Update", _palette.Accent, 12, FontWeights.SemiBold),
                        _palette, ButtonVariant.SoftAccent, delegate { OpenAntigravityEditor(agAccounts[0]); }, true, "Update quota snapshot");
                    editBtn.MinWidth = 84;
                    editBtn.Margin = new Thickness(0, 2, 0, 2);
                    rightGroup.Children.Add(editBtn);
                }
            }

            var left = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var best = Scoring.PickBestAccount(agAccounts, nowSec);
            var primary = best != null ? best.Account : agAccounts[0];
            var rl = primary.snapshot != null ? primary.snapshot.rateLimits : null;
            var norm = Scoring.NormalizeWindows(rl);
            RateLimitSnapshot partnerRl = null;
            if (primary.snapshot != null && primary.snapshot.rateLimitsByLimitId != null)
                primary.snapshot.rateLimitsByLimitId.TryGetValue("partner", out partnerRl);
            var pNorm = Scoring.NormalizeWindows(partnerRl);

            if (readyCount == 0)
            {
                long? soonestTs = Scoring.GetNextResetTimestamp(primary, nowSec);
                var cd = Scoring.FormatResetCountdown(soonestTs, nowMs);
                bool isDue = cd != null && cd.IsPast;
                left.Children.Add(new Border { Margin = new Thickness(0, 2, 6, 2), VerticalAlignment = VerticalAlignment.Center, Child = Icons.Clock(isDue ? _palette.Info : _palette.Warn, 13) });

                var eye = UiControls.MakeText(cd != null ? (isDue ? "Reset due" : "Next reset") : "Status", 12, _palette.TextMuted, FontWeights.Medium);
                eye.Margin = new Thickness(0, 2, 10, 2);
                left.Children.Add(eye);

                var dot = UiControls.MakeDot(_palette.SwatchBrush(primary.color), 8);
                dot.Margin = new Thickness(0, 2, 7, 2);
                left.Children.Add(dot);

                var name = UiControls.MakeText(primary.label, 13, _palette.TextPrimary, FontWeights.SemiBold);
                name.Margin = new Thickness(0, 2, 10, 2);
                left.Children.Add(name);

                var cdTb = UiControls.MakeText(
                    cd != null
                        ? (isDue ? ("passed " + cd.ExactLocal + " · click Refresh") : ("in " + cd.Label + " · " + cd.ExactLocal))
                        : "Sync to refresh live quota",
                    12.5, isDue ? _palette.Info : _palette.TextSecondary);
                cdTb.Margin = new Thickness(0, 2, 0, 2);
                if (soonestTs.HasValue && cd != null)
                {
                    long capturedTs = soonestTs.Value;
                    _countdownUpdaters.Add(delegate (long tickMs)
                    {
                        var nextCd = Scoring.FormatResetCountdown(capturedTs, tickMs);
                        if (nextCd != null)
                        {
                            eye.Text = nextCd.IsPast ? "Reset due" : "Next reset";
                            cdTb.Text = nextCd.IsPast ? ("passed " + nextCd.ExactLocal + " · click Refresh") : ("in " + nextCd.Label + " · " + nextCd.ExactLocal);
                            cdTb.Foreground = nextCd.IsPast ? _palette.Info : _palette.TextSecondary;
                        }
                    });
                }
                left.Children.Add(cdTb);
            }
            else
            {
                left.Children.Add(new Border { Margin = new Thickness(0, 2, 6, 2), VerticalAlignment = VerticalAlignment.Center, Child = Icons.Sparkles(_palette.Accent, 13) });

                var eye = UiControls.MakeText("Best right now", 12, _palette.TextMuted, FontWeights.Medium);
                eye.Margin = new Thickness(0, 2, 10, 2);
                left.Children.Add(eye);

                var dot = UiControls.MakeDot(_palette.SwatchBrush(primary.color), 8);
                dot.Margin = new Thickness(0, 2, 7, 2);
                left.Children.Add(dot);

                var name = UiControls.MakeText(primary.label, 13, _palette.TextPrimary, FontWeights.SemiBold);
                name.Margin = new Thickness(0, 2, 10, 2);
                left.Children.Add(name);

                var reasonTb = UiControls.MakeText(BuildAntigravitySummaryReason(norm, pNorm), 12.5, _palette.TextSecondary);
                reasonTb.Margin = new Thickness(0, 2, 0, 2);
                left.Children.Add(reasonTb);
            }

            _mainContent.Children.Add(BuildSummaryStripShell(left, rightGroup, layout.StripStacked));
        }

        private string BuildAntigravitySummaryReason(NormalizedRateWindows gNorm, NormalizedRateWindows pNorm)
        {
            bool showUsed = _state != null && _state.settings != null && _state.settings.percentDisplay == "used";
            var parts = new List<string>();
            int? gShort = showUsed ? Scoring.GetUsedPercent(gNorm.ShortWindow) : Scoring.GetRemainingPercent(gNorm.ShortWindow);
            int? gWeek = showUsed ? Scoring.GetUsedPercent(gNorm.WeeklyWindow) : Scoring.GetRemainingPercent(gNorm.WeeklyWindow);
            int? pShort = showUsed ? Scoring.GetUsedPercent(pNorm.ShortWindow) : Scoring.GetRemainingPercent(pNorm.ShortWindow);

            if (gShort.HasValue)
                parts.Add(string.Format("Gemini {0}% 5h", gShort.Value));
            else if (gWeek.HasValue)
                parts.Add(string.Format("Gemini {0}% 7d", gWeek.Value));

            if (pShort.HasValue)
                parts.Add(string.Format("Partner {0}%", pShort.Value));
            else if (gWeek.HasValue && gShort.HasValue)
                parts.Add(string.Format("{0}% 7d", gWeek.Value));

            if (parts.Count == 0) return "Ready";
            return string.Join(" · ", parts) + (showUsed ? " used" : "");
        }

        private void RenderAntigravityEmptyState(bool agCliFound, ResponsiveLayout layout)
        {
            var buttons = new List<Button>();
            if (agCliFound)
            {
                var syncBtn = UiControls.MakeContentButton(
                    UiControls.MakeIconLabel(Icons.Refresh(_palette.PrimaryBtnFg, 13), _syncingAntigravity ? "Syncing Live…" : "Sync Live Antigravity", _palette.PrimaryBtnFg, 12.5, FontWeights.SemiBold),
                    _palette, ButtonVariant.Primary, delegate { TriggerSyncAntigravityLive(); });
                syncBtn.IsEnabled = !_syncingAntigravity;
                buttons.Add(syncBtn);
            }
            buttons.Add(UiControls.MakeContentButton(
                UiControls.MakeIconLabel(Icons.Plus(agCliFound ? _palette.TextPrimary : _palette.PrimaryBtnFg, 12), "Add Account", agCliFound ? _palette.TextPrimary : _palette.PrimaryBtnFg, 12.5, FontWeights.SemiBold),
                _palette, agCliFound ? ButtonVariant.Default : ButtonVariant.Primary, delegate { OpenAddDialog(null); }));

            RenderProviderEmptyState(
                "All your Antigravity accounts in one glance",
                agCliFound
                    ? "Pulls your live Gemini & Partner (Claude / GPT) 5-hour and weekly quotas directly via Antigravity CLI, automatically sharing your existing Antigravity Desktop sign-in with zero manual entry."
                    : "Install Google Antigravity CLI (agy) for automatic live syncing, or log/paste your quota snapshot manually.",
                buttons,
                layout);
        }

        private void RenderAntigravityCompactList(
            List<AccountRecord> agAccounts,
            bool agCliFound,
            bool agDesktopFound,
            long nowMs,
            ResponsiveLayout layout)
        {
            var panel = new Border
            {
                Background = _palette.BgSurface,
                BorderBrush = _palette.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(15),
                ClipToBounds = true
            };

            var stack = new StackPanel();
            string pctWord = _state.settings.percentDisplay == "used" ? "used" : "left";
            bool canReorder = _state.settings.sortMode == "custom" && agAccounts.Count > 1;
            bool hideEmails = HideEmails;
            bool multiAccounts = agAccounts.Count > 1;

            if (!layout.ListStacked)
            {
                var hdrBorder = new Border
                {
                    BorderBrush = _palette.BorderSubtle,
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    Padding = new Thickness(16, 10, 16, 10)
                };
                var hdrGrid = MakeListRowGrid();
                AddToGrid(hdrGrid, 0, UiControls.MakeText(multiAccounts ? "Account / Model Group" : "Model Group", 11, _palette.TextMuted, FontWeights.SemiBold));
                AddToGrid(hdrGrid, 1, UiControls.MakeText("5-Hour (" + pctWord + ")", 11, _palette.TextMuted, FontWeights.SemiBold));
                AddToGrid(hdrGrid, 2, UiControls.MakeText("Weekly (" + pctWord + ")", 11, _palette.TextMuted, FontWeights.SemiBold));
                var stHdr = UiControls.MakeText("Status", 11, _palette.TextMuted, FontWeights.SemiBold);
                stHdr.HorizontalAlignment = HorizontalAlignment.Right;
                stHdr.Margin = new Thickness(0, 0, 22, 0);
                AddToGrid(hdrGrid, 3, stHdr);
                hdrBorder.Child = hdrGrid;
                stack.Children.Add(hdrBorder);
            }

            for (int i = 0; i < agAccounts.Count; i++)
            {
                var acc = agAccounts[i];
                bool isRefreshing = acc.status == "refreshing" || _syncingAntigravity;
                var rl = acc.snapshot != null ? acc.snapshot.rateLimits : null;
                var gNorm = Scoring.NormalizeWindows(rl);
                RateLimitSnapshot partnerRl = null;
                if (acc.snapshot != null && acc.snapshot.rateLimitsByLimitId != null)
                    acc.snapshot.rateLimitsByLimitId.TryGetValue("partner", out partnerRl);
                var pNorm = Scoring.NormalizeWindows(partnerRl);
                var agInfo = acc.snapshot != null ? acc.snapshot.antigravityUsage : null;
                bool isLiveSource = agInfo != null && AntigravityBridge.IsLiveUpdateSource(agInfo.updateSource);

                bool customName = !string.IsNullOrWhiteSpace(acc.label) &&
                    !string.Equals(acc.label, "Antigravity", StringComparison.OrdinalIgnoreCase);
                string geminiTitle = (multiAccounts || customName) ? (acc.label + " · Gemini") : "Gemini Models";
                string partnerTitle = (multiAccounts || customName) ? (acc.label + " · Partner") : "Partner Models";
                string partnerDotColor = string.Equals(acc.color, "violet", StringComparison.OrdinalIgnoreCase) ? "cyan" : "violet";

                stack.Children.Add(MakeAntigravityListRow(
                    acc,
                    i,
                    agAccounts.Count,
                    canReorder,
                    geminiTitle,
                    Scoring.FormatPlanLabel(acc.planType, Providers.Antigravity),
                    acc.color,
                    isLiveSource ? "Live" : null,
                    !hideEmails ? (acc.email ?? "Google Antigravity account") : null,
                    gNorm,
                    true,
                    true,
                    isRefreshing,
                    agCliFound,
                    agDesktopFound,
                    nowMs,
                    layout));

                bool hasNextRow = i < agAccounts.Count - 1;
                stack.Children.Add(MakeAntigravityListRow(
                    acc,
                    i,
                    agAccounts.Count,
                    false,
                    partnerTitle,
                    "Claude / GPT",
                    partnerDotColor,
                    null,
                    null,
                    pNorm,
                    false,
                    hasNextRow,
                    isRefreshing,
                    agCliFound,
                    agDesktopFound,
                    nowMs,
                    layout));
            }

            panel.Child = stack;
            _mainContent.Children.Add(panel);
        }

        private Grid MakeAntigravityListRow(
            AccountRecord acc,
            int idx,
            int totalAccounts,
            bool canReorder,
            string title,
            string subTag,
            string dotColor,
            string badgeText,
            string emailSubtitle,
            NormalizedRateWindows norm,
            bool isPrimaryRow,
            bool hasBottomDivider,
            bool isRefreshing,
            bool agCliFound,
            bool agDesktopFound,
            long nowMs,
            ResponsiveLayout layout)
        {
            bool hideEmails = HideEmails;
            string pctWord = _state.settings.percentDisplay == "used" ? "used" : "left";
            var rowBg = isPrimaryRow ? _palette.BgActiveRow : _palette.BgSurface;
            var rowHover = isPrimaryRow ? _palette.BgActiveRowHover : _palette.BgSurfaceHover;

            var rowOuter = new Grid { Background = rowBg, Cursor = Cursors.Hand };
            if (isPrimaryRow)
            {
                rowOuter.Children.Add(new Border
                {
                    Width = 3,
                    Background = _palette.Accent,
                    CornerRadius = new CornerRadius(0, 2, 2, 0),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(0, 8, 0, 8)
                });
            }

            var rowBorder = new Border
            {
                BorderBrush = _palette.BorderSubtle,
                BorderThickness = new Thickness(0, 0, 0, hasBottomDivider ? 1 : 0),
                Padding = new Thickness(16, hideEmails ? 13 : 11, 14, hideEmails ? 13 : 11)
            };

            var agPills = new List<UIElement>();
            if (!string.IsNullOrEmpty(badgeText))
            {
                var livePill = UiControls.MakePill(badgeText, _palette.BgSubtleHover, _palette.TextPrimary);
                livePill.Margin = new Thickness(0, 2, 5, 2);
                string ver = (_state.antigravityBinary != null && !string.IsNullOrEmpty(_state.antigravityBinary.version))
                    ? _state.antigravityBinary.version
                    : "agy CLI";
                livePill.ToolTip = "Live synced via " + ver + " · Updated " + Scoring.FormatTimeAgo(acc.lastSyncedAt, nowMs);
                agPills.Add(livePill);
            }
            var idCell = MakeListIdentityCell(dotColor, title, subTag, agPills, emailSubtitle);

            UIElement col1El, col2El;
            if (isPrimaryRow && acc.status == "error" && norm.ShortWindow == null && norm.WeeklyWindow == null)
            {
                var ep = UiControls.MakePill("Refresh error", _palette.DangerSoft, _palette.Danger);
                ep.HorizontalAlignment = HorizontalAlignment.Left;
                ep.ToolTip = acc.errorMessage;
                col1El = ep;
                col2El = UiControls.MakeText("-", 12, _palette.TextMuted);
            }
            else
            {
                col1El = MakeInlineMeter(norm.ShortWindow, nowMs, layout.ListStacked ? 0 : 22);
                col2El = MakeInlineMeter(norm.WeeklyWindow, nowMs, layout.ListStacked ? 0 : 22);
            }

            var acts = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = layout.ListStacked ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (canReorder)
            {
                var upBtn = UiControls.MakeContentButton(Icons.ArrowUp(_palette.TextSecondary, 12), _palette, ButtonVariant.Ghost, delegate { HandleMoveAccount(acc.id, -1); }, true, "Move up", 26);
                upBtn.IsEnabled = idx > 0;
                upBtn.Margin = new Thickness(0, 2, 2, 2);
                acts.Children.Add(upBtn);

                var dnBtn = UiControls.MakeContentButton(Icons.ArrowDown(_palette.TextSecondary, 12), _palette, ButtonVariant.Ghost, delegate { HandleMoveAccount(acc.id, 1); }, true, "Move down", 26);
                dnBtn.IsEnabled = idx < totalAccounts - 1;
                dnBtn.Margin = new Thickness(0, 2, 4, 2);
                acts.Children.Add(dnBtn);
            }

            string refreshTip = agCliFound
                ? ("Synced " + Scoring.FormatTimeAgo(acc.lastSyncedAt, nowMs) + " · click to refresh live")
                : "Update Antigravity quota snapshot";
            var refOne = UiControls.MakeContentButton(
                isRefreshing ? (object)UiControls.MakeText("…", 12, _palette.TextSecondary) : Icons.Refresh(_palette.TextSecondary, 13),
                _palette, ButtonVariant.Ghost, delegate
                {
                    if (agCliFound) TriggerRefreshOne(acc.id);
                    else OpenAntigravityEditor(acc);
                }, true, refreshTip, 28);
            refOne.IsEnabled = !isRefreshing;
            refOne.Opacity = isRefreshing ? 1.0 : 0.45;
            refOne.Margin = new Thickness(0, 2, 6, 2);
            acts.Children.Add(refOne);

            if (isPrimaryRow)
            {
                var actPill = UiControls.MakeActiveBadge(_palette, 74);
                actPill.ToolTip = agCliFound
                    ? ("Synced " + Scoring.FormatTimeAgo(acc.lastSyncedAt, nowMs) + " via Antigravity CLI")
                    : "Tracked Antigravity quota";
                actPill.Margin = new Thickness(0, 2, 0, 2);
                acts.Children.Add(actPill);
            }
            else if (agDesktopFound || agCliFound)
            {
                var openBtn = UiControls.MakeButton("Open", _palette, ButtonVariant.Default, delegate
                {
                    try { AntigravityBridge.LaunchAntigravity(_state.settings.customAntigravityPath); }
                    catch (Exception ex) { ShowToast(ex.Message, true); }
                }, true, "Open Google Antigravity");
                openBtn.MinWidth = 74;
                openBtn.Margin = new Thickness(0, 2, 0, 2);
                acts.Children.Add(openBtn);
            }
            else
            {
                var editBtn = UiControls.MakeButton("Edit", _palette, ButtonVariant.Default, delegate { OpenAntigravityEditor(acc); }, true, "Update quota snapshot");
                editBtn.MinWidth = 74;
                editBtn.Margin = new Thickness(0, 2, 0, 2);
                acts.Children.Add(editBtn);
            }

            var chevron = new Border
            {
                Margin = new Thickness(8, 2, 0, 2),
                Opacity = 0.28,
                VerticalAlignment = VerticalAlignment.Center,
                Child = Icons.ChevronRight(_palette.TextSecondary, 13)
            };
            acts.Children.Add(chevron);

            if (layout.ListStacked)
            {
                rowBorder.Child = BuildStackedListRow(idCell, acts, "5-Hour (" + pctWord + ")", col1El, "Weekly (" + pctWord + ")", col2El, layout.CompactTabs);
            }
            else
            {
                var g = MakeListRowGrid();
                AddToGrid(g, 0, idCell);
                AddToGrid(g, 1, col1El);
                AddToGrid(g, 2, col2El);
                AddToGrid(g, 3, acts);
                rowBorder.Child = g;
            }
            rowOuter.Children.Add(rowBorder);

            rowOuter.MouseEnter += delegate
            {
                rowOuter.Background = rowHover;
                refOne.Opacity = 1.0;
                chevron.Opacity = 0.85;
            };
            rowOuter.MouseLeave += delegate
            {
                rowOuter.Background = rowBg;
                if (!isRefreshing) refOne.Opacity = 0.45;
                chevron.Opacity = 0.28;
            };
            rowOuter.MouseLeftButtonUp += delegate (object s, MouseButtonEventArgs e)
            {
                var dep = e.OriginalSource as DependencyObject;
                while (dep != null && dep != rowOuter)
                {
                    if (dep is Button) return;
                    dep = VisualTreeHelper.GetParent(dep);
                }
                OpenDetailDialog(acc.id);
            };

            return rowOuter;
        }

        private void RenderAntigravityCards(
            List<AccountRecord> agAccounts,
            bool agCliFound,
            bool agDesktopFound,
            long nowMs,
            ResponsiveLayout layout)
        {
            bool hideEmails = HideEmails;
            bool multiAccounts = agAccounts.Count > 1;
            int totalCards = agAccounts.Count * 2;
            int cols = Math.Max(1, Math.Min(layout.CardCols, totalCards <= 2 ? 2 : layout.CardCols));
            int rows = (int)Math.Ceiling(totalCards / (double)cols);

            var grid = new Grid();
            for (int c = 0; c < cols; c++)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                if (c < cols - 1) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            }
            for (int r = 0; r < rows; r++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                if (r < rows - 1) grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(12) });
            }

            int cardIdx = 0;
            foreach (var acc in agAccounts)
            {
                bool isRefreshing = acc.status == "refreshing" || _syncingAntigravity;
                var rl = acc.snapshot != null ? acc.snapshot.rateLimits : null;
                var gNorm = Scoring.NormalizeWindows(rl);
                RateLimitSnapshot partnerRl = null;
                if (acc.snapshot != null && acc.snapshot.rateLimitsByLimitId != null)
                    acc.snapshot.rateLimitsByLimitId.TryGetValue("partner", out partnerRl);
                var pNorm = Scoring.NormalizeWindows(partnerRl);
                var agInfo = acc.snapshot != null ? acc.snapshot.antigravityUsage : null;
                bool isLiveSource = agInfo != null && AntigravityBridge.IsLiveUpdateSource(agInfo.updateSource);

                bool customName = !string.IsNullOrWhiteSpace(acc.label) &&
                    !string.Equals(acc.label, "Antigravity", StringComparison.OrdinalIgnoreCase);
                string geminiTitle = (multiAccounts || customName) ? (acc.label + " · Gemini") : "Gemini Models";
                string partnerTitle = (multiAccounts || customName) ? (acc.label + " · Partner") : "Partner Models";
                string partnerDotColor = string.Equals(acc.color, "violet", StringComparison.OrdinalIgnoreCase) ? "cyan" : "violet";

                var c1 = MakeAntigravityCard(
                    acc, geminiTitle, Scoring.FormatPlanLabel(acc.planType, Providers.Antigravity),
                    acc.color, isLiveSource ? "Live" : null,
                    !hideEmails ? (acc.email ?? "Google Antigravity account") : null,
                    gNorm, true, isRefreshing, agCliFound, agDesktopFound, nowMs);
                Grid.SetColumn(c1, (cardIdx % cols) * 2);
                Grid.SetRow(c1, (cardIdx / cols) * 2);
                grid.Children.Add(c1);
                cardIdx++;

                var c2 = MakeAntigravityCard(
                    acc, partnerTitle, "Claude / GPT",
                    partnerDotColor, null, null,
                    pNorm, false, isRefreshing, agCliFound, agDesktopFound, nowMs);
                Grid.SetColumn(c2, (cardIdx % cols) * 2);
                Grid.SetRow(c2, (cardIdx / cols) * 2);
                grid.Children.Add(c2);
                cardIdx++;
            }

            _mainContent.Children.Add(grid);
        }

        private Border MakeAntigravityCard(
            AccountRecord acc,
            string title,
            string subTag,
            string dotColor,
            string badgeText,
            string emailSubtitle,
            NormalizedRateWindows norm,
            bool isPrimaryCard,
            bool isRefreshing,
            bool agCliFound,
            bool agDesktopFound,
            long nowMs)
        {
            var normalBg = isPrimaryCard ? _palette.BgActiveRow : _palette.BgSurface;
            var hoverBg = isPrimaryCard ? _palette.BgActiveRowHover : _palette.BgSurfaceHover;
            var normalBorder = isPrimaryCard ? _palette.AccentBorder : _palette.BorderSubtle;

            var card = new Border
            {
                Background = normalBg,
                BorderBrush = normalBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(15),
                Padding = new Thickness(16, 15, 16, 13),
                Cursor = Cursors.Hand
            };

            var body = new Grid();
            body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var hdrStack = new StackPanel();
            var topRow = new DockPanel();
            if (!string.IsNullOrEmpty(badgeText))
            {
                var b = UiControls.MakePill(badgeText, _palette.BgSubtleHover, _palette.TextPrimary);
                b.Margin = new Thickness(6, 0, 0, 0);
                DockPanel.SetDock(b, Dock.Right);
                topRow.Children.Add(b);
            }

            topRow.Children.Add(MakeCardTitleGroup(dotColor, title, subTag));
            hdrStack.Children.Add(topRow);

            if (!string.IsNullOrEmpty(emailSubtitle))
            {
                var emailTb = UiControls.MakeText(emailSubtitle, 12, _palette.TextMuted, null, false, true);
                emailTb.Margin = new Thickness(16, 2, 0, 12);
                emailTb.HorizontalAlignment = HorizontalAlignment.Left;
                hdrStack.Children.Add(emailTb);
            }
            else
            {
                topRow.Margin = new Thickness(0, 0, 0, 12);
            }
            Grid.SetRow(hdrStack, 0);
            body.Children.Add(hdrStack);

            var midStack = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
            if (isPrimaryCard && acc.status == "error" && norm.ShortWindow == null && norm.WeeklyWindow == null)
            {
                var eb = MakeCardErrorBanner("Sync failed", "Retry", ButtonVariant.Default, delegate { TriggerRefreshOne(acc.id); });
                eb.ToolTip = acc.errorMessage;
                midStack.Children.Add(eb);
            }
            else
            {
                midStack.Children.Add(MakeCardMeter(norm.ShortWindow, "5h", nowMs));
                var m2 = MakeCardMeter(norm.WeeklyWindow, "7d", nowMs);
                m2.Margin = new Thickness(0, 10, 0, 12);
                midStack.Children.Add(m2);
            }
            Grid.SetRow(midStack, 1);
            body.Children.Add(midStack);

            var foot = new DockPanel();
            var rightFoot = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (isPrimaryCard)
            {
                rightFoot.Children.Add(UiControls.MakeActiveBadge(_palette, 74));
            }
            else if (agDesktopFound || agCliFound)
            {
                var openBtn = UiControls.MakeButton("Open", _palette, ButtonVariant.Default, delegate
                {
                    try { AntigravityBridge.LaunchAntigravity(_state.settings.customAntigravityPath); }
                    catch (Exception ex) { ShowToast(ex.Message, true); }
                }, true, "Open Google Antigravity");
                openBtn.MinWidth = 74;
                rightFoot.Children.Add(openBtn);
            }
            else
            {
                var editBtn = UiControls.MakeButton("Edit", _palette, ButtonVariant.Default, delegate { OpenAntigravityEditor(acc); }, true);
                editBtn.MinWidth = 74;
                rightFoot.Children.Add(editBtn);
            }
            DockPanel.SetDock(rightFoot, Dock.Right);
            foot.Children.Add(rightFoot);

            var leftFoot = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var rf = UiControls.MakeContentButton(
                isRefreshing ? (object)UiControls.MakeText("…", 12, _palette.TextSecondary) : Icons.Refresh(_palette.TextSecondary, 13),
                _palette, ButtonVariant.Ghost, delegate
                {
                    if (agCliFound) TriggerRefreshOne(acc.id);
                    else OpenAntigravityEditor(acc);
                }, true, agCliFound ? "Refresh live" : "Update quota", 28);
            rf.IsEnabled = !isRefreshing;
            rf.Opacity = isRefreshing ? 1.0 : 0.55;
            leftFoot.Children.Add(rf);

            var detailsHint = UiControls.MakeText("Details", 11.5, _palette.TextMuted);
            detailsHint.Margin = new Thickness(4, 0, 0, 0);
            detailsHint.Opacity = 0.0;
            leftFoot.Children.Add(detailsHint);

            foot.Children.Add(leftFoot);
            Grid.SetRow(foot, 2);
            body.Children.Add(foot);
            card.Child = body;

            card.MouseEnter += delegate
            {
                card.Background = hoverBg;
                if (!isPrimaryCard) card.BorderBrush = _palette.BorderStrong;
                rf.Opacity = 1.0;
                detailsHint.Opacity = 0.85;
            };
            card.MouseLeave += delegate
            {
                card.Background = normalBg;
                card.BorderBrush = normalBorder;
                if (!isRefreshing) rf.Opacity = 0.55;
                detailsHint.Opacity = 0.0;
            };
            card.MouseLeftButtonUp += delegate (object s, MouseButtonEventArgs e)
            {
                var dep = e.OriginalSource as DependencyObject;
                while (dep != null && dep != card)
                {
                    if (dep is Button) return;
                    dep = VisualTreeHelper.GetParent(dep);
                }
                OpenDetailDialog(acc.id);
            };

            return card;
        }

        private Border MakeEmptyCardShell(ResponsiveLayout layout)
        {
            bool compact = layout != null && layout.CompactTabs;
            return new Border
            {
                Background = _palette.BgSurface,
                BorderBrush = _palette.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(15),
                Padding = compact ? new Thickness(20, 24, 20, 24) : new Thickness(32, 34, 32, 34),
                MaxWidth = 540,
                Margin = new Thickness(0, compact ? 14 : 28, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
        }

        private Border BuildSummaryStripShell(UIElement leftContent, UIElement rightContent, bool stacked)
        {
            var strip = new Border
            {
                Background = _palette.BgSurface,
                BorderBrush = _palette.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 8, 12, 8),
                MinHeight = 44,
                Margin = new Thickness(0, 0, 0, 12)
            };

            if (stacked)
            {
                var st = new StackPanel();
                st.Children.Add(leftContent);
                var rightWrap = new Border { Margin = new Thickness(0, 6, 0, 0), Child = rightContent };
                st.Children.Add(rightWrap);
                strip.Child = st;
            }
            else
            {
                var dp = new DockPanel();
                DockPanel.SetDock(rightContent, Dock.Right);
                dp.Children.Add(rightContent);
                dp.Children.Add(leftContent);
                strip.Child = dp;
            }
            return strip;
        }

        private FrameworkElement BuildStackedListRow(
            UIElement identity,
            UIElement actions,
            string col1Label,
            UIElement col1Content,
            string col2Label,
            UIElement col2Content,
            bool singleColMetrics)
        {
            var root = new StackPanel();

            if (singleColMetrics)
            {
                root.Children.Add(identity);
                var actWrap = new Border { Margin = new Thickness(19, 8, 0, 0), Child = actions };
                root.Children.Add(actWrap);
            }
            else
            {
                var top = new DockPanel { LastChildFill = true };
                DockPanel.SetDock(actions, Dock.Right);
                top.Children.Add(actions);
                top.Children.Add(identity);
                root.Children.Add(top);
            }

            if (singleColMetrics)
            {
                var m1 = new StackPanel { Margin = new Thickness(19, 10, 0, 0) };
                m1.Children.Add(MakeStackedMetricCaption(col1Label));
                m1.Children.Add(col1Content);
                root.Children.Add(m1);

                var m2 = new StackPanel { Margin = new Thickness(19, 10, 0, 0) };
                m2.Children.Add(MakeStackedMetricCaption(col2Label));
                m2.Children.Add(col2Content);
                root.Children.Add(m2);
            }
            else
            {
                var metrics = new Grid { Margin = new Thickness(19, 10, 0, 0) };
                metrics.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                metrics.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
                metrics.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var m1 = new StackPanel();
                m1.Children.Add(MakeStackedMetricCaption(col1Label));
                m1.Children.Add(col1Content);
                Grid.SetColumn(m1, 0);
                metrics.Children.Add(m1);

                var m2 = new StackPanel();
                m2.Children.Add(MakeStackedMetricCaption(col2Label));
                m2.Children.Add(col2Content);
                Grid.SetColumn(m2, 2);
                metrics.Children.Add(m2);

                root.Children.Add(metrics);
            }

            return root;
        }

        private TextBlock MakeStackedMetricCaption(string label)
        {
            var tb = UiControls.MakeText(label, 10.5, _palette.TextMuted, FontWeights.Medium);
            tb.Margin = new Thickness(0, 0, 0, 4);
            return tb;
        }

        private void AddReorderHint()
        {
            var hint = UiControls.MakeText("Use ↑ / ↓ arrows to reorder · Click any account for details", 12, _palette.TextMuted);
            hint.HorizontalAlignment = HorizontalAlignment.Center;
            hint.TextAlignment = TextAlignment.Center;
            hint.TextWrapping = TextWrapping.Wrap;
            hint.Margin = new Thickness(0, 10, 0, 0);
            _mainContent.Children.Add(hint);
        }

        private void AddAlertBanner(string message, bool showConfigure)
        {
            var b = new Border
            {
                Background = _palette.DangerSoft,
                BorderBrush = _palette.Danger,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 10, 14, 10),
                Margin = new Thickness(0, 0, 0, 12)
            };
            var dp = new DockPanel();
            if (showConfigure)
            {
                var cfg = UiControls.MakeButton("Install / Setup", _palette, ButtonVariant.Default, delegate { OpenSettingsDialog("tools"); }, true);
                cfg.Margin = new Thickness(10, 0, 0, 0);
                DockPanel.SetDock(cfg, Dock.Right);
                dp.Children.Add(cfg);
            }
            var tb = UiControls.MakeText(message, 12.5, _palette.Danger);
            tb.TextWrapping = TextWrapping.Wrap;
            dp.Children.Add(tb);
            b.Child = dp;
            _mainContent.Children.Add(b);
        }

        private void RenderBestStrip(
            List<AccountRecord> providerAccounts,
            BestAccountPick best,
            string activeId,
            string provider,
            long nowMs,
            long nowSec,
            ResponsiveLayout layout)
        {
            int readyCount = Scoring.CountReadyAccounts(providerAccounts, nowSec);
            long totalBanked = provider == Providers.Codex ? Scoring.CountTotalBankedResets(providerAccounts) : 0;

            var rightGroup = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            var readyPill = UiControls.MakePill(
                string.Format("{0}/{1} ready", readyCount, providerAccounts.Count),
                _palette.BgSubtle,
                readyCount > 0 ? _palette.TextSecondary : _palette.Warn);
            readyPill.Margin = new Thickness(0, 2, 0, 2);
            rightGroup.Children.Add(readyPill);

            if (totalBanked > 0)
            {
                var bankedPill = UiControls.MakeIconPill(
                    Icons.Zap(_palette.Banked, 11),
                    totalBanked + " banked",
                    _palette.BankedBg,
                    _palette.Banked,
                    _palette.BankedBorder);
                bankedPill.Margin = new Thickness(6, 2, 0, 2);
                bankedPill.ToolTip = "Earned Codex rate-limit reset credits available across your accounts";
                rightGroup.Children.Add(bankedPill);
            }

            rightGroup.Children.Add(new Border
            {
                Width = 1,
                Height = 16,
                Background = _palette.BorderSubtle,
                Margin = new Thickness(10, 2, 10, 2),
                VerticalAlignment = VerticalAlignment.Center
            });

            bool isRefreshingTab = providerAccounts.Any(a => a.status == "refreshing");
            if (provider == Providers.Claude || best == null)
            {
                var refStripBtn = UiControls.MakeContentButton(
                    UiControls.MakeIconLabel(
                        Icons.Refresh(_palette.Accent, 11),
                        isRefreshingTab ? "Refreshing…" : "Refresh",
                        _palette.Accent, 12, FontWeights.SemiBold),
                    _palette, ButtonVariant.SoftAccent,
                    delegate { TriggerRefreshActiveTab(); }, true,
                    "Refresh all accounts in this tab");
                refStripBtn.MinWidth = 84;
                refStripBtn.IsEnabled = !isRefreshingTab;
                refStripBtn.Margin = new Thickness(0, 2, 0, 2);
                rightGroup.Children.Add(refStripBtn);
            }
            else
            {
                bool alreadyActive = best.Account.id == activeId;
                if (alreadyActive)
                {
                    var badge = UiControls.MakeActiveBadge(_palette, 84);
                    badge.Margin = new Thickness(0, 2, 0, 2);
                    rightGroup.Children.Add(badge);
                }
                else
                {
                    var swBtn = UiControls.MakeContentButton(
                        UiControls.MakeIconLabel(
                            Icons.SwitchArrows(_palette.Accent, 11),
                            _switchingId == best.Account.id ? "Switching…" : "Switch",
                            _palette.Accent, 12, FontWeights.SemiBold),
                        _palette, ButtonVariant.SoftAccent,
                        delegate { HandleSetActive(best.Account.id); }, true,
                        provider == Providers.Grok ? "Switch ~/.grok to " + best.Account.label : "Switch ~/.codex to " + best.Account.label);
                    swBtn.MinWidth = 84;
                    swBtn.IsEnabled = _switchingId == null;
                    swBtn.Margin = new Thickness(0, 2, 0, 2);
                    rightGroup.Children.Add(swBtn);
                }
            }

            var left = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (best == null)
            {
                AccountRecord soonestAcc = null;
                long? soonestTs = null;
                foreach (var acc in providerAccounts)
                {
                    long? ts = Scoring.GetNextResetTimestamp(acc, nowSec);
                    if (ts.HasValue && (!soonestTs.HasValue || ts.Value < soonestTs.Value))
                    {
                        soonestTs = ts;
                        soonestAcc = acc;
                    }
                }
                var cd = Scoring.FormatResetCountdown(soonestTs, nowMs);
                bool isDue = soonestAcc != null && cd != null && cd.IsPast;
                left.Children.Add(new Border { Margin = new Thickness(0, 2, 6, 2), VerticalAlignment = VerticalAlignment.Center, Child = Icons.Clock(isDue ? _palette.Info : _palette.Warn, 13) });

                var eye = UiControls.MakeText(soonestAcc != null && cd != null ? (isDue ? "Reset due" : "Next reset") : "Status", 12, _palette.TextMuted, FontWeights.Medium);
                eye.Margin = new Thickness(0, 2, 10, 2);
                left.Children.Add(eye);

                if (soonestAcc != null && cd != null)
                {
                    var dot = UiControls.MakeDot(_palette.SwatchBrush(soonestAcc.color), 8);
                    dot.Margin = new Thickness(0, 2, 7, 2);
                    left.Children.Add(dot);

                    var name = UiControls.MakeText(soonestAcc.label, 13, _palette.TextPrimary, FontWeights.SemiBold);
                    name.Margin = new Thickness(0, 2, 10, 2);
                    left.Children.Add(name);

                    var cdTb = UiControls.MakeText(
                        isDue ? ("passed " + cd.ExactLocal + " · click Refresh") : ("in " + cd.Label + " · " + cd.ExactLocal),
                        12.5, isDue ? _palette.Info : _palette.TextSecondary);
                    cdTb.Margin = new Thickness(0, 2, 0, 2);
                    if (soonestTs.HasValue)
                    {
                        long capturedTs = soonestTs.Value;
                        _countdownUpdaters.Add(delegate (long tickMs)
                        {
                            var nextCd = Scoring.FormatResetCountdown(capturedTs, tickMs);
                            if (nextCd != null)
                            {
                                eye.Text = nextCd.IsPast ? "Reset due" : "Next reset";
                                cdTb.Text = nextCd.IsPast ? ("passed " + nextCd.ExactLocal + " · click Refresh") : ("in " + nextCd.Label + " · " + nextCd.ExactLocal);
                                cdTb.Foreground = nextCd.IsPast ? _palette.Info : _palette.TextSecondary;
                            }
                        });
                    }
                    left.Children.Add(cdTb);
                }
                else
                {
                    var refMsg = UiControls.MakeText("Refresh to check live quota", 13, _palette.TextPrimary, FontWeights.SemiBold);
                    refMsg.Margin = new Thickness(0, 2, 0, 2);
                    left.Children.Add(refMsg);
                }
            }
            else
            {
                left.Children.Add(new Border { Margin = new Thickness(0, 2, 6, 2), VerticalAlignment = VerticalAlignment.Center, Child = Icons.Sparkles(_palette.Accent, 13) });

                var eye = UiControls.MakeText("Best right now", 12, _palette.TextMuted, FontWeights.Medium);
                eye.Margin = new Thickness(0, 2, 10, 2);
                left.Children.Add(eye);

                var dot = UiControls.MakeDot(_palette.SwatchBrush(best.Account.color), 8);
                dot.Margin = new Thickness(0, 2, 7, 2);
                left.Children.Add(dot);

                var name = UiControls.MakeText(best.Account.label, 13, _palette.TextPrimary, FontWeights.SemiBold);
                name.Margin = new Thickness(0, 2, 10, 2);
                left.Children.Add(name);

                bool showUsed = _state != null && _state.settings != null && _state.settings.percentDisplay == "used";
                string bestReason = Scoring.FormatScoreReason(best.Account, best.Score, showUsed);
                var reasonTb = UiControls.MakeText(bestReason, 12.5, _palette.TextSecondary);
                reasonTb.Margin = new Thickness(0, 2, 0, 2);
                left.Children.Add(reasonTb);
            }

            _mainContent.Children.Add(BuildSummaryStripShell(left, rightGroup, layout.StripStacked));
        }

        private void RenderCompactList(List<AccountRecord> accounts, string activeId, string bestId, string provider, long nowMs, ResponsiveLayout layout)
        {
            bool isClaude = provider == Providers.Claude;
            var panel = new Border
            {
                Background = _palette.BgSurface,
                BorderBrush = _palette.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(15),
                ClipToBounds = true
            };

            var stack = new StackPanel();
            string pctWord = _state.settings.percentDisplay == "used" ? "used" : "left";
            bool canReorder = _state.settings.sortMode == "custom";
            bool hideEmails = HideEmails;

            if (!layout.ListStacked)
            {
                var hdrBorder = new Border
                {
                    BorderBrush = _palette.BorderSubtle,
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    Padding = new Thickness(16, 10, 16, 10)
                };
                var hdrGrid = MakeListRowGrid();
                AddToGrid(hdrGrid, 0, UiControls.MakeText("Account", 11, _palette.TextMuted, FontWeights.SemiBold));
                AddToGrid(hdrGrid, 1, UiControls.MakeText("5-Hour (" + pctWord + ")", 11, _palette.TextMuted, FontWeights.SemiBold));
                AddToGrid(hdrGrid, 2, UiControls.MakeText("Weekly (" + pctWord + ")", 11, _palette.TextMuted, FontWeights.SemiBold));
                var stHdr = UiControls.MakeText("Status", 11, _palette.TextMuted, FontWeights.SemiBold);
                stHdr.HorizontalAlignment = HorizontalAlignment.Right;
                stHdr.Margin = new Thickness(0, 0, 22, 0);
                AddToGrid(hdrGrid, 3, stHdr);
                hdrBorder.Child = hdrGrid;
                stack.Children.Add(hdrBorder);
            }

            for (int i = 0; i < accounts.Count; i++)
            {
                var acc = accounts[i];
                int idx = i;
                bool isActive = !isClaude && acc.id == activeId;
                bool isBest = acc.id == bestId;
                bool isRefreshing = acc.status == "refreshing";
                var rl = acc.snapshot != null ? acc.snapshot.rateLimits : null;
                var norm = Scoring.NormalizeWindows(rl);
                long bankedCount = isClaude ? 0 : Scoring.GetBankedResetCount(acc);

                bool highlightRow = isActive || (isClaude && i == 0);
                var rowBg = highlightRow ? _palette.BgActiveRow : _palette.BgSurface;
                var rowHover = highlightRow ? _palette.BgActiveRowHover : _palette.BgSurfaceHover;

                var rowOuter = new Grid { Background = rowBg, Cursor = Cursors.Hand };
                if (highlightRow)
                {
                    rowOuter.Children.Add(new Border
                    {
                        Width = 3,
                        Background = _palette.Accent,
                        CornerRadius = new CornerRadius(0, 2, 2, 0),
                        HorizontalAlignment = HorizontalAlignment.Left,
                        Margin = new Thickness(0, 8, 0, 8)
                    });
                }

                var rowBorder = new Border
                {
                    BorderBrush = _palette.BorderSubtle,
                    BorderThickness = new Thickness(0, 0, 0, i < accounts.Count - 1 ? 1 : 0),
                    Padding = new Thickness(16, hideEmails ? 13 : 11, 14, hideEmails ? 13 : 11)
                };

                var pills = new List<UIElement>();
                if (isBest && (!isClaude || accounts.Count > 1))
                {
                    var bp = UiControls.MakePill("Best", _palette.BgSubtleHover, _palette.TextPrimary);
                    bp.Margin = new Thickness(0, 2, 5, 2);
                    pills.Add(bp);
                }
                if (isClaude)
                {
                    var livePill = UiControls.MakePill("Live", _palette.BgSubtleHover, _palette.TextPrimary);
                    livePill.Margin = new Thickness(0, 2, 5, 2);
                    livePill.ToolTip = "Live synced via Claude Code · Updated " + Scoring.FormatTimeAgo(acc.lastSyncedAt, nowMs);
                    pills.Add(livePill);
                }
                if (bankedCount > 0)
                {
                    var bkp = UiControls.MakeIconPill(
                        Icons.Zap(_palette.Banked, 10),
                        bankedCount + " banked",
                        _palette.BankedBg,
                        _palette.Banked,
                        _palette.BankedBorder,
                        10.5);
                    bkp.Margin = new Thickness(0, 2, 5, 2);
                    bkp.ToolTip = "Click account to view or use banked rate-limit reset";
                    pills.Add(bkp);
                }
                var idCell = MakeListIdentityCell(
                    acc.color,
                    acc.label,
                    Scoring.FormatPlanLabel(acc.planType, provider),
                    pills,
                    !hideEmails ? (acc.email ?? (isClaude ? "Signed-in Claude account" : "Signed-in ChatGPT account")) : null);

                UIElement col1El, col2El;
                if (acc.status == "auth_expired")
                {
                    var exPill = UiControls.MakePill("Expired", _palette.DangerSoft, _palette.Danger);
                    exPill.HorizontalAlignment = HorizontalAlignment.Left;
                    col1El = exPill;
                    col2El = UiControls.MakeText("-", 12, _palette.TextMuted);
                }
                else if (acc.status == "error")
                {
                    var ep = UiControls.MakePill("Refresh error", _palette.DangerSoft, _palette.Danger);
                    ep.HorizontalAlignment = HorizontalAlignment.Left;
                    ep.ToolTip = acc.errorMessage;
                    col1El = ep;
                    col2El = UiControls.MakeText("-", 12, _palette.TextMuted);
                }
                else
                {
                    col1El = MakeInlineMeter(norm.ShortWindow, nowMs, layout.ListStacked ? 0 : 22);
                    col2El = MakeInlineMeter(norm.WeeklyWindow, nowMs, layout.ListStacked ? 0 : 22);
                }

                var acts = new WrapPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = layout.ListStacked ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center
                };
                if (canReorder)
                {
                    var upBtn = UiControls.MakeContentButton(Icons.ArrowUp(_palette.TextSecondary, 12), _palette, ButtonVariant.Ghost, delegate { HandleMoveAccount(acc.id, -1); }, true, "Move up", 26);
                    upBtn.IsEnabled = idx > 0;
                    upBtn.Margin = new Thickness(0, 2, 2, 2);
                    acts.Children.Add(upBtn);

                    var dnBtn = UiControls.MakeContentButton(Icons.ArrowDown(_palette.TextSecondary, 12), _palette, ButtonVariant.Ghost, delegate { HandleMoveAccount(acc.id, 1); }, true, "Move down", 26);
                    dnBtn.IsEnabled = idx < accounts.Count - 1;
                    dnBtn.Margin = new Thickness(0, 2, 4, 2);
                    acts.Children.Add(dnBtn);
                }

                var refOne = UiControls.MakeContentButton(
                    isRefreshing ? (object)UiControls.MakeText("…", 12, _palette.TextSecondary) : Icons.Refresh(_palette.TextSecondary, 13),
                    _palette, ButtonVariant.Ghost, delegate { TriggerRefreshOne(acc.id); }, true, "Refresh account", 28);
                refOne.IsEnabled = !isRefreshing;
                refOne.Opacity = isRefreshing ? 1.0 : 0.45;
                refOne.Margin = new Thickness(0, 2, 6, 2);
                acts.Children.Add(refOne);

                if (isClaude)
                {
                    if (highlightRow)
                    {
                        var liveBadge = UiControls.MakeActiveBadge(_palette, 74);
                        liveBadge.ToolTip = "Synced " + Scoring.FormatTimeAgo(acc.lastSyncedAt, nowMs) + " via Claude Code";
                        liveBadge.Margin = new Thickness(0, 2, 0, 2);
                        acts.Children.Add(liveBadge);
                    }
                    else
                    {
                        var detBtn = UiControls.MakeButton("Details", _palette, ButtonVariant.Default, delegate { OpenDetailDialog(acc.id); }, true, "Inspect Claude quota breakdown & settings");
                        detBtn.MinWidth = 74;
                        detBtn.Margin = new Thickness(0, 2, 0, 2);
                        acts.Children.Add(detBtn);
                    }
                }
                else if (acc.status == "auth_expired")
                {
                    var reBtn = UiControls.MakeButton("Re-auth", _palette, ButtonVariant.Danger, delegate { OpenAddDialog(acc); }, true);
                    reBtn.MinWidth = 74;
                    reBtn.Margin = new Thickness(0, 2, 0, 2);
                    acts.Children.Add(reBtn);
                }
                else if (isActive)
                {
                    var actPill = UiControls.MakeActiveBadge(_palette, 74);
                    actPill.ToolTip = "Currently active in ~/.codex/auth.json";
                    actPill.Margin = new Thickness(0, 2, 0, 2);
                    acts.Children.Add(actPill);
                }
                else
                {
                    var swBtn = UiControls.MakeButton(
                        _switchingId == acc.id ? "…" : "Switch",
                        _palette, ButtonVariant.Default, delegate { HandleSetActive(acc.id); }, true,
                        "Set active in ~/.codex/auth.json");
                    swBtn.MinWidth = 74;
                    swBtn.IsEnabled = _switchingId == null;
                    swBtn.Margin = new Thickness(0, 2, 0, 2);
                    acts.Children.Add(swBtn);
                }

                var chevron = new Border
                {
                    Margin = new Thickness(8, 2, 0, 2),
                    Opacity = 0.28,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = Icons.ChevronRight(_palette.TextSecondary, 13)
                };
                acts.Children.Add(chevron);

                if (layout.ListStacked)
                {
                    rowBorder.Child = BuildStackedListRow(idCell, acts, "5-Hour (" + pctWord + ")", col1El, "Weekly (" + pctWord + ")", col2El, layout.CompactTabs);
                }
                else
                {
                    var g = MakeListRowGrid();
                    AddToGrid(g, 0, idCell);
                    AddToGrid(g, 1, col1El);
                    AddToGrid(g, 2, col2El);
                    AddToGrid(g, 3, acts);
                    rowBorder.Child = g;
                }
                rowOuter.Children.Add(rowBorder);

                rowOuter.MouseEnter += delegate
                {
                    rowOuter.Background = rowHover;
                    refOne.Opacity = 1.0;
                    chevron.Opacity = 0.85;
                };
                rowOuter.MouseLeave += delegate
                {
                    rowOuter.Background = rowBg;
                    if (!isRefreshing) refOne.Opacity = 0.45;
                    chevron.Opacity = 0.28;
                };
                rowOuter.MouseLeftButtonUp += delegate (object s, MouseButtonEventArgs e)
                {
                    var dep = e.OriginalSource as DependencyObject;
                    while (dep != null && dep != rowOuter)
                    {
                        if (dep is Button) return;
                        dep = VisualTreeHelper.GetParent(dep);
                    }
                    OpenDetailDialog(acc.id);
                };

                stack.Children.Add(rowOuter);
            }

            panel.Child = stack;
            _mainContent.Children.Add(panel);
        }

        private Grid MakeListRowGrid()
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.20, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.30, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.30, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.40, GridUnitType.Star) });
            return g;
        }

        private static void AddToGrid(Grid grid, int col, UIElement el)
        {
            Grid.SetColumn(el, col);
            grid.Children.Add(el);
        }

        private Grid MakeListIdentityCell(
            string dotColor,
            string label,
            string subTag,
            List<UIElement> pills,
            string emailSubtitle)
        {
            var col0 = new Grid
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            };
            col0.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            col0.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var dot = UiControls.MakeDot(_palette.SwatchBrush(dotColor), 8);
            dot.Margin = new Thickness(0, 0, 11, 0);
            Grid.SetColumn(dot, 0);
            col0.Children.Add(dot);

            var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };

            var nameWrap = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            var nameTb = UiControls.MakeText(label, 13.5, _palette.TextPrimary, FontWeights.SemiBold, false, true);
            if (!string.IsNullOrEmpty(label) && label.Length > 16) nameTb.ToolTip = label;
            nameTb.Margin = new Thickness(0, 1, 7, 1);
            nameWrap.Children.Add(nameTb);

            if (!string.IsNullOrEmpty(subTag))
            {
                var tagTb = UiControls.MakeText(subTag, 11, _palette.TextMuted, FontWeights.Medium);
                tagTb.Margin = new Thickness(0, 2, 6, 1);
                nameWrap.Children.Add(tagTb);
            }
            if (pills != null)
            {
                foreach (var p in pills) nameWrap.Children.Add(p);
            }
            textStack.Children.Add(nameWrap);

            if (!string.IsNullOrEmpty(emailSubtitle))
            {
                var emailTb = UiControls.MakeText(emailSubtitle, 12, _palette.TextMuted, null, false, true);
                emailTb.Margin = new Thickness(0, 2, 0, 0);
                emailTb.HorizontalAlignment = HorizontalAlignment.Left;
                textStack.Children.Add(emailTb);
            }

            Grid.SetColumn(textStack, 1);
            col0.Children.Add(textStack);
            return col0;
        }

        private Grid MakeCardTitleGroup(string dotColor, string label, string subTag)
        {
            var g = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center
            };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var dot = UiControls.MakeDot(_palette.SwatchBrush(dotColor), 8);
            dot.Margin = new Thickness(0, 0, 8, 0);
            Grid.SetColumn(dot, 0);
            g.Children.Add(dot);

            var nameTb = UiControls.MakeText(label, 14, _palette.TextPrimary, FontWeights.SemiBold, false, true);
            if (!string.IsNullOrEmpty(label) && label.Length > 14) nameTb.ToolTip = label;
            Grid.SetColumn(nameTb, 1);
            g.Children.Add(nameTb);

            if (!string.IsNullOrEmpty(subTag))
            {
                var planTb = UiControls.MakeText(subTag, 11, _palette.TextMuted, FontWeights.Medium);
                planTb.Margin = new Thickness(7, 1, 0, 0);
                Grid.SetColumn(planTb, 2);
                g.Children.Add(planTb);
            }

            return g;
        }

        private FrameworkElement MakeInlineMeter(RateLimitWindow win, long nowMs, double rightMargin = 22)
        {
            if (win == null)
            {
                return UiControls.MakeText("-", 12, _palette.TextMuted);
            }

            int? rem = Scoring.GetRemainingPercent(win);
            int? used = Scoring.GetUsedPercent(win);
            var tier = Scoring.GetHealthTier(rem);
            int? displayed = _state.settings.percentDisplay == "used" ? used : rem;
            var status = Scoring.FormatWindowStatus(win, nowMs);

            var wrap = new StackPanel
            {
                Margin = new Thickness(0, 0, rightMargin, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var resetBrush = (status != null && status.IsFreshReady)
                ? _palette.Accent
                : ((status != null && status.IsPast) ? _palette.Info : _palette.TextMuted);
            var resetWeight = (status != null && (status.IsFreshReady || status.IsPast)) ? FontWeights.Medium : FontWeights.Normal;
            var resetTb = UiControls.MakeText(status != null ? status.Label : "-", 11.5, resetBrush, resetWeight);
            if (status != null)
                resetTb.ToolTip = (status.IsFreshReady || status.IsPast) ? status.ExactLocal : ("Resets " + status.ExactLocal);

            if (win.resetsAt.HasValue && win.usedPercent > 0)
            {
                var capturedWin = win;
                _countdownUpdaters.Add(delegate (long tickMs)
                {
                    var nextSt = Scoring.FormatWindowStatus(capturedWin, tickMs);
                    resetTb.Text = nextSt != null ? nextSt.Label : "-";
                    if (nextSt != null)
                    {
                        resetTb.Foreground = nextSt.IsFreshReady
                            ? _palette.Accent
                            : (nextSt.IsPast ? _palette.Info : _palette.TextMuted);
                        resetTb.FontWeight = (nextSt.IsFreshReady || nextSt.IsPast) ? FontWeights.Medium : FontWeights.Normal;
                        resetTb.ToolTip = (nextSt.IsFreshReady || nextSt.IsPast) ? nextSt.ExactLocal : ("Resets " + nextSt.ExactLocal);
                    }
                });
            }
            DockPanel.SetDock(resetTb, Dock.Right);
            top.Children.Add(resetTb);

            top.Children.Add(UiControls.MakeText(
                displayed.HasValue ? (displayed.Value + "%") : "-",
                12.5, _palette.HealthTextBrush(tier), FontWeights.SemiBold));
            wrap.Children.Add(top);
            wrap.Children.Add(UiControls.MakeProgressBar(displayed, tier, _palette, 5));
            return wrap;
        }

        private Border MakeCardErrorBanner(string text, string btnLabel, ButtonVariant variant, RoutedEventHandler onClick)
        {
            var eb = new Border { Background = _palette.DangerSoft, CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 0, 0, 12) };
            var edp = new DockPanel();
            var rb = UiControls.MakeButton(btnLabel, _palette, variant, onClick, true);
            DockPanel.SetDock(rb, Dock.Right);
            edp.Children.Add(rb);
            edp.Children.Add(UiControls.MakeText(text, 12, _palette.Danger));
            eb.Child = edp;
            return eb;
        }

        private void RenderCompactCards(List<AccountRecord> accounts, string activeId, string bestId, string provider, long nowMs, ResponsiveLayout layout)
        {
            bool isClaude = provider == Providers.Claude;
            bool canReorder = _state.settings.sortMode == "custom";
            bool hideEmails = HideEmails;
            int cols = layout.CardCols;
            int rows = (int)Math.Ceiling(accounts.Count / (double)cols);

            var grid = new Grid();
            for (int c = 0; c < cols; c++)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                if (c < cols - 1) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            }
            for (int r = 0; r < rows; r++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                if (r < rows - 1) grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(12) });
            }

            for (int i = 0; i < accounts.Count; i++)
            {
                var acc = accounts[i];
                int idx = i;
                bool isActive = !isClaude && acc.id == activeId;
                bool isBest = acc.id == bestId;
                bool isRefreshing = acc.status == "refreshing";
                var rl = acc.snapshot != null ? acc.snapshot.rateLimits : null;
                var norm = Scoring.NormalizeWindows(rl);
                long bankedCount = isClaude ? 0 : Scoring.GetBankedResetCount(acc);

                bool highlightCard = isActive || (isClaude && i == 0);
                var normalBg = highlightCard ? _palette.BgActiveRow : _palette.BgSurface;
                var hoverBg = highlightCard ? _palette.BgActiveRowHover : _palette.BgSurfaceHover;
                var normalBorder = highlightCard ? _palette.AccentBorder : _palette.BorderSubtle;

                var card = new Border
                {
                    Background = normalBg,
                    BorderBrush = normalBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(15),
                    Padding = new Thickness(16, 15, 16, 13),
                    Cursor = Cursors.Hand
                };

                var body = new Grid();
                body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                var hdrStack = new StackPanel();
                var topRow = new DockPanel();
                var rightBadges = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
                if (bankedCount > 0)
                {
                    var bkp = UiControls.MakeIconPill(Icons.Zap(_palette.Banked, 10), bankedCount + " banked", _palette.BankedBg, _palette.Banked, _palette.BankedBorder, 10.5);
                    bkp.Margin = new Thickness(0, 1, isBest ? 5 : 0, 1);
                    rightBadges.Children.Add(bkp);
                }
                if (isBest && (!isClaude || accounts.Count > 1))
                {
                    var bp = UiControls.MakePill("Best", _palette.BgSubtleHover, _palette.TextPrimary);
                    bp.Margin = new Thickness(0, 1, isClaude ? 5 : 0, 1);
                    rightBadges.Children.Add(bp);
                }
                if (isClaude)
                {
                    var lp = UiControls.MakePill("Live", _palette.BgSubtleHover, _palette.TextPrimary);
                    lp.Margin = new Thickness(0, 1, 0, 1);
                    rightBadges.Children.Add(lp);
                }
                if (rightBadges.Children.Count > 0)
                {
                    DockPanel.SetDock(rightBadges, Dock.Right);
                    topRow.Children.Add(rightBadges);
                }

                topRow.Children.Add(MakeCardTitleGroup(acc.color, acc.label, Scoring.FormatPlanLabel(acc.planType, provider)));
                hdrStack.Children.Add(topRow);

                if (!hideEmails)
                {
                    var emailTb = UiControls.MakeText(acc.email ?? (isClaude ? "Signed-in Claude account" : "Signed-in ChatGPT account"), 12, _palette.TextMuted, null, false, true);
                    emailTb.Margin = new Thickness(16, 2, 0, 12);
                    emailTb.HorizontalAlignment = HorizontalAlignment.Left;
                    hdrStack.Children.Add(emailTb);
                }
                else
                {
                    topRow.Margin = new Thickness(0, 0, 0, 12);
                }
                Grid.SetRow(hdrStack, 0);
                body.Children.Add(hdrStack);

                var midStack = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
                if (acc.status == "auth_expired")
                {
                    midStack.Children.Add(MakeCardErrorBanner("Session expired", "Re-auth", ButtonVariant.Danger, delegate { OpenAddDialog(acc); }));
                }
                else if (acc.status == "error")
                {
                    var eb = MakeCardErrorBanner("Refresh failed", "Retry", ButtonVariant.Default, delegate { TriggerRefreshOne(acc.id); });
                    eb.ToolTip = acc.errorMessage;
                    midStack.Children.Add(eb);
                }
                else
                {
                    midStack.Children.Add(MakeCardMeter(norm.ShortWindow, "5h", nowMs));
                    var m2 = MakeCardMeter(norm.WeeklyWindow, "7d", nowMs);
                    m2.Margin = new Thickness(0, 10, 0, 12);
                    midStack.Children.Add(m2);
                }
                Grid.SetRow(midStack, 1);
                body.Children.Add(midStack);

                var foot = new DockPanel { LastChildFill = true };
                var rightFoot = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
                if (isClaude)
                {
                    if (highlightCard)
                    {
                        var liveBadge = UiControls.MakeActiveBadge(_palette, 74);
                        liveBadge.ToolTip = "Synced " + Scoring.FormatTimeAgo(acc.lastSyncedAt, nowMs) + " via Claude Code";
                        liveBadge.Margin = new Thickness(0, 2, 0, 2);
                        rightFoot.Children.Add(liveBadge);
                    }
                    else
                    {
                        var detBtn = UiControls.MakeButton("Details", _palette, ButtonVariant.Default, delegate { OpenDetailDialog(acc.id); }, true, "Inspect Claude quota breakdown & settings");
                        detBtn.MinWidth = 74;
                        detBtn.Margin = new Thickness(0, 2, 0, 2);
                        rightFoot.Children.Add(detBtn);
                    }
                }
                else if (isActive)
                {
                    var pill = UiControls.MakeActiveBadge(_palette, 74);
                    pill.ToolTip = "Currently active in ~/.codex/auth.json";
                    pill.Margin = new Thickness(0, 2, 0, 2);
                    rightFoot.Children.Add(pill);
                }
                else
                {
                    var sw = UiControls.MakeButton(
                        _switchingId == acc.id ? "…" : "Switch",
                        _palette, ButtonVariant.Default, delegate { HandleSetActive(acc.id); }, true);
                    sw.MinWidth = 74;
                    sw.IsEnabled = _switchingId == null && acc.status != "auth_expired";
                    sw.Margin = new Thickness(0, 2, 0, 2);
                    rightFoot.Children.Add(sw);
                }
                DockPanel.SetDock(rightFoot, Dock.Right);
                foot.Children.Add(rightFoot);

                var leftFoot = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var rf = UiControls.MakeContentButton(
                    isRefreshing ? (object)UiControls.MakeText("…", 12, _palette.TextSecondary) : Icons.Refresh(_palette.TextSecondary, 13),
                    _palette, ButtonVariant.Ghost, delegate { TriggerRefreshOne(acc.id); }, true, "Refresh", 28);
                rf.IsEnabled = !isRefreshing;
                rf.Opacity = isRefreshing ? 1.0 : 0.55;
                rf.Margin = new Thickness(0, 2, 0, 2);
                leftFoot.Children.Add(rf);

                if (canReorder)
                {
                    var up = UiControls.MakeContentButton(Icons.ArrowUp(_palette.TextSecondary, 12), _palette, ButtonVariant.Ghost, delegate { HandleMoveAccount(acc.id, -1); }, true, "Move up", 26);
                    up.IsEnabled = idx > 0;
                    up.Margin = new Thickness(0, 2, 0, 2);
                    leftFoot.Children.Add(up);
                    var dn = UiControls.MakeContentButton(Icons.ArrowDown(_palette.TextSecondary, 12), _palette, ButtonVariant.Ghost, delegate { HandleMoveAccount(acc.id, 1); }, true, "Move down", 26);
                    dn.IsEnabled = idx < accounts.Count - 1;
                    dn.Margin = new Thickness(0, 2, 0, 2);
                    leftFoot.Children.Add(dn);
                }

                var detailsHint = UiControls.MakeText("Details", 11.5, _palette.TextMuted);
                detailsHint.Margin = new Thickness(4, 2, 0, 2);
                detailsHint.Opacity = 0.0;
                leftFoot.Children.Add(detailsHint);

                foot.Children.Add(leftFoot);
                Grid.SetRow(foot, 2);
                body.Children.Add(foot);
                card.Child = body;

                card.MouseEnter += delegate
                {
                    card.Background = hoverBg;
                    if (!highlightCard) card.BorderBrush = _palette.BorderStrong;
                    rf.Opacity = 1.0;
                    detailsHint.Opacity = 0.85;
                };
                card.MouseLeave += delegate
                {
                    card.Background = normalBg;
                    card.BorderBrush = normalBorder;
                    if (!isRefreshing) rf.Opacity = 0.55;
                    detailsHint.Opacity = 0.0;
                };
                card.MouseLeftButtonUp += delegate (object s, MouseButtonEventArgs e)
                {
                    var dep = e.OriginalSource as DependencyObject;
                    while (dep != null && dep != card)
                    {
                        if (dep is Button) return;
                        dep = VisualTreeHelper.GetParent(dep);
                    }
                    OpenDetailDialog(acc.id);
                };

                Grid.SetColumn(card, (i % cols) * 2);
                Grid.SetRow(card, (i / cols) * 2);
                grid.Children.Add(card);
            }

            _mainContent.Children.Add(grid);
        }

        private StackPanel MakeCardMeter(RateLimitWindow win, string fallbackTag, long nowMs)
        {
            var s = new StackPanel();
            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };

            if (win == null)
            {
                var dash = UiControls.MakeText("-", 11.5, _palette.TextMuted);
                DockPanel.SetDock(dash, Dock.Right);
                top.Children.Add(dash);
                var leftEmpty = new StackPanel { Orientation = Orientation.Horizontal };
                var tagEmpty = UiControls.MakeText(fallbackTag, 11.5, _palette.TextMuted, FontWeights.Medium);
                tagEmpty.MinWidth = 24;
                leftEmpty.Children.Add(tagEmpty);
                leftEmpty.Children.Add(UiControls.MakeText("-", 12.5, _palette.TextMuted));
                top.Children.Add(leftEmpty);
                s.Children.Add(top);
                s.Children.Add(UiControls.MakeProgressBar(0, HealthTier.Unknown, _palette, 5));
                return s;
            }

            int? rem = Scoring.GetRemainingPercent(win);
            int? used = Scoring.GetUsedPercent(win);
            var tier = Scoring.GetHealthTier(rem);
            int? displayed = _state.settings.percentDisplay == "used" ? used : rem;
            var status = Scoring.FormatWindowStatus(win, nowMs);
            string tag = Scoring.GetShortWindowLabel(win, fallbackTag);

            var resetBrush = (status != null && status.IsFreshReady)
                ? _palette.Accent
                : ((status != null && status.IsPast) ? _palette.Info : _palette.TextMuted);
            var resetWeight = (status != null && (status.IsFreshReady || status.IsPast)) ? FontWeights.Medium : FontWeights.Normal;
            var resetTb = UiControls.MakeText(status != null ? status.Label : "-", 11.5, resetBrush, resetWeight);
            if (status != null)
                resetTb.ToolTip = (status.IsFreshReady || status.IsPast) ? status.ExactLocal : ("Resets " + status.ExactLocal);
            if (win.resetsAt.HasValue && win.usedPercent > 0)
            {
                var capturedWin = win;
                _countdownUpdaters.Add(delegate (long tickMs)
                {
                    var nextSt = Scoring.FormatWindowStatus(capturedWin, tickMs);
                    resetTb.Text = nextSt != null ? nextSt.Label : "-";
                    if (nextSt != null)
                    {
                        resetTb.Foreground = nextSt.IsFreshReady
                            ? _palette.Accent
                            : (nextSt.IsPast ? _palette.Info : _palette.TextMuted);
                        resetTb.FontWeight = (nextSt.IsFreshReady || nextSt.IsPast) ? FontWeights.Medium : FontWeights.Normal;
                        resetTb.ToolTip = (nextSt.IsFreshReady || nextSt.IsPast) ? nextSt.ExactLocal : ("Resets " + nextSt.ExactLocal);
                    }
                });
            }
            DockPanel.SetDock(resetTb, Dock.Right);
            top.Children.Add(resetTb);

            var left = new StackPanel { Orientation = Orientation.Horizontal };
            var tagTb = UiControls.MakeText(tag, 11.5, _palette.TextMuted, FontWeights.Medium);
            tagTb.MinWidth = 24;
            left.Children.Add(tagTb);
            left.Children.Add(UiControls.MakeText(
                displayed.HasValue ? (displayed.Value + "%") : "-",
                12.5, _palette.HealthTextBrush(tier), FontWeights.SemiBold));
            top.Children.Add(left);
            s.Children.Add(top);
            s.Children.Add(UiControls.MakeProgressBar(displayed, tier, _palette, 5));
            return s;
        }
    }
}

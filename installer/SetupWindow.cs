using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

[assembly: AssemblyTitle("Quota Desk Setup")]
[assembly: AssemblyDescription("Quota Desk Installer, Repair & Uninstaller")]
[assembly: AssemblyProduct("Quota Desk")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace CodexUsage
{
    public sealed class SetupWindow : Window
    {
        private readonly InstallOptions _options;
        private readonly InstallStatus _status;
        private ThemePalette _palette;

        private string _page;
        private string _maintTab;
        private string _lastAction;
        private string _installedExePath;
        private UninstallResult _uninstallResult;
        private string _errorMessage;

        private int _progressPct;
        private string _progressText;
        private TextBox _dirBox;
        private bool _busy;

        private readonly Grid _rootGrid;

        public SetupWindow(InstallOptions options, InstallStatus status, string requestedMode, ThemePalette paletteOverride = null)
        {
            _options = options ?? new InstallOptions();
            _status = status ?? InstallerCore.DetectInstallState(_options);
            _palette = paletteOverride ?? ThemePalette.ForPreference("system");

            if (_status.IsInstalled)
            {
                _options.InstallDir = _status.InstalledDir;
                _options.CreateStartMenuShortcut = true;
                _options.CreateDesktopShortcut = _status.HasDesktopShortcut;
                _options.StartWithWindows = _status.HasStartWithWindows;
                if (string.Equals(requestedMode, "uninstall", StringComparison.OrdinalIgnoreCase))
                {
                    _page = "uninstall";
                    _maintTab = "uninstall";
                }
                else if (string.Equals(requestedMode, "repair", StringComparison.OrdinalIgnoreCase))
                {
                    _page = "repair";
                    _maintTab = "repair";
                }
                else
                {
                    _page = "choose";
                    _maintTab = "repair";
                }
            }
            else
            {
                _page = "welcome";
                _maintTab = "repair";
            }

            Title = "Quota Desk Setup";
            var work = SystemParameters.WorkArea;
            double targetW = 640;
            double targetH = 460;
            Width = work.Width > 0 ? Math.Min(targetW, Math.Max(460, work.Width - 40)) : targetW;
            Height = work.Height > 0 ? Math.Min(targetH, Math.Max(420, work.Height - 40)) : targetH;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontFamily = UiControls.UiFont;
            Background = _palette.BgSurface;
            Foreground = _palette.TextPrimary;
            UiControls.ApplyModernScrollBars(this, _palette);

            _rootGrid = new Grid { Background = _palette.BgSurface };
            Content = _rootGrid;

            SourceInitialized += delegate
            {
                ThemePalette.ApplyWindowTitleBarTheme(this, _palette.IsDark);
            };
            KeyDown += delegate (object s, KeyEventArgs e)
            {
                if (e.Key == Key.Escape && !_busy) Close();
            };
            Closed += delegate
            {
                if (_uninstallResult != null && _uninstallResult.NeedsDeferredSelfCleanup)
                {
                    InstallerCore.ScheduleDeferredSelfCleanup(_uninstallResult.SelfExePath, _uninstallResult.InstallDir);
                }
            };

            Render();
        }

        public void SetPreviewState(string page, string maintTab, bool purgeChecked, int progressPct, string progressText, string lastAction)
        {
            if (page == "install") _page = "folder";
            else if (page == "maintenance") _page = string.Equals(maintTab, "uninstall", StringComparison.OrdinalIgnoreCase) ? "uninstall" : "repair";
            else _page = page;
            if (!string.IsNullOrEmpty(maintTab)) _maintTab = maintTab;
            _options.RemoveUserDataOnUninstall = purgeChecked;
            _progressPct = progressPct;
            _progressText = progressText;
            if (!string.IsNullOrEmpty(lastAction)) _lastAction = lastAction;
            if (page == "done")
            {
                _status.IsInstalled = !string.Equals(_lastAction, "uninstall", StringComparison.OrdinalIgnoreCase);
            }
            Render();
        }

        private void Render()
        {
            _rootGrid.Children.Clear();
            _rootGrid.RowDefinitions.Clear();
            _rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            _rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var header = BuildHeader();
            Grid.SetRow(header, 0);
            _rootGrid.Children.Add(header);

            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            var body = new StackPanel { Margin = new Thickness(24, 18, 24, 18) };

            if (!string.IsNullOrEmpty(_errorMessage))
            {
                var errTb = UiControls.MakeText(_errorMessage, 12.5, _palette.Danger);
                errTb.TextWrapping = TextWrapping.Wrap;
                var errBox = new Border
                {
                    Background = _palette.DangerSoft,
                    BorderBrush = _palette.Danger,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(12, 9, 12, 9),
                    Margin = new Thickness(0, 0, 0, 14),
                    Child = errTb
                };
                body.Children.Add(errBox);
            }

            if (_page == "progress")
            {
                BuildProgressBody(body);
            }
            else if (_page == "done")
            {
                BuildDoneBody(body);
            }
            else if (_page == "choose")
            {
                BuildChooseBody(body);
            }
            else if (_page == "repair" || _page == "uninstall")
            {
                _maintTab = _page;
                BuildMaintenanceBody(body);
            }
            else if (_page == "folder")
            {
                BuildInstallBody(body);
            }
            else
            {
                BuildWelcomeBody(body);
            }

            scroll.Content = body;
            Grid.SetRow(scroll, 1);
            _rootGrid.Children.Add(scroll);

            var footer = BuildFooter();
            Grid.SetRow(footer, 2);
            _rootGrid.Children.Add(footer);
        }

        private Border BuildHeader()
        {
            var border = new Border
            {
                Background = _palette.BgHeader,
                BorderBrush = _palette.BorderSubtle,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(24, 18, 24, 16)
            };

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var brand = new Border
            {
                Margin = new Thickness(0, 0, 14, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = Icons.BrandMark(40)
            };
            Grid.SetColumn(brand, 0);
            row.Children.Add(brand);

            var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            textStack.Children.Add(UiControls.MakeText("Quota Desk Setup", 16.5, _palette.TextPrimary, FontWeights.SemiBold));

            string sub = WizardSubtitle();
            var subTb = UiControls.MakeText(sub, 12.5, _palette.TextSecondary);
            subTb.Margin = new Thickness(0, 3, 0, 0);
            textStack.Children.Add(subTb);

            Grid.SetColumn(textStack, 1);
            row.Children.Add(textStack);
            border.Child = row;
            return border;
        }

        private string WizardSubtitle()
        {
            if (_page == "welcome") return "Welcome to the Quota Desk setup wizard.";
            if (_page == "folder") return "Choose where to install, then click Install.";
            if (_page == "choose") return "Quota Desk is already installed on this PC.";
            if (_page == "repair") return "Repair the installed copy without removing your accounts.";
            if (_page == "uninstall") return "Remove Quota Desk from this PC.";
            if (_page == "progress") return "Please wait. Do not close this window.";
            return "Setup is complete.";
        }

        private void BuildWelcomeBody(StackPanel body)
        {
            body.Children.Add(UiControls.MakeText("Welcome", 20, _palette.TextPrimary, FontWeights.SemiBold));
            var intro = UiControls.MakeText(
                "This wizard installs Quota Desk for your Windows user. It does not ask for an administrator password.",
                13, _palette.TextSecondary);
            intro.TextWrapping = TextWrapping.Wrap;
            intro.Margin = new Thickness(0, 8, 0, 16);
            body.Children.Add(intro);

            body.Children.Add(UiControls.MakeText("Setup will", 12, _palette.TextMuted, FontWeights.SemiBold));
            var list = UiControls.MakeText(
                "• Copy Quota Desk into your user Programs folder\n• Add it to the Start menu and Installed apps\n• Leave your accounts on this PC if you uninstall later, unless you choose to delete them",
                13, _palette.TextPrimary);
            list.TextWrapping = TextWrapping.Wrap;
            list.Margin = new Thickness(0, 8, 0, 0);
            list.LineHeight = 22;
            body.Children.Add(list);
        }

        private void BuildChooseBody(StackPanel body)
        {
            body.Children.Add(UiControls.MakeText("Already installed", 20, _palette.TextPrimary, FontWeights.SemiBold));
            var intro = UiControls.MakeText(
                "Quota Desk is already installed in " + _options.InstallDir + ". Choose what you want to do.",
                13, _palette.TextSecondary);
            intro.TextWrapping = TextWrapping.Wrap;
            intro.Margin = new Thickness(0, 8, 0, 14);
            body.Children.Add(intro);

            body.Children.Add(MakeChoiceRow(
                "Repair",
                "Replace the program files and shortcuts. Your saved accounts stay.",
                _maintTab != "uninstall",
                delegate { _maintTab = "repair"; _errorMessage = null; Render(); }));
            body.Children.Add(MakeChoiceRow(
                "Remove",
                "Uninstall Quota Desk from this PC.",
                _maintTab == "uninstall",
                delegate { _maintTab = "uninstall"; _errorMessage = null; Render(); }));
        }

        private Border MakeChoiceRow(string title, string subtitle, bool selected, Action onSelect)
        {
            var outer = new Border
            {
                Background = selected ? _palette.BgSubtle : _palette.BgSurface,
                BorderBrush = selected ? _palette.Accent : _palette.BorderSubtle,
                BorderThickness = new Thickness(selected ? 2 : 1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(14, 12, 14, 12),
                Margin = new Thickness(0, 0, 0, 10),
                Cursor = Cursors.Hand
            };
            var row = new DockPanel();
            var mark = new Border
            {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(9),
                BorderBrush = selected ? _palette.Accent : _palette.BorderStrong,
                BorderThickness = new Thickness(2),
                Background = selected ? _palette.Accent : Brushes.Transparent,
                Margin = new Thickness(0, 2, 12, 0),
                VerticalAlignment = VerticalAlignment.Top,
                Child = selected ? Icons.Check(Brushes.White, 10) : null
            };
            DockPanel.SetDock(mark, Dock.Left);
            row.Children.Add(mark);
            var text = new StackPanel();
            text.Children.Add(UiControls.MakeText(title, 14, _palette.TextPrimary, FontWeights.SemiBold));
            var sub = UiControls.MakeText(subtitle, 12.5, _palette.TextSecondary);
            sub.TextWrapping = TextWrapping.Wrap;
            sub.Margin = new Thickness(0, 3, 0, 0);
            text.Children.Add(sub);
            row.Children.Add(text);
            outer.Child = row;
            outer.MouseLeftButtonUp += delegate { onSelect(); };
            return outer;
        }

        private void BuildInstallBody(StackPanel body)
        {
            body.Children.Add(UiControls.MakeText("INSTALL LOCATION (PER-USER, NO ADMIN REQUIRED)", 11, _palette.TextMuted, FontWeights.SemiBold));

            var dirGrid = new Grid { Margin = new Thickness(0, 7, 0, 16) };
            dirGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            dirGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            dirGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _dirBox = UiControls.MakeTextBox(_options.InstallDir, _palette, false, true);
            _dirBox.Height = 34;
            _dirBox.Padding = new Thickness(10, 0, 10, 0);
            _dirBox.VerticalAlignment = VerticalAlignment.Center;
            _dirBox.TextChanged += delegate { _options.InstallDir = _dirBox.Text; };
            Grid.SetColumn(_dirBox, 0);
            dirGrid.Children.Add(_dirBox);

            var browseBtn = UiControls.MakeButton("Browse…", _palette, ButtonVariant.Default, delegate { BrowseInstallDir(); });
            browseBtn.Height = 34;
            browseBtn.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(browseBtn, 2);
            dirGrid.Children.Add(browseBtn);
            body.Children.Add(dirGrid);

            body.Children.Add(UiControls.MakeText("SETUP OPTIONS", 11, _palette.TextMuted, FontWeights.SemiBold));
            var optsCard = MakeCard(new Thickness(0, 8, 0, 0));
            var stack = new StackPanel();
            stack.Children.Add(MakeCheckRow(
                "Create Start Menu shortcut",
                "Adds Quota Desk to Windows Start and Search.",
                _options.CreateStartMenuShortcut, false, true,
                delegate (bool v) { _options.CreateStartMenuShortcut = v; Render(); }));
            stack.Children.Add(MakeCheckRow(
                "Create Desktop shortcut",
                "Places a Quota Desk shortcut on your Desktop.",
                _options.CreateDesktopShortcut, false, true,
                delegate (bool v) { _options.CreateDesktopShortcut = v; Render(); }));
            stack.Children.Add(MakeCheckRow(
                "Start Quota Desk when Windows starts",
                "Launches automatically when you sign in to Windows.",
                _options.StartWithWindows, false, true,
                delegate (bool v) { _options.StartWithWindows = v; Render(); }));
            stack.Children.Add(MakeCheckRow(
                "Launch Quota Desk after install",
                "Opens the dashboard immediately once setup completes.",
                _options.LaunchAfterInstall, false, false,
                delegate (bool v) { _options.LaunchAfterInstall = v; Render(); }));
            optsCard.Child = stack;
            body.Children.Add(optsCard);
        }

        private void BuildMaintenanceBody(StackPanel body)
        {
            if (_maintTab == "uninstall")
            {
                var infoCard = MakeCard(new Thickness(0, 0, 0, 14));
                var infoStack = new StackPanel();
                infoStack.Children.Add(UiControls.MakeText("What will be removed", 13, _palette.TextPrimary, FontWeights.SemiBold));
                var desc = UiControls.MakeText(
                    "Removes Quota Desk.exe, Start Menu and Desktop shortcuts, auto-start registration, and the Windows Installed Apps entry from:\n" + _options.InstallDir,
                    12, _palette.TextSecondary);
                desc.TextWrapping = TextWrapping.Wrap;
                desc.Margin = new Thickness(0, 5, 0, 0);
                infoStack.Children.Add(desc);
                infoCard.Child = infoStack;
                body.Children.Add(infoCard);

                bool purge = _options.RemoveUserDataOnUninstall;
                var dataCard = new Border
                {
                    Background = purge ? _palette.DangerSoft : _palette.BgSubtle,
                    BorderBrush = purge ? _palette.Danger : _palette.BorderSubtle,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(14, 10, 14, 10)
                };
                dataCard.Child = MakeCheckRow(
                    "Also delete saved accounts, settings & DPAPI vault",
                    "Wipes " + _options.UserDataDir + ". Leave unchecked to keep your accounts for future reinstalls.",
                    purge, purge, false,
                    delegate (bool v) { _options.RemoveUserDataOnUninstall = v; Render(); });
                body.Children.Add(dataCard);
            }
            else
            {
                var infoCard = MakeCard(new Thickness(0, 0, 0, 14));
                var infoStack = new StackPanel();
                infoStack.Children.Add(UiControls.MakeText("Safe in-place repair", 13, _palette.TextPrimary, FontWeights.SemiBold));
                var desc = UiControls.MakeText(
                    "Restores a fresh Quota Desk.exe, repairs shortcuts and Windows Installed Apps registration (your saved accounts stay untouched) in:\n" + _options.InstallDir,
                    12, _palette.TextSecondary);
                desc.TextWrapping = TextWrapping.Wrap;
                desc.Margin = new Thickness(0, 5, 0, 0);
                infoStack.Children.Add(desc);
                infoCard.Child = infoStack;
                body.Children.Add(infoCard);

                var optsCard = MakeCard(new Thickness(0));
                var stack = new StackPanel();
                stack.Children.Add(MakeCheckRow(
                    "Desktop shortcut",
                    "Keep or add a Quota Desk shortcut on your Desktop.",
                    _options.CreateDesktopShortcut, false, true,
                    delegate (bool v) { _options.CreateDesktopShortcut = v; Render(); }));
                stack.Children.Add(MakeCheckRow(
                    "Start Quota Desk when Windows starts",
                    "Automatically opens Quota Desk when you sign in.",
                    _options.StartWithWindows, false, true,
                    delegate (bool v) { _options.StartWithWindows = v; Render(); }));
                stack.Children.Add(MakeCheckRow(
                    "Launch Quota Desk after repair",
                    "Opens Quota Desk once repair finishes.",
                    _options.LaunchAfterInstall, false, false,
                    delegate (bool v) { _options.LaunchAfterInstall = v; Render(); }));
                optsCard.Child = stack;
                body.Children.Add(optsCard);
            }
        }

        private void BuildProgressBody(StackPanel body)
        {
            var card = MakeCard(new Thickness(0, 26, 0, 0));
            card.Padding = new Thickness(20, 22, 20, 22);
            var stack = new StackPanel();

            string heading = _lastAction == "uninstall"
                ? "Uninstalling Quota Desk…"
                : (_lastAction == "repair" ? "Repairing Quota Desk…" : "Installing Quota Desk…");
            var hRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var pctTb = UiControls.MakeText(_progressPct + "%", 13, _palette.TextSecondary, FontWeights.SemiBold);
            DockPanel.SetDock(pctTb, Dock.Right);
            hRow.Children.Add(pctTb);
            hRow.Children.Add(UiControls.MakeText(heading, 14, _palette.TextPrimary, FontWeights.SemiBold));
            stack.Children.Add(hRow);

            stack.Children.Add(UiControls.MakeProgressBar(_progressPct, HealthTier.Healthy, _palette, 7));

            var stTb = UiControls.MakeText(_progressText ?? "Working…", 12, _palette.TextSecondary);
            stTb.Margin = new Thickness(0, 10, 0, 0);
            stack.Children.Add(stTb);

            card.Child = stack;
            body.Children.Add(card);
        }

        private void BuildDoneBody(StackPanel body)
        {
            var card = MakeCard(new Thickness(0, 18, 0, 0));
            card.Padding = new Thickness(22, 24, 22, 24);
            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };

            var iconCircle = new Border
            {
                Width = 44,
                Height = 44,
                CornerRadius = new CornerRadius(22),
                Background = _palette.AccentBg,
                BorderBrush = _palette.AccentBorder,
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 0, 12),
                HorizontalAlignment = HorizontalAlignment.Center,
                Child = Icons.Check(_palette.Accent, 20)
            };
            stack.Children.Add(iconCircle);

            string title = _lastAction == "uninstall"
                ? "Quota Desk was uninstalled"
                : (_lastAction == "repair" ? "Installation repaired" : "Quota Desk is installed");
            var ttl = UiControls.MakeText(title, 16, _palette.TextPrimary, FontWeights.SemiBold);
            ttl.HorizontalAlignment = HorizontalAlignment.Center;
            stack.Children.Add(ttl);

            string detail;
            if (_lastAction == "uninstall")
            {
                detail = (_uninstallResult != null && _uninstallResult.RemovedUserData)
                    ? "Application files, shortcuts, and saved local account data were removed."
                    : "Application files and shortcuts were removed. Your saved accounts in %APPDATA%\\codex-usage were preserved.";
            }
            else
            {
                detail = "Installed to " + _options.InstallDir + ". You can search for Quota Desk in Start, pin it to your taskbar, or repair/uninstall anytime from Windows Settings > Installed Apps.";
            }
            var desc = UiControls.MakeText(detail, 12.5, _palette.TextSecondary);
            desc.TextWrapping = TextWrapping.Wrap;
            desc.TextAlignment = TextAlignment.Center;
            desc.Margin = new Thickness(0, 8, 0, 0);
            stack.Children.Add(desc);

            card.Child = stack;
            body.Children.Add(card);
        }

        private Border BuildFooter()
        {
            var border = new Border
            {
                BorderBrush = _palette.BorderSubtle,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(24, 12, 24, 12)
            };

            var row = new DockPanel();
            if (_page != "progress" && _page != "done" && _page != "welcome" && _page != "choose")
            {
                var backBtn = UiControls.MakeButton("Back", _palette, ButtonVariant.Default, delegate { GoBack(); });
                backBtn.Margin = new Thickness(0, 0, 8, 0);
                DockPanel.SetDock(backBtn, Dock.Left);
                row.Children.Add(backBtn);
            }

            var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            if (_page == "progress")
            {
                var busyBtn = UiControls.MakeButton("Please wait…", _palette, ButtonVariant.Default, null);
                busyBtn.IsEnabled = false;
                right.Children.Add(busyBtn);
            }
            else if (_page == "done")
            {
                bool willLaunch = _lastAction != "uninstall" && _options.LaunchAfterInstall && !string.IsNullOrEmpty(_installedExePath) && File.Exists(_installedExePath);
                var finBtn = UiControls.MakeButton(willLaunch ? "Finish" : "Close", _palette, ButtonVariant.Primary, delegate
                {
                    if (willLaunch)
                    {
                        try { Process.Start(new ProcessStartInfo(_installedExePath) { UseShellExecute = true }); } catch { }
                    }
                    Close();
                });
                finBtn.MinWidth = 96;
                right.Children.Add(finBtn);
            }
            else
            {
                var cancelBtn = UiControls.MakeButton("Cancel", _palette, ButtonVariant.Default, delegate { Close(); });
                cancelBtn.Margin = new Thickness(0, 0, 8, 0);
                right.Children.Add(cancelBtn);

                Button nextBtn;
                if (_page == "welcome")
                    nextBtn = UiControls.MakeButton("Next", _palette, ButtonVariant.Primary, delegate { _page = "folder"; _errorMessage = null; Render(); });
                else if (_page == "choose")
                    nextBtn = UiControls.MakeButton("Next", _palette, ButtonVariant.Primary, delegate
                    {
                        _page = _maintTab == "uninstall" ? "uninstall" : "repair";
                        _errorMessage = null;
                        Render();
                    });
                else if (_page == "uninstall")
                    nextBtn = UiControls.MakeButton("Remove", _palette, ButtonVariant.Danger, delegate { RunUninstall(); });
                else if (_page == "repair")
                    nextBtn = UiControls.MakeButton("Repair", _palette, ButtonVariant.Primary, delegate { RunInstallOrRepair("repair"); });
                else
                    nextBtn = UiControls.MakeButton("Install", _palette, ButtonVariant.Primary, delegate { RunInstallOrRepair("install"); });
                nextBtn.MinWidth = 96;
                right.Children.Add(nextBtn);
            }
            row.Children.Add(right);

            border.Child = row;
            return border;
        }

        private void GoBack()
        {
            if (_busy) return;
            _errorMessage = null;
            if (_page == "folder") _page = "welcome";
            else if (_page == "repair" || _page == "uninstall") _page = "choose";
            Render();
        }

        private Border MakeCard(Thickness margin)
        {
            return new Border
            {
                Background = _palette.BgSubtle,
                BorderBrush = _palette.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 10, 14, 10),
                Margin = margin
            };
        }

        private Border MakeCheckRow(string title, string subtitle, bool isChecked, bool dangerTint, bool bottomDivider, Action<bool> onToggle)
        {
            var outer = new Border
            {
                BorderBrush = _palette.BorderSubtle,
                BorderThickness = new Thickness(0, 0, 0, bottomDivider ? 1 : 0),
                Padding = new Thickness(0, 7, 0, 7),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand
            };

            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var box = new Border
            {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(5),
                Margin = new Thickness(0, 2, 11, 0),
                VerticalAlignment = VerticalAlignment.Top,
                Background = isChecked ? (dangerTint ? _palette.Danger : _palette.Accent) : _palette.BgInput,
                BorderBrush = isChecked ? (dangerTint ? _palette.Danger : _palette.Accent) : _palette.BorderStrong,
                BorderThickness = new Thickness(1)
            };
            if (isChecked)
            {
                box.Child = Icons.Check(Brushes.White, 11);
            }
            Grid.SetColumn(box, 0);
            g.Children.Add(box);

            var txt = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            txt.Children.Add(UiControls.MakeText(title, 12.5, dangerTint ? _palette.Danger : _palette.TextPrimary, FontWeights.SemiBold));
            var subTb = UiControls.MakeText(subtitle, 11.5, _palette.TextSecondary);
            subTb.TextWrapping = TextWrapping.Wrap;
            subTb.Margin = new Thickness(0, 2, 0, 0);
            txt.Children.Add(subTb);
            Grid.SetColumn(txt, 1);
            g.Children.Add(txt);

            outer.Child = g;
            outer.MouseLeftButtonUp += delegate { onToggle(!isChecked); };
            return outer;
        }

        private void BrowseInstallDir()
        {
            try
            {
                using (var dlg = new System.Windows.Forms.FolderBrowserDialog())
                {
                    dlg.Description = "Choose where to install Quota Desk";
                    dlg.SelectedPath = Directory.Exists(_options.InstallDir)
                        ? _options.InstallDir
                        : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath))
                    {
                        string chosen = dlg.SelectedPath.Trim();
                        if (!Path.GetFileName(chosen.TrimEnd('\\')).Equals("Quota Desk", StringComparison.OrdinalIgnoreCase))
                            chosen = Path.Combine(chosen, "Quota Desk");
                        _options.InstallDir = chosen;
                        Render();
                    }
                }
            }
            catch { }
        }

        private async void RunInstallOrRepair(string action)
        {
            if (_busy) return;
            _busy = true;
            _errorMessage = null;
            _lastAction = action;
            _page = "progress";
            _progressPct = 5;
            _progressText = "Starting…";
            Render();

            try
            {
                string installedExe = await Task.Run(delegate
                {
                    return InstallerCore.InstallOrRepair(_options, delegate (int pct, string msg)
                    {
                        var op = Dispatcher.BeginInvoke(new Action(delegate
                        {
                            _progressPct = pct;
                            _progressText = msg;
                            Render();
                        }));
                        GC.KeepAlive(op);
                    });
                });
                _installedExePath = installedExe;
                _status.IsInstalled = true;
                _status.InstalledDir = _options.InstallDir;
                _status.InstalledVersion = InstallerCore.AppVersion;
                _busy = false;
                _page = "done";
                Render();
            }
            catch (Exception ex)
            {
                _busy = false;
                _errorMessage = ex.Message;
                _page = action == "repair" ? "maintenance" : "install";
                Render();
            }
        }

        private async void RunUninstall()
        {
            if (_busy) return;
            _busy = true;
            _errorMessage = null;
            _lastAction = "uninstall";
            _page = "progress";
            _progressPct = 5;
            _progressText = "Starting uninstall…";
            Render();

            try
            {
                var res = await Task.Run(delegate
                {
                    return InstallerCore.Uninstall(_options, delegate (int pct, string msg)
                    {
                        var op = Dispatcher.BeginInvoke(new Action(delegate
                        {
                            _progressPct = pct;
                            _progressText = msg;
                            Render();
                        }));
                        GC.KeepAlive(op);
                    });
                });
                _uninstallResult = res;
                _status.IsInstalled = false;
                _busy = false;
                _page = "done";
                Render();
            }
            catch (Exception ex)
            {
                _busy = false;
                _errorMessage = ex.Message;
                _page = "maintenance";
                _maintTab = "uninstall";
                Render();
            }
        }
    }

    public static class SetupProgram
    {
        [STAThread]
        public static int Main(string[] args)
        {
            var opts = new InstallOptions();
            string mode = "auto";
            bool silent = false;
            bool dirSpecified = false;
            bool desktopSpecified = false;
            bool autostartSpecified = false;

            if (args != null)
            {
                foreach (var raw in args)
                {
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    string a = raw.Trim();
                    string low = a.ToLowerInvariant();
                    if (low == "--repair" || low == "/repair" || low == "--modify") mode = "repair";
                    else if (low == "--uninstall" || low == "/uninstall") mode = "uninstall";
                    else if (low == "--install" || low == "/install") mode = "install";
                    else if (low == "--silent" || low == "/s" || low == "/quiet") silent = true;
                    else if (low == "--desktop") { opts.CreateDesktopShortcut = true; desktopSpecified = true; }
                    else if (low == "--no-desktop") { opts.CreateDesktopShortcut = false; desktopSpecified = true; }
                    else if (low == "--autostart") { opts.StartWithWindows = true; autostartSpecified = true; }
                    else if (low == "--no-autostart") { opts.StartWithWindows = false; autostartSpecified = true; }
                    else if (low == "--purge-data") opts.RemoveUserDataOnUninstall = true;
                    else if (low == "--no-launch") opts.LaunchAfterInstall = false;
                    else if (low.StartsWith("--dir=")) { opts.InstallDir = a.Substring(6).Trim('"'); dirSpecified = true; }
                }
            }

            if (silent)
            {
                try
                {
                    if (mode == "uninstall")
                    {
                        var res = InstallerCore.Uninstall(opts);
                        if (res.NeedsDeferredSelfCleanup)
                            InstallerCore.ScheduleDeferredSelfCleanup(res.SelfExePath, res.InstallDir);
                    }
                    else
                    {
                        var detected = InstallerCore.DetectInstallState(opts);
                        if (detected.IsInstalled && (mode == "repair" || mode == "auto"))
                        {
                            if (!dirSpecified && !string.IsNullOrWhiteSpace(detected.InstalledDir))
                                opts.InstallDir = detected.InstalledDir;
                            if (!desktopSpecified) opts.CreateDesktopShortcut = detected.HasDesktopShortcut;
                            if (!autostartSpecified) opts.StartWithWindows = detected.HasStartWithWindows;
                        }
                        InstallerCore.InstallOrRepair(opts);
                    }
                    return 0;
                }
                catch
                {
                    return 1;
                }
            }

            try
            {
                RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
                var status = InstallerCore.DetectInstallState(opts);
                var app = new Application();
                app.ShutdownMode = ShutdownMode.OnMainWindowClose;
                var win = new SetupWindow(opts, status, mode);
                app.MainWindow = win;
                app.Run(win);
                return 0;
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    "Quota Desk Setup encountered an error:\n\n" + ex.Message,
                    "Quota Desk Setup",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return 1;
            }
        }
    }
}

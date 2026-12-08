using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;

namespace CodexUsage
{
    public enum ButtonVariant
    {
        Default,
        Primary,
        SoftAccent,
        Info,
        Danger,
        Ghost
    }

    public static class UiControls
    {
        public static readonly FontFamily UiFont = new FontFamily("Segoe UI Variable Text, Segoe UI");
        public static readonly FontFamily MonoFont = new FontFamily("Cascadia Code, Consolas, Courier New");
        private static readonly Dictionary<string, ControlTemplate> _btnTemplateCache = new Dictionary<string, ControlTemplate>();
        private static readonly Dictionary<bool, ControlTemplate> _iconSegTemplateCache = new Dictionary<bool, ControlTemplate>();
        private static readonly Dictionary<string, ControlTemplate> _segBtnTemplateCache = new Dictionary<string, ControlTemplate>();
        private static readonly Dictionary<bool, ControlTemplate> _textBoxTemplateCache = new Dictionary<bool, ControlTemplate>();
        private static readonly Dictionary<bool, ControlTemplate> _passwordBoxTemplateCache = new Dictionary<bool, ControlTemplate>();
        private static readonly Dictionary<bool, Style> _scrollBarStyleCache = new Dictionary<bool, Style>();

        public static void ApplyModernScrollBars(FrameworkElement host, ThemePalette palette)
        {
            if (host == null || palette == null) return;
            host.Resources[typeof(ScrollBar)] = GetModernScrollBarStyle(palette);
        }

        public static Style GetModernScrollBarStyle(ThemePalette palette)
        {
            bool isDark = palette != null && palette.IsDark;
            Style cached;
            if (_scrollBarStyleCache.TryGetValue(isDark, out cached))
                return cached;

            string thumbNormal = isDark ? "#52A0A8B8" : "#340F172A";
            string thumbHover  = isDark ? "#94B9C1D2" : "#680F172A";
            string thumbDrag   = isDark ? "#C4D7DEEB" : "#960F172A";

            string xaml =
                "<Style xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
                "       xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" " +
                "       TargetType=\"{x:Type ScrollBar}\">" +
                "  <Setter Property=\"Stylus.IsFlicksEnabled\" Value=\"False\" />" +
                "  <Setter Property=\"Foreground\" Value=\"" + thumbNormal + "\" />" +
                "  <Setter Property=\"Background\" Value=\"Transparent\" />" +
                "  <Setter Property=\"Width\" Value=\"10\" />" +
                "  <Setter Property=\"MinWidth\" Value=\"10\" />" +
                "  <Setter Property=\"Template\">" +
                "    <Setter.Value>" +
                "      <ControlTemplate TargetType=\"{x:Type ScrollBar}\">" +
                "        <Grid x:Name=\"Bg\" Background=\"Transparent\" Margin=\"0,4,2,4\">" +
                "          <Track x:Name=\"PART_Track\" IsDirectionReversed=\"True\">" +
                "            <Track.DecreaseRepeatButton>" +
                "              <RepeatButton Command=\"ScrollBar.PageUpCommand\" Focusable=\"False\">" +
                "                <RepeatButton.Template>" +
                "                  <ControlTemplate TargetType=\"{x:Type RepeatButton}\">" +
                "                    <Border Background=\"Transparent\" />" +
                "                  </ControlTemplate>" +
                "                </RepeatButton.Template>" +
                "              </RepeatButton>" +
                "            </Track.DecreaseRepeatButton>" +
                "            <Track.IncreaseRepeatButton>" +
                "              <RepeatButton Command=\"ScrollBar.PageDownCommand\" Focusable=\"False\">" +
                "                <RepeatButton.Template>" +
                "                  <ControlTemplate TargetType=\"{x:Type RepeatButton}\">" +
                "                    <Border Background=\"Transparent\" />" +
                "                  </ControlTemplate>" +
                "                </RepeatButton.Template>" +
                "              </RepeatButton>" +
                "            </Track.IncreaseRepeatButton>" +
                "            <Track.Thumb>" +
                "              <Thumb Cursor=\"Hand\" MinHeight=\"28\">" +
                "                <Thumb.Template>" +
                "                  <ControlTemplate TargetType=\"{x:Type Thumb}\">" +
                "                    <Border x:Name=\"Pill\" Width=\"5\" CornerRadius=\"3\" Background=\"" + thumbNormal + "\" HorizontalAlignment=\"Center\" SnapsToDevicePixels=\"True\" />" +
                "                    <ControlTemplate.Triggers>" +
                "                      <Trigger Property=\"IsMouseOver\" Value=\"True\">" +
                "                        <Setter TargetName=\"Pill\" Property=\"Background\" Value=\"" + thumbHover + "\" />" +
                "                        <Setter TargetName=\"Pill\" Property=\"Width\" Value=\"7\" />" +
                "                        <Setter TargetName=\"Pill\" Property=\"CornerRadius\" Value=\"3.5\" />" +
                "                      </Trigger>" +
                "                      <Trigger Property=\"IsDragging\" Value=\"True\">" +
                "                        <Setter TargetName=\"Pill\" Property=\"Background\" Value=\"" + thumbDrag + "\" />" +
                "                        <Setter TargetName=\"Pill\" Property=\"Width\" Value=\"7\" />" +
                "                        <Setter TargetName=\"Pill\" Property=\"CornerRadius\" Value=\"3.5\" />" +
                "                      </Trigger>" +
                "                    </ControlTemplate.Triggers>" +
                "                  </ControlTemplate>" +
                "                </Thumb.Template>" +
                "              </Thumb>" +
                "            </Track.Thumb>" +
                "          </Track>" +
                "        </Grid>" +
                "      </ControlTemplate>" +
                "    </Setter.Value>" +
                "  </Setter>" +
                "  <Style.Triggers>" +
                "    <Trigger Property=\"Orientation\" Value=\"Horizontal\">" +
                "      <Setter Property=\"Width\" Value=\"Auto\" />" +
                "      <Setter Property=\"MinWidth\" Value=\"0\" />" +
                "      <Setter Property=\"Height\" Value=\"10\" />" +
                "      <Setter Property=\"MinHeight\" Value=\"10\" />" +
                "      <Setter Property=\"Template\">" +
                "        <Setter.Value>" +
                "          <ControlTemplate TargetType=\"{x:Type ScrollBar}\">" +
                "            <Grid x:Name=\"Bg\" Background=\"Transparent\" Margin=\"4,0,4,2\">" +
                "              <Track x:Name=\"PART_Track\" IsDirectionReversed=\"False\">" +
                "                <Track.DecreaseRepeatButton>" +
                "                  <RepeatButton Command=\"ScrollBar.PageLeftCommand\" Focusable=\"False\">" +
                "                    <RepeatButton.Template>" +
                "                      <ControlTemplate TargetType=\"{x:Type RepeatButton}\">" +
                "                        <Border Background=\"Transparent\" />" +
                "                      </ControlTemplate>" +
                "                    </RepeatButton.Template>" +
                "                  </RepeatButton>" +
                "                </Track.DecreaseRepeatButton>" +
                "                <Track.IncreaseRepeatButton>" +
                "                  <RepeatButton Command=\"ScrollBar.PageRightCommand\" Focusable=\"False\">" +
                "                    <RepeatButton.Template>" +
                "                      <ControlTemplate TargetType=\"{x:Type RepeatButton}\">" +
                "                        <Border Background=\"Transparent\" />" +
                "                      </ControlTemplate>" +
                "                    </RepeatButton.Template>" +
                "                  </RepeatButton>" +
                "                </Track.IncreaseRepeatButton>" +
                "                <Track.Thumb>" +
                "                  <Thumb Cursor=\"Hand\" MinWidth=\"28\">" +
                "                    <Thumb.Template>" +
                "                      <ControlTemplate TargetType=\"{x:Type Thumb}\">" +
                "                        <Border x:Name=\"Pill\" Height=\"5\" CornerRadius=\"3\" Background=\"" + thumbNormal + "\" VerticalAlignment=\"Center\" SnapsToDevicePixels=\"True\" />" +
                "                        <ControlTemplate.Triggers>" +
                "                          <Trigger Property=\"IsMouseOver\" Value=\"True\">" +
                "                            <Setter TargetName=\"Pill\" Property=\"Background\" Value=\"" + thumbHover + "\" />" +
                "                            <Setter TargetName=\"Pill\" Property=\"Height\" Value=\"7\" />" +
                "                            <Setter TargetName=\"Pill\" Property=\"CornerRadius\" Value=\"3.5\" />" +
                "                          </Trigger>" +
                "                          <Trigger Property=\"IsDragging\" Value=\"True\">" +
                "                            <Setter TargetName=\"Pill\" Property=\"Background\" Value=\"" + thumbDrag + "\" />" +
                "                            <Setter TargetName=\"Pill\" Property=\"Height\" Value=\"7\" />" +
                "                            <Setter TargetName=\"Pill\" Property=\"CornerRadius\" Value=\"3.5\" />" +
                "                          </Trigger>" +
                "                        </ControlTemplate.Triggers>" +
                "                      </ControlTemplate>" +
                "                    </Thumb.Template>" +
                "                  </Thumb>" +
                "                </Track.Thumb>" +
                "              </Track>" +
                "            </Grid>" +
                "          </ControlTemplate>" +
                "        </Setter.Value>" +
                "      </Setter>" +
                "    </Trigger>" +
                "  </Style.Triggers>" +
                "</Style>";

            var style = (Style)XamlReader.Parse(xaml);
            style.Seal();
            _scrollBarStyleCache[isDark] = style;
            return style;
        }

        public static Ellipse MakeDot(SolidColorBrush fill, double size = 8)
        {
            return new Ellipse
            {
                Width = size,
                Height = size,
                Fill = fill,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        public static Border MakePill(string text, SolidColorBrush bg, SolidColorBrush fg, SolidColorBrush border = null, double fontSize = 11)
        {
            var tb = new TextBlock
            {
                Text = text,
                FontFamily = UiFont,
                FontSize = fontSize,
                FontWeight = FontWeights.Medium,
                Foreground = fg,
                VerticalAlignment = VerticalAlignment.Center
            };
            var b = new Border
            {
                Background = bg,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(7, 2.5, 7, 2.5),
                Child = tb,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (border != null)
            {
                b.BorderBrush = border;
                b.BorderThickness = new Thickness(1);
            }
            return b;
        }

        public static Border MakeIconPill(UIElement icon, string text, SolidColorBrush bg, SolidColorBrush fg, SolidColorBrush border = null, double fontSize = 11)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (icon != null)
            {
                var wrap = new Border { Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center, Child = icon };
                row.Children.Add(wrap);
            }
            row.Children.Add(new TextBlock
            {
                Text = text,
                FontFamily = UiFont,
                FontSize = fontSize,
                FontWeight = FontWeights.Medium,
                Foreground = fg,
                VerticalAlignment = VerticalAlignment.Center
            });
            var b = new Border
            {
                Background = bg,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(7, 2.5, 7, 2.5),
                Child = row,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (border != null)
            {
                b.BorderBrush = border;
                b.BorderThickness = new Thickness(1);
            }
            return b;
        }

        public static Button MakeContentButton(
            object content,
            ThemePalette palette,
            ButtonVariant variant,
            RoutedEventHandler onClick,
            bool small = false,
            string tooltip = null,
            double? fixedWidth = null)
        {
            var btn = MakeButton("", palette, variant, onClick, small, tooltip, fixedWidth);
            btn.Content = content;
            return btn;
        }

        public static StackPanel MakeIconLabel(UIElement icon, string label, SolidColorBrush fg, double fontSize = 12.5, FontWeight? weight = null)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (icon != null)
            {
                sp.Children.Add(new Border { Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, Child = icon });
            }
            sp.Children.Add(MakeText(label, fontSize, fg, weight));
            return sp;
        }

        public static Border MakeIconSegmentedSwitch(
            UIElement[] icons,
            string[] tooltips,
            int activeIndex,
            ThemePalette palette,
            Action<int> onSelect)
        {
            var container = new Border
            {
                Background = palette.BgSubtle,
                BorderBrush = palette.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(2),
                Height = 32,
                VerticalAlignment = VerticalAlignment.Center
            };

            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            for (int i = 0; i < icons.Length; i++)
            {
                int idx = i;
                bool isActive = idx == activeIndex;
                var btn = new Button
                {
                    Content = icons[i],
                    Height = 26,
                    Width = 29,
                    Padding = new Thickness(0),
                    Background = isActive ? palette.BgSurface : Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand,
                    ToolTip = (tooltips != null && i < tooltips.Length) ? tooltips[i] : null,
                    FocusVisualStyle = null
                };

                ControlTemplate tpl;
                if (!_iconSegTemplateCache.TryGetValue(isActive, out tpl))
                {
                    tpl = new ControlTemplate(typeof(Button));
                    var bd = new FrameworkElementFactory(typeof(Border));
                    bd.Name = "bd";
                    bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
                    bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
                    var cp = new FrameworkElementFactory(typeof(ContentPresenter));
                    cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
                    cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
                    bd.AppendChild(cp);
                    tpl.VisualTree = bd;
                    tpl.Seal();
                    _iconSegTemplateCache[isActive] = tpl;
                }

                btn.Template = tpl;
                btn.Click += delegate { onSelect(idx); };
                if (i > 0) btn.Margin = new Thickness(2, 0, 0, 0);
                panel.Children.Add(btn);
            }

            container.Child = panel;
            return container;
        }

        public static TextBlock MakeText(
            string text,
            double size,
            SolidColorBrush fg,
            FontWeight? weight = null,
            bool mono = false,
            bool ellipsis = false)
        {
            var tb = new TextBlock
            {
                Text = text ?? "",
                FontFamily = mono ? MonoFont : UiFont,
                FontSize = size,
                Foreground = fg,
                FontWeight = weight.HasValue ? weight.Value : FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (ellipsis)
            {
                tb.TextTrimming = TextTrimming.CharacterEllipsis;
                tb.TextWrapping = TextWrapping.NoWrap;
            }
            return tb;
        }

        public static Button MakeButton(
            string text,
            ThemePalette palette,
            ButtonVariant variant,
            RoutedEventHandler onClick,
            bool small = false,
            string tooltip = null,
            double? fixedWidth = null)
        {
            SolidColorBrush normalBg, hoverBg, fg, border;
            FontWeight weight = FontWeights.Medium;

            switch (variant)
            {
                case ButtonVariant.Primary:
                    normalBg = palette.PrimaryBtnBg;
                    hoverBg = palette.PrimaryBtnHover;
                    fg = palette.PrimaryBtnFg;
                    border = Brushes.Transparent;
                    weight = FontWeights.SemiBold;
                    break;
                case ButtonVariant.SoftAccent:
                    normalBg = palette.AccentBg;
                    hoverBg = palette.AccentBorder;
                    fg = palette.Accent;
                    border = palette.AccentBorder;
                    weight = FontWeights.SemiBold;
                    break;
                case ButtonVariant.Info:
                    normalBg = palette.InfoSoft;
                    hoverBg = palette.BgSubtleHover;
                    fg = palette.Info;
                    border = palette.InfoSoft;
                    break;
                case ButtonVariant.Danger:
                    normalBg = palette.DangerSoft;
                    hoverBg = palette.BgSubtleHover;
                    fg = palette.Danger;
                    border = palette.DangerSoft;
                    break;
                case ButtonVariant.Ghost:
                    normalBg = Brushes.Transparent;
                    hoverBg = palette.BgSubtle;
                    fg = palette.TextSecondary;
                    border = Brushes.Transparent;
                    break;
                default:
                    normalBg = palette.BgSurface;
                    hoverBg = palette.BgSubtle;
                    fg = palette.TextPrimary;
                    border = palette.BorderSubtle;
                    break;
            }

            double h = small ? 28 : 32;
            var pad = fixedWidth.HasValue ? new Thickness(0) : (small ? new Thickness(10, 0, 10, 0) : new Thickness(12, 0, 12, 0));

            var btn = new Button
            {
                Content = text,
                Height = h,
                Padding = pad,
                Background = normalBg,
                Foreground = fg,
                BorderBrush = border,
                BorderThickness = new Thickness(1),
                FontFamily = UiFont,
                FontSize = small ? 12 : 12.5,
                FontWeight = weight,
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                FocusVisualStyle = null
            };
            if (fixedWidth.HasValue) btn.Width = fixedWidth.Value;
            if (!string.IsNullOrEmpty(tooltip)) btn.ToolTip = tooltip;

            string cacheKey = (palette.IsDark ? "D:" : "L:") + variant.ToString() + ":" + (small ? "S" : "M");
            ControlTemplate tpl;
            if (!_btnTemplateCache.TryGetValue(cacheKey, out tpl))
            {
                tpl = new ControlTemplate(typeof(Button));
                var borderFactory = new FrameworkElementFactory(typeof(Border));
                borderFactory.Name = "bd";
                borderFactory.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
                borderFactory.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Button.BorderBrushProperty));
                borderFactory.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Button.BorderThicknessProperty));
                borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(small ? 7 : 8));
                borderFactory.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Button.PaddingProperty));

                var cp = new FrameworkElementFactory(typeof(ContentPresenter));
                cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
                cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
                borderFactory.AppendChild(cp);
                tpl.VisualTree = borderFactory;

                var hoverTrig = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
                hoverTrig.Setters.Add(new Setter(Border.BackgroundProperty, hoverBg, "bd"));
                if (variant == ButtonVariant.Default)
                    hoverTrig.Setters.Add(new Setter(Border.BorderBrushProperty, palette.BorderStrong, "bd"));
                if (variant == ButtonVariant.Ghost)
                    hoverTrig.Setters.Add(new Setter(Control.ForegroundProperty, palette.TextPrimary));
                tpl.Triggers.Add(hoverTrig);

                var disabledTrig = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
                disabledTrig.Setters.Add(new Setter(UIElement.OpacityProperty, 0.45));
                tpl.Triggers.Add(disabledTrig);

                tpl.Seal();
                _btnTemplateCache[cacheKey] = tpl;
            }

            btn.Template = tpl;
            if (onClick != null) btn.Click += onClick;
            return btn;
        }

        public static TextBox MakeTextBox(string initialText, ThemePalette palette, bool readOnly = false, bool mono = false)
        {
            var tb = new TextBox
            {
                Text = initialText ?? "",
                IsReadOnly = readOnly,
                FontFamily = mono ? MonoFont : UiFont,
                FontSize = mono ? 12 : 13,
                Foreground = palette.TextPrimary,
                Background = palette.BgInput,
                BorderBrush = palette.BorderSubtle,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 7, 10, 7),
                CaretBrush = palette.TextPrimary,
                VerticalContentAlignment = VerticalAlignment.Center
            };

            ControlTemplate tpl;
            if (!_textBoxTemplateCache.TryGetValue(palette.IsDark, out tpl))
            {
                tpl = new ControlTemplate(typeof(TextBox));
                var bd = new FrameworkElementFactory(typeof(Border));
                bd.Name = "bd";
                bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
                bd.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
                bd.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
                bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
                bd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));

                var host = new FrameworkElementFactory(typeof(ScrollViewer));
                host.Name = "PART_ContentHost";
                host.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
                host.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
                bd.AppendChild(host);
                tpl.VisualTree = bd;

                var focusTrig = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
                focusTrig.Setters.Add(new Setter(Border.BorderBrushProperty, palette.Info, "bd"));
                tpl.Triggers.Add(focusTrig);

                tpl.Seal();
                _textBoxTemplateCache[palette.IsDark] = tpl;
            }

            tb.Template = tpl;
            return tb;
        }

        public static PasswordBox MakePasswordBox(ThemePalette palette)
        {
            var pb = new PasswordBox
            {
                FontFamily = UiFont,
                FontSize = 13,
                Foreground = palette.TextPrimary,
                Background = palette.BgInput,
                BorderBrush = palette.BorderSubtle,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 7, 10, 7),
                CaretBrush = palette.TextPrimary,
                VerticalContentAlignment = VerticalAlignment.Center
            };

            ControlTemplate tpl;
            if (!_passwordBoxTemplateCache.TryGetValue(palette.IsDark, out tpl))
            {
                tpl = new ControlTemplate(typeof(PasswordBox));
                var bd = new FrameworkElementFactory(typeof(Border));
                bd.Name = "bd";
                bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
                bd.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
                bd.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
                bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
                bd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));

                var host = new FrameworkElementFactory(typeof(ScrollViewer));
                host.Name = "PART_ContentHost";
                host.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
                host.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
                bd.AppendChild(host);
                tpl.VisualTree = bd;

                var focusTrig = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
                focusTrig.Setters.Add(new Setter(Border.BorderBrushProperty, palette.Info, "bd"));
                tpl.Triggers.Add(focusTrig);

                tpl.Seal();
                _passwordBoxTemplateCache[palette.IsDark] = tpl;
            }

            pb.Template = tpl;
            return pb;
        }

        public static FrameworkElement MakeProgressBar(int? percent, HealthTier tier, ThemePalette palette, double height = 5)
        {
            double ratio = percent.HasValue ? Math.Max(0.0, Math.Min(100.0, percent.Value)) / 100.0 : 0.0;
            var grid = new Grid { Height = height };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ratio, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0001, 1.0 - ratio), GridUnitType.Star) });

            var track = new Border
            {
                Background = palette.BgTrack,
                CornerRadius = new CornerRadius(height / 2.0),
                Height = height
            };
            Grid.SetColumnSpan(track, 2);
            grid.Children.Add(track);

            if (percent.HasValue && percent.Value > 0)
            {
                var fill = new Border
                {
                    Background = palette.HealthBarBrush(tier),
                    CornerRadius = new CornerRadius(height / 2.0),
                    Height = height
                };
                Grid.SetColumn(fill, 0);
                grid.Children.Add(fill);
            }

            return grid;
        }

        public static Border MakeActiveBadge(ThemePalette palette, double minWidth = 74)
        {
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            row.Children.Add(new Border
            {
                Margin = new Thickness(0, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = Icons.Check(palette.Accent, 11)
            });
            row.Children.Add(new TextBlock
            {
                Text = "Active",
                FontFamily = UiFont,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = palette.Accent,
                VerticalAlignment = VerticalAlignment.Center
            });
            return new Border
            {
                Background = palette.AccentBg,
                BorderBrush = palette.AccentBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Height = 28,
                MinWidth = minWidth,
                Padding = new Thickness(9, 0, 9, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = row
            };
        }

        public static Border MakeSegmentedSwitch(
            string[] labels,
            int activeIndex,
            ThemePalette palette,
            Action<int> onSelect,
            bool compactIcons = false,
            bool stretchEqual = false)
        {
            var container = new Border
            {
                Background = palette.BgSubtle,
                BorderBrush = palette.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(2),
                Height = 32,
                VerticalAlignment = VerticalAlignment.Center,
                ClipToBounds = true
            };

            bool wrapRows = stretchEqual && labels != null && labels.Length >= 5;
            if (wrapRows)
            {
                container.Height = double.NaN;
                container.MinHeight = 32;
                container.HorizontalAlignment = HorizontalAlignment.Stretch;
                int cols = labels.Length == 6 ? 3 : 4;
                var ug = new UniformGrid { Columns = cols };
                for (int i = 0; i < labels.Length; i++)
                {
                    int idx = i;
                    bool isActive = idx == activeIndex;
                    var btn = CreateSegmentedButton(labels[i], isActive, palette, compactIcons, true, delegate { onSelect(idx); });
                    btn.Margin = new Thickness(2);
                    btn.HorizontalAlignment = HorizontalAlignment.Stretch;
                    ug.Children.Add(btn);
                }
                container.Child = ug;
                return container;
            }

            if (stretchEqual)
            {
                container.HorizontalAlignment = HorizontalAlignment.Stretch;
                var grid = new Grid();
                for (int i = 0; i < labels.Length; i++)
                {
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    int idx = i;
                    bool isActive = idx == activeIndex;
                    var btn = CreateSegmentedButton(labels[i], isActive, palette, compactIcons, true, delegate { onSelect(idx); });
                    btn.HorizontalAlignment = HorizontalAlignment.Stretch;
                    if (i > 0) btn.Margin = new Thickness(2, 0, 0, 0);
                    Grid.SetColumn(btn, i);
                    grid.Children.Add(btn);
                }
                container.Child = grid;
                return container;
            }

            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            for (int i = 0; i < labels.Length; i++)
            {
                int idx = i;
                bool isActive = idx == activeIndex;
                var btn = CreateSegmentedButton(labels[i], isActive, palette, compactIcons, false, delegate { onSelect(idx); });
                if (i > 0) btn.Margin = new Thickness(2, 0, 0, 0);
                panel.Children.Add(btn);
            }

            container.Child = panel;
            return container;
        }

        private static Button CreateSegmentedButton(
            string label,
            bool isActive,
            ThemePalette palette,
            bool compactIcons,
            bool constrain,
            RoutedEventHandler onClick)
        {
            var caption = new TextBlock
            {
                Text = label ?? "",
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
                FontFamily = UiFont,
                FontSize = compactIcons ? 13 : 12,
                FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Medium
            };
            var btn = new Button
            {
                Content = caption,
                Height = 26,
                MinWidth = constrain ? 0 : (compactIcons ? 28 : 54),
                Padding = constrain
                    ? new Thickness(6, 0, 6, 0)
                    : (compactIcons ? new Thickness(7, 0, 7, 0) : new Thickness(10, 0, 10, 0)),
                Background = isActive ? palette.BgSurface : Brushes.Transparent,
                Foreground = isActive ? palette.TextPrimary : palette.TextSecondary,
                BorderThickness = new Thickness(0),
                FontFamily = UiFont,
                FontSize = compactIcons ? 13 : 12,
                FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Medium,
                Cursor = Cursors.Hand,
                FocusVisualStyle = null,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                ToolTip = label
            };

            string segKey = (palette.IsDark ? "D:" : "L:") + (isActive ? "1" : "0");
            ControlTemplate tpl;
            if (!_segBtnTemplateCache.TryGetValue(segKey, out tpl))
            {
                tpl = new ControlTemplate(typeof(Button));
                var bd = new FrameworkElementFactory(typeof(Border));
                bd.Name = "bd";
                bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
                bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
                bd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Button.PaddingProperty));
                bd.SetValue(UIElement.ClipToBoundsProperty, true);
                var cp = new FrameworkElementFactory(typeof(ContentPresenter));
                cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
                cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
                bd.AppendChild(cp);
                tpl.VisualTree = bd;

                if (!isActive)
                {
                    var h = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
                    h.Setters.Add(new Setter(Control.ForegroundProperty, palette.TextPrimary));
                    tpl.Triggers.Add(h);
                }

                tpl.Seal();
                _segBtnTemplateCache[segKey] = tpl;
            }
            btn.Template = tpl;
            btn.Click += onClick;
            return btn;
        }

        public static Panel MakeColorSwatches(string selectedColor, ThemePalette palette, Action<string> onSelect)
        {
            var panel = new WrapPanel { Orientation = Orientation.Horizontal };
            foreach (var colorId in Scoring.ColorPalette)
            {
                string cId = colorId;
                bool selected = string.Equals(selectedColor, cId, StringComparison.OrdinalIgnoreCase);
                var outer = new Border
                {
                    Width = 26,
                    Height = 26,
                    CornerRadius = new CornerRadius(13),
                    Margin = new Thickness(0, 0, 8, 0),
                    Padding = new Thickness(2),
                    BorderBrush = selected ? palette.TextPrimary : Brushes.Transparent,
                    BorderThickness = new Thickness(2),
                    Cursor = Cursors.Hand,
                    ToolTip = char.ToUpper(cId[0]) + cId.Substring(1)
                };
                outer.Child = new Ellipse { Fill = palette.SwatchBrush(cId) };
                outer.MouseLeftButtonUp += delegate { onSelect(cId); };
                panel.Children.Add(outer);
            }
            return panel;
        }
    }
}

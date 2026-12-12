using ManagedShell;
using ManagedShell.WindowsTasks;
using ManagedShell.WindowsTray;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Deskbar.Configuration;

namespace Deskbar;

/// <summary>
/// Compact, DPI-aware BeOS R5-inspired Deskbar. ManagedShell supplies live
/// window tracking and notification-area integration; WPF supplies the layout.
/// </summary>
public sealed class DeskbarWindow : Window
{
    private const double DeskbarWidth = 120;
    private const double DeskbarHeight = 149;
    private const double MenuWidth = 148;

    private readonly ShellManager _shell;
    private readonly StackPanel _applicationPanel = new() { Orientation = Orientation.Vertical };
    private readonly TextBlock _clock = new() { FontSize = 10, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly Popup _menuPopup = new() { AllowsTransparency = true, StaysOpen = false, Placement = PlacementMode.AbsolutePoint };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DeskbarMenuConfiguration _menuConfiguration;
    private TrayNetworkStatusItem? _networkStatusItem;
    private bool _dateVisible;
    private bool _isDisposed;

    public DeskbarWindow(ShellManager shell)
    {
        _shell = shell;
        _menuConfiguration = DeskbarMenuConfiguration.LoadOrCreate();
        Width = DeskbarWidth;
        Height = DeskbarHeight;
        MinWidth = DeskbarWidth;
        MaxWidth = DeskbarWidth;
        MinHeight = DeskbarHeight;
        MaxHeight = DeskbarHeight;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Background = new SolidColorBrush(Color.FromRgb(205, 205, 205));
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;

        var workArea = SystemParameters.WorkArea;
        Left = workArea.Right - DeskbarWidth;
        Top = workArea.Top + 4;

        var outer = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(205, 205, 205)),
            BorderBrush = Brushes.Black,
            BorderThickness = new Thickness(1),
            SnapsToDevicePixels = true
        };
        var layout = new DockPanel { LastChildFill = true };
        outer.Child = layout;
        Content = outer;

        var header = BuildHeader();
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);

        var status = BuildStatus();
        DockPanel.SetDock(status, Dock.Top);
        layout.Children.Add(status);

        var roster = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(218, 218, 218)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(130, 130, 130)),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = _applicationPanel
            }
        };
        layout.Children.Add(roster);

        _menuPopup.Child = BuildLauncherMenu();

        RefreshApplications();
        _shell.Tasks.GroupedWindows.CollectionChanged += OnWindowsChanged;
        _timer.Tick += (_, _) => UpdateClock();
        _timer.Start();
        UpdateClock();

        SourceInitialized += (_, _) =>
        {
            // Re-evaluate placement after WPF has applied the monitor DPI.
            var area = SystemParameters.WorkArea;
            Left = area.Right - Width;
            Top = area.Top + 4;
        };
    }

    private UIElement BuildHeader()
    {
        var strip = new Border
        {
            Height = 22,
            Background = new LinearGradientBrush(Color.FromRgb(205, 205, 205), Color.FromRgb(155, 155, 155), 90),
            BorderBrush = new SolidColorBrush(Color.FromRgb(90, 90, 90)),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(2),
            Cursor = Cursors.Hand
        };
        // The BeOS logo is intentionally omitted for now; the title strip remains
        // the clickable launcher target, matching the original Deskbar geometry.
        strip.MouseLeftButtonUp += (_, e) => { e.Handled = true; ToggleMenu(); };
        return strip;
    }

    private UIElement BuildStatus()
    {
        var status = new Border
        {
            Height = 40,
            Background = new LinearGradientBrush(Color.FromRgb(232, 232, 232), Color.FromRgb(190, 190, 190), 90),
            BorderBrush = new SolidColorBrush(Color.FromRgb(125, 125, 125)),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(3, 2, 4, 2)
        };

        // BeOS uses a compact two-row notification area with the clock held
        // in its own right-hand column. A fixed-width WrapPanel prevents the
        // icons from pushing the clock out or flowing unpredictably.
        var row = new Grid { VerticalAlignment = VerticalAlignment.Center };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _clock.Margin = new Thickness(0, 4, 2, 0);
        _clock.Width = 43;
        _clock.TextAlignment = TextAlignment.Right;
        _clock.VerticalAlignment = VerticalAlignment.Top;
        _clock.HorizontalAlignment = HorizontalAlignment.Right;
        _clock.Foreground = Brushes.Black;
        Grid.SetColumn(_clock, 1);
        row.Children.Add(_clock);

        // ManagedShell receives legacy notification icons from Explorer. On
        // Windows 11, network status is often part of Quick Settings rather than
        // a legacy NotifyIcon. Add the Shell network glyph as the first item when
        // ManagedShell has not supplied one, using a CompositeCollection so all
        // tray entries share one left-aligned WrapPanel.
        var notificationIcons = _shell.NotificationArea?.TrayIcons;
        var hasNetworkIcon = notificationIcons?
            .OfType<NotifyIcon>()
            .Any(icon => icon.GUID == new Guid(NotificationArea.NETWORK_GUID)) == true;

        var trayItems = new CompositeCollection();
        if (!hasNetworkIcon)
        {
            var networkIcon = MenuIconProvider.GetStockIcon(103); // SIID_NETWORKCONNECT
            if (networkIcon is not null)
            {
                _networkStatusItem = new TrayNetworkStatusItem(networkIcon, NetworkInterface.GetIsNetworkAvailable());
                trayItems.Add(_networkStatusItem);
            }
        }

        if (notificationIcons is not null)
            trayItems.Add(new CollectionContainer { Collection = notificationIcons });

        var tray = new ItemsControl
        {
            // Use the raw collection so Deskbar shows notification icons
            // regardless of Windows' pinned/overflow distinction.
            ItemsSource = trayItems,
            Width = 58,
            Height = 34,
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 1, 0, 0)
        };
        var trayPanel = new FrameworkElementFactory(typeof(WrapPanel));
        trayPanel.SetValue(WrapPanel.OrientationProperty, Orientation.Horizontal);
        trayPanel.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
        trayPanel.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Top);
        trayPanel.SetValue(FrameworkElement.WidthProperty, 58d);
        tray.ItemsPanel = new ItemsPanelTemplate(trayPanel);

        // ItemsControl's ContentPresenter containers must not stretch across
        // the entire tray width; each button should occupy only its icon cell.
        var itemContainerStyle = new Style(typeof(ContentPresenter));
        itemContainerStyle.Setters.Add(new Setter(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left));
        itemContainerStyle.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Top));
        tray.ItemContainerStyle = itemContainerStyle;

        var image = new FrameworkElementFactory(typeof(Image));
        image.SetValue(FrameworkElement.WidthProperty, 16d);
        image.SetValue(FrameworkElement.HeightProperty, 16d);
        image.SetValue(FrameworkElement.MarginProperty, new Thickness(1, 0, 1, 0));
        image.SetValue(Image.StretchProperty, Stretch.Uniform);
        image.SetBinding(Image.SourceProperty, new Binding("Icon"));

        var iconButton = new FrameworkElementFactory(typeof(Button));
        iconButton.SetValue(FrameworkElement.WidthProperty, 18d);
        iconButton.SetValue(FrameworkElement.HeightProperty, 18d);
        iconButton.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
        iconButton.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Top);
        iconButton.SetValue(Button.HorizontalContentAlignmentProperty, HorizontalAlignment.Center);
        iconButton.SetValue(Button.VerticalContentAlignmentProperty, VerticalAlignment.Center);
        iconButton.SetValue(Button.PaddingProperty, new Thickness(0));
        iconButton.SetValue(Button.MarginProperty, new Thickness(0));
        iconButton.SetValue(Button.BackgroundProperty, Brushes.Transparent);
        iconButton.SetValue(Button.BorderThicknessProperty, new Thickness(0));
        iconButton.SetBinding(Button.ToolTipProperty, new Binding("Title"));
        iconButton.AddHandler(Button.ClickEvent, new RoutedEventHandler(OnTrayIconButtonClick));
        iconButton.AppendChild(image);
        tray.ItemTemplate = new DataTemplate { VisualTree = iconButton };

        Grid.SetColumn(tray, 0);
        row.Children.Add(tray);
        status.Child = row;
        status.MouseLeftButtonUp += (_, _) => { _dateVisible = !_dateVisible; UpdateClock(); };
        return status;
    }

    private UIElement BuildLauncherMenu()
    {
        var panel = new StackPanel { Width = MenuWidth, Background = new SolidColorBrush(Color.FromRgb(220, 220, 220)) };
        AddMenuItem(panel, "About BeOS", ShowAbout);
        AddMenuItem(panel, "Find...", OpenSearch);
        AddMenuItem(panel, "Hide Replicants", () => { });
        AddMenuItem(panel, "Configure Be Menu...", () => OpenFolder(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu)));
        AddSeparator(panel);
        AddMenuItem(panel, "Restart", () => SystemAction("/r"));
        AddMenuItem(panel, "Shut Down", () => SystemAction("/s"));
        AddSeparator(panel);
        AddMenuItem(panel, "Recent Documents", () => OpenFolder(Environment.GetFolderPath(Environment.SpecialFolder.Recent)), true);
        AddMenuItem(panel, "Recent Applications", () => OpenFolder(Environment.GetFolderPath(Environment.SpecialFolder.Recent)), true);
        AddSeparator(panel);
        AddMenuItem(panel, "Applications", () => ShowConfiguredSubmenu("Applications", _menuConfiguration.Applications), true, true);
        AddMenuItem(panel, "Demos", () => ShowConfiguredSubmenu("Demos", _menuConfiguration.Demos), true, true);
        AddMenuItem(panel, "Preferences", () => ShowConfiguredSubmenu("Preferences", BuildPreferencesMenu()), true, true);

        return new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(220, 220, 220)),
            BorderBrush = Brushes.Black,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(1),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, Opacity = 0.35, BlurRadius = 7, ShadowDepth = 3 },
            Child = panel
        };
    }

    private static void AddMenuItem(Panel panel, string title, Action action, bool hasSubmenu = false, bool showFolderIcon = false)
    {
        var grid = new Grid { Height = 17, Background = Brushes.Transparent };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        if (showFolderIcon)
        {
            // Small, native vector folder glyph in the same muted yellow used
            // by classic BeOS folder artwork; it scales cleanly at high DPI.
            var folder = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M1,3 L1,1 L5,1 L7,3 L13,3 L13,11 L1,11 Z"),
                Fill = new SolidColorBrush(Color.FromRgb(226, 190, 88)),
                Stroke = new SolidColorBrush(Color.FromRgb(92, 75, 35)),
                StrokeThickness = 0.8,
                Width = 13,
                Height = 11,
                Stretch = Stretch.Fill,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 0, 0)
            };
            grid.Children.Add(folder);
        }
        var label = new TextBlock
        {
            Text = title,
            FontSize = 10,
            Foreground = Brushes.Black,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(showFolderIcon ? 18 : 13, 0, 2, 0)
        };
        grid.Children.Add(label);
        if (hasSubmenu)
        {
            var arrow = new TextBlock { Text = "▶", FontSize = 8, Foreground = Brushes.Black, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(arrow, 1);
            grid.Children.Add(arrow);
        }
        var row = new Border { Child = grid, Background = Brushes.Transparent };
        row.MouseEnter += (_, _) => row.Background = new SolidColorBrush(Color.FromRgb(175, 195, 220));
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        row.MouseLeftButtonUp += (_, e) => { e.Handled = true; action(); };
        panel.Children.Add(row);
    }

    private void ShowConfiguredSubmenu(string title, IReadOnlyList<DeskbarMenuEntry> entries)
    {
        var menu = new System.Windows.Controls.ContextMenu
        {
            Background = new SolidColorBrush(Color.FromRgb(220, 220, 220)),
            BorderBrush = Brushes.Black,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(1),
            Placement = PlacementMode.Right,
            PlacementTarget = _menuPopup.Child,
            HasDropShadow = true
        };
        foreach (var entry in entries)
            menu.Items.Add(CreateMenuItem(entry));
        if (entries.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "(Empty)", IsEnabled = false });
        }
        menu.IsOpen = true;
    }

    private static MenuItem CreateMenuItem(DeskbarMenuEntry entry)
    {
        var item = new MenuItem { Header = entry.Name };
        var icon = MenuIconProvider.GetIcon(entry);
        if (icon is not null)
        {
            item.Icon = new Image
            {
                Source = icon,
                Width = 16,
                Height = 16,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        if (entry.IsFolder || entry.Children.Count > 0)
        {
            if (entry.Children.Count == 0)
                item.Items.Add(new MenuItem { Header = "(Empty)", IsEnabled = false });
            else
            {
                foreach (var child in entry.Children)
                    item.Items.Add(CreateMenuItem(child));
            }
        }
        else if (!string.IsNullOrWhiteSpace(entry.Path))
        {
            item.Click += (_, _) => LaunchPreference(entry);
        }
        return item;
    }

    private static void LaunchPreference(DeskbarMenuEntry entry)
    {
        try
        {
            if (entry.TargetType == "control-panel")
            {
                Process.Start(new ProcessStartInfo("control.exe", entry.Path!) { UseShellExecute = true });
            }
            else
            {
                Process.Start(new ProcessStartInfo(entry.Path!) { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not open {entry.Name}.\\n\\n{ex.Message}", "Deskbar", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static IReadOnlyList<DeskbarMenuEntry> BuildPreferencesMenu()
    {
        var entries = new List<DeskbarMenuEntry>
        {
            new()
            {
                Name = "System Settings",
                IsFolder = true,
                Children = new List<DeskbarMenuEntry>
                {
                    Settings("System", "ms-settings:"),
                    Settings("Display", "ms-settings:display"),
                    Settings("Sound", "ms-settings:sound"),
                    Settings("Notifications", "ms-settings:notifications"),
                    Settings("Focus", "ms-settings:quiethours"),
                    Settings("Power", "ms-settings:powersleep"),
                    Settings("Storage", "ms-settings:storagesense"),
                    Settings("Multitasking", "ms-settings:multitasking"),
                    Settings("Clipboard", "ms-settings:clipboard"),
                    Settings("Remote Desktop", "ms-settings:remotedesktop"),
                    Settings("About", "ms-settings:about")
                }
            },
            new()
            {
                Name = "Devices",
                IsFolder = true,
                Children = new List<DeskbarMenuEntry>
                {
                    Settings("Bluetooth", "ms-settings:bluetooth"),
                    Settings("Printers & scanners", "ms-settings:printers"),
                    Settings("Mouse", "ms-settings:mousetouchpad"),
                    Settings("Touchpad", "ms-settings:devices-touchpad"),
                    Settings("Typing", "ms-settings:typing"),
                    Settings("Pen & Windows Ink", "ms-settings:pen"),
                    Settings("AutoPlay", "ms-settings:autoplay"),
                    Settings("Cameras", "ms-settings:camera")
                }
            },
            new()
            {
                Name = "Network",
                IsFolder = true,
                Children = new List<DeskbarMenuEntry>
                {
                    Settings("Network status", "ms-settings:network-status"),
                    Settings("Wi-Fi", "ms-settings:network-wifi"),
                    Settings("Ethernet", "ms-settings:network-ethernet"),
                    Settings("VPN", "ms-settings:network-vpn"),
                    Settings("Proxy", "ms-settings:network-proxy"),
                    Settings("Mobile hotspot", "ms-settings:network-mobilehotspot")
                }
            },
            new()
            {
                Name = "Personalisation",
                IsFolder = true,
                Children = new List<DeskbarMenuEntry>
                {
                    Settings("Background", "ms-settings:personalization-background"),
                    Settings("Colours", "ms-settings:personalization-colors"),
                    Settings("Lock screen", "ms-settings:lockscreen"),
                    Settings("Themes", "ms-settings:themes"),
                    Settings("Start", "ms-settings:personalization-start"),
                    Settings("Taskbar", "ms-settings:taskbar"),
                    Settings("Fonts", "ms-settings:fonts")
                }
            },
            new()
            {
                Name = "Apps",
                IsFolder = true,
                Children = new List<DeskbarMenuEntry>
                {
                    Settings("Installed apps", "ms-settings:appsfeatures"),
                    Settings("Default apps", "ms-settings:defaultapps"),
                    Settings("Startup apps", "ms-settings:startupapps"),
                    Settings("Optional features", "ms-settings:optionalfeatures")
                }
            },
            new()
            {
                Name = "Accounts",
                IsFolder = true,
                Children = new List<DeskbarMenuEntry>
                {
                    Settings("Your info", "ms-settings:yourinfo"),
                    Settings("Sign-in options", "ms-settings:signinoptions"),
                    Settings("Other users", "ms-settings:otherusers"),
                    Settings("Access work or school", "ms-settings:workplace"),
                    Settings("Email & accounts", "ms-settings:emailandaccounts")
                }
            },
            new()
            {
                Name = "Time & language",
                IsFolder = true,
                Children = new List<DeskbarMenuEntry>
                {
                    Settings("Date & time", "ms-settings:dateandtime"),
                    Settings("Language & region", "ms-settings:regionlanguage"),
                    Settings("Typing", "ms-settings:typing")
                }
            },
            new()
            {
                Name = "Privacy & security",
                IsFolder = true,
                Children = new List<DeskbarMenuEntry>
                {
                    Settings("Privacy", "ms-settings:privacy"),
                    Settings("Location", "ms-settings:privacy-location"),
                    Settings("Camera", "ms-settings:privacy-webcam"),
                    Settings("Microphone", "ms-settings:privacy-microphone"),
                    Settings("Windows Security", "ms-settings:windowsdefender")
                }
            },
            new()
            {
                Name = "Windows Update",
                IsFolder = true,
                Children = new List<DeskbarMenuEntry>
                {
                    Settings("Windows Update", "ms-settings:windowsupdate"),
                    Settings("Update history", "ms-settings:windowsupdate-history"),
                    Settings("Advanced options", "ms-settings:windowsupdate-options")
                }
            },
            new()
            {
                Name = "Control Panel",
                IsFolder = true,
                Children = GetControlPanelEntries()
            }
        };

        foreach (var category in entries.Where(entry => entry.IsFolder))
            category.TargetType = "settings-category";

        return entries;
    }

    private static DeskbarMenuEntry Settings(string name, string uri) =>
        new() { Name = name, Path = uri, TargetType = "settings" };

    private static List<DeskbarMenuEntry> GetControlPanelEntries()
    {
        var applets = new (string Name, string File)[]
        {
            ("Add or Remove Programs", "appwiz.cpl"),
            ("Date and Time", "timedate.cpl"),
            ("Display", "desk.cpl"),
            ("Fonts", "fonts.cpl"),
            ("Internet Properties", "inetcpl.cpl"),
            ("Keyboard", "main.cpl keyboard"),
            ("Mouse", "main.cpl"),
            ("Network Connections", "ncpa.cpl"),
            ("Power Options", "powercfg.cpl"),
            ("Programs and Features", "appwiz.cpl"),
            ("Region", "intl.cpl"),
            ("Sound", "mmsys.cpl"),
            ("System Properties", "sysdm.cpl"),
            ("Windows Firewall", "firewall.cpl"),
            ("Windows Security and Maintenance", "wscui.cpl")
        };

        return applets
            .Where(applet => File.Exists(Path.Combine(Environment.SystemDirectory, applet.File.Split(' ')[0])))
            .Select(applet => new DeskbarMenuEntry
            {
                Name = applet.Name,
                Path = applet.File,
                TargetType = "control-panel"
            })
            .GroupBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static void AddSeparator(Panel panel)
    {
        panel.Children.Add(new Border
        {
            Height = 4,
            Margin = new Thickness(0, 1, 0, 1),
            BorderBrush = new SolidColorBrush(Color.FromRgb(145, 145, 145)),
            BorderThickness = new Thickness(0, 1, 0, 0)
        });
    }

    private void PositionMenu()
    {
        // AbsolutePoint uses screen coordinates, avoiding the relative placement
        // clamping that otherwise pushes the menu against the top edge.
        _menuPopup.HorizontalOffset = Left - MenuWidth;
        _menuPopup.VerticalOffset = Top + 1;
    }

    private void ToggleMenu()
    {
        if (_menuPopup.IsOpen) _menuPopup.IsOpen = false;
        else
        {
            PositionMenu();
            _menuPopup.IsOpen = true;
        }
    }

    public void OpenMenuForCapture()
    {
        PositionMenu();
        _menuPopup.IsOpen = true;
    }

    public void OpenApplicationsMenuForCapture()
    {
        OpenMenuForCapture();
        ShowConfiguredSubmenu("Applications", _menuConfiguration.Applications);
    }

    public void OpenPreferencesMenuForCapture()
    {
        OpenMenuForCapture();
        ShowConfiguredSubmenu("Preferences", BuildPreferencesMenu());
    }

    private void RefreshApplications()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.Invoke(RefreshApplications); return; }
        _applicationPanel.Children.Clear();

        // Group the live task collection by executable identity. This avoids
        // depending on the grouping view's presentation groups, which can
        // collapse unrelated windows under a shared category.
        var applicationGroups = _shell.Tasks.GroupedWindows
            .Cast<ApplicationWindow>()
            .Where(window => window.ShowInTaskbar)
            .GroupBy(window => string.IsNullOrWhiteSpace(window.WinFileName) ? window.WinFileDescription : window.WinFileName,
                StringComparer.OrdinalIgnoreCase);

        foreach (var group in applicationGroups)
        {
            var windows = group.ToList();
            if (windows.Count == 0) continue;
            var first = windows[0];
            var title = first.WinFileDescription;
            if (string.IsNullOrWhiteSpace(title))
                title = Path.GetFileNameWithoutExtension(first.WinFileName);
            if (string.IsNullOrWhiteSpace(title))
                title = first.Title;

            var row = new Grid { Height = 21, Background = Brushes.Transparent };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var icon = new Image
            {
                Width = 16,
                Height = 16,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                DataContext = first
            };
            icon.SetBinding(Image.SourceProperty, new Binding("Icon"));
            row.Children.Add(icon);
            var name = new TextBlock
            {
                Text = title,
                FontSize = 10,
                Foreground = Brushes.Black,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(1, 0, 3, 0)
            };
            Grid.SetColumn(name, 1);
            row.Children.Add(name);
            var item = new Border
            {
                Height = 21,
                Background = Brushes.Transparent,
                BorderBrush = new SolidColorBrush(Color.FromRgb(185, 185, 185)),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = row
            };
            item.ToolTip = first.WinFileName;
            item.MouseEnter += (_, _) => item.Background = new SolidColorBrush(Color.FromRgb(190, 205, 220));
            item.MouseLeave += (_, _) => item.Background = Brushes.Transparent;
            item.MouseLeftButtonUp += (_, e) => { e.Handled = true; ShowWindowMenu(item, windows); };
            _applicationPanel.Children.Add(item);
        }

        if (_applicationPanel.Children.Count == 0)
            _applicationPanel.Children.Add(new TextBlock { Text = "No running applications", FontSize = 9, Margin = new Thickness(5), Foreground = Brushes.Gray });
    }

    private void ShowWindowMenu(FrameworkElement target, List<ApplicationWindow> windows)
    {
        var menu = new System.Windows.Controls.ContextMenu { PlacementTarget = target, Placement = PlacementMode.Right };
        foreach (var win in windows)
        {
            var item = new MenuItem { Header = win.Title, IsCheckable = true, IsChecked = win.State == ApplicationWindow.WindowState.Active };
            item.Click += (_, _) => win.BringToFront();
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var show = new MenuItem { Header = "Show all windows" };
        show.Click += (_, _) => windows.ForEach(w => w.BringToFront());
        menu.Items.Add(show);
        var minimize = new MenuItem { Header = "Minimise all windows" };
        minimize.Click += (_, _) => windows.ForEach(w => w.Minimize());
        menu.Items.Add(minimize);
        var close = new MenuItem { Header = "Close all windows" };
        close.Click += (_, _) => windows.ToList().ForEach(w => w.Close());
        menu.Items.Add(close);
        menu.IsOpen = true;
    }

    private void OnWindowsChanged(object? sender, NotifyCollectionChangedEventArgs e) => Dispatcher.BeginInvoke(RefreshApplications);

    private void UpdateClock()
    {
        var now = DateTime.Now;
        _clock.Text = _dateVisible ? now.ToString("ddd, d MMM") : now.ToString("h:mm tt");

        _networkStatusItem?.UpdateNetworkAvailability(NetworkInterface.GetIsNetworkAvailable());
    }

    private void OnTrayIconButtonClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is TrayNetworkStatusItem)
            OpenNetworkSettings();
    }

    private static void OpenSearch() => Process.Start(new ProcessStartInfo("search-ms:") { UseShellExecute = true });
    private static void OpenNetworkSettings() =>
        Process.Start(new ProcessStartInfo("ms-settings:network-status") { UseShellExecute = true });
    private static void OpenFolder(string path) { if (Directory.Exists(path)) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
    private static void SystemAction(string action)
    {
        var verb = action == "/r" ? "restart" : "shut down";
        if (MessageBox.Show($"Are you sure you want to {verb} Windows?", "Deskbar", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            Process.Start(new ProcessStartInfo("shutdown", $"{action} /t 0") { UseShellExecute = false, CreateNoWindow = true });
    }
    private static void ShowAbout() => MessageBox.Show("Deskbar is a BeOS-inspired application launcher and running-application roster for Windows.\n\nBuilt with ManagedShell.", "About Deskbar", MessageBoxButton.OK, MessageBoxImage.Information);

    private sealed class TrayNetworkStatusItem : INotifyPropertyChanged
    {
        public TrayNetworkStatusItem(ImageSource icon, bool isConnected)
        {
            Icon = icon;
            Title = GetTitle(isConnected);
        }

        public ImageSource Icon { get; }

        public string Title { get; private set; }

        public event PropertyChangedEventHandler? PropertyChanged;

        public void UpdateNetworkAvailability(bool isConnected)
        {
            var title = GetTitle(isConnected);
            if (title == Title)
                return;

            Title = title;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Title)));
        }

        private static string GetTitle(bool isConnected) =>
            isConnected
                ? "Network connected. Open Network settings."
                : "No network connection. Open Network settings.";
    }

    protected override void OnClosed(EventArgs e)
    {
        if (!_isDisposed)
        {
            _isDisposed = true;
            _timer.Stop();
            _shell.Tasks.GroupedWindows.CollectionChanged -= OnWindowsChanged;
        }
        base.OnClosed(e);
    }
}

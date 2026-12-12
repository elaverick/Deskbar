using ManagedShell;
using ManagedShell.AppBar;
using ManagedShell.WindowsTasks;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Deskbar;

/// <summary>
/// BeOS R5-inspired vertical Deskbar. ManagedShell supplies the real appbar
/// registration and native window/tray tracking; this class supplies the UI.
/// </summary>
public sealed class DeskbarWindow : AppBarWindow
{
    private readonly ShellManager _shell;
    private readonly StackPanel _applicationPanel = new() { Orientation = Orientation.Vertical };
    private readonly StackPanel _menuPanel = new() { Orientation = Orientation.Vertical };
    private readonly TextBlock _clock = new() { FontSize = 12, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center };
    private readonly TextBlock _date = new() { FontSize = 10, TextAlignment = TextAlignment.Center, Visibility = Visibility.Collapsed };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Border _menuPopup;
    private readonly Border _windowPopup;
    private readonly StackPanel _windowList = new() { Orientation = Orientation.Vertical };
    private bool _menuVisible;
    private bool _dateVisible;
    private bool _disposed;

    public DeskbarWindow(ShellManager shell)
        : base(shell.AppBarManager, shell.ExplorerHelper, shell.FullScreenHelper,
               AppBarScreen.FromPrimaryScreen(), AppBarEdge.Right, AppBarMode.Normal, 220)
    {
        _shell = shell;
        Width = 220;
        MinWidth = 170;
        MaxWidth = 300;
        Background = Brushes.Transparent;
        ShowActivated = false;

        var root = new DockPanel
        {
            Background = new SolidColorBrush(Color.FromRgb(210, 210, 210)),
            LastChildFill = true
        };
        Content = root;

        var header = BuildHeader();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var status = BuildStatus();
        DockPanel.SetDock(status, Dock.Bottom);
        root.Children.Add(status);

        var grip = BuildGrip();
        DockPanel.SetDock(grip, Dock.Bottom);
        root.Children.Add(grip);

        var appsScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _applicationPanel,
            Background = new SolidColorBrush(Color.FromRgb(218, 218, 218))
        };
        root.Children.Add(appsScroll);

        _menuPopup = PopupBorder(_menuPanel);
        _windowPopup = PopupBorder(_windowList);
        var overlay = new Grid { IsHitTestVisible = false };
        _menuPopup.HorizontalAlignment = HorizontalAlignment.Left;
        _menuPopup.VerticalAlignment = VerticalAlignment.Top;
        _windowPopup.HorizontalAlignment = HorizontalAlignment.Left;
        _windowPopup.VerticalAlignment = VerticalAlignment.Top;
        // Popups are separate owned windows so they remain above the appbar without
        // expanding the work area.
        BuildMenu();
        RefreshApplications();
        shell.TasksService.Windows.CollectionChanged += OnWindowsChanged;
        _timer.Tick += (_, _) => UpdateClock();
        _timer.Start();
        UpdateClock();
        Closing += (_, _) => _timer.Stop();
    }

    private UIElement BuildHeader()
    {
        var header = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(245,245,245), Color.FromRgb(178,178,178), 90),
            BorderBrush = Brushes.Black,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(5)
        };
        var row = new DockPanel();
        var be = new Button
        {
            Content = new TextBlock { Text = "Be", FontWeight = FontWeights.Bold, FontSize = 18, FontFamily = new FontFamily("Arial") },
            Padding = new Thickness(8, 3, 8, 3),
            Margin = new Thickness(0),
            Background = new LinearGradientBrush(Colors.White, Color.FromRgb(190,190,190), 90),
            BorderBrush = Brushes.Gray,
            ToolTip = "Be Menu"
        };
        be.Click += (_, _) => ToggleMenu();
        row.Children.Add(be);
        var title = new TextBlock { Text = "Deskbar", FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8,0,0,0) };
        row.Children.Add(title);
        header.Child = row;
        return header;
    }

    private UIElement BuildStatus()
    {
        var panel = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(110,110,110), Color.FromRgb(75,75,75), 90),
            Padding = new Thickness(5),
            BorderThickness = new Thickness(1,1,1,0),
            BorderBrush = Brushes.Black
        };
        var stack = new StackPanel();
        stack.Children.Add(_clock);
        stack.Children.Add(_date);
        _clock.Foreground = Brushes.White;
        _date.Foreground = Brushes.White;
        var tray = new ItemsControl { Margin = new Thickness(0,5,0,0), ItemsSource = _shell.NotificationArea?.PinnedIcons };
        tray.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(WrapPanel)));
        tray.ItemTemplate = new DataTemplate
        {
            VisualTree = TrayItemFactory()
        };
        stack.Children.Add(tray);
        panel.Child = stack;
        panel.MouseLeftButtonUp += (_, _) =>
        {
            _dateVisible = !_dateVisible;
            _clock.Visibility = _dateVisible ? Visibility.Collapsed : Visibility.Visible;
            _date.Visibility = _dateVisible ? Visibility.Visible : Visibility.Collapsed;
            UpdateClock();
        };
        panel.MouseRightButtonUp += (_, _) =>
        {
            var menu = new ContextMenu();
            var show = new MenuItem { Header = "Show clock" , IsCheckable = true, IsChecked = true };
            show.Click += (_, _) => { _clock.Visibility = Visibility.Visible; _date.Visibility = Visibility.Collapsed; };
            menu.Items.Add(show);
            menu.IsOpen = true;
        };
        return panel;
    }

    private static FrameworkElementFactory TrayItemFactory()
    {
        var button = new FrameworkElementFactory(typeof(Button));
        button.SetValue(Button.PaddingProperty, new Thickness(3));
        button.SetValue(Button.MarginProperty, new Thickness(1));
        button.SetValue(Button.ToolTipProperty, new Binding("Title"));
        var image = new FrameworkElementFactory(typeof(Image));
        image.SetValue(FrameworkElement.WidthProperty, 16d);
        image.SetValue(FrameworkElement.HeightProperty, 16d);
        image.SetBinding(Image.SourceProperty, new Binding("Icon"));
        button.AppendChild(image);
        return button;
    }

    private UIElement BuildGrip()
    {
        var grip = new Border
        {
            Height = 12,
            Background = new LinearGradientBrush(Color.FromRgb(235,235,235), Color.FromRgb(160,160,160), 90),
            BorderBrush = Brushes.Black,
            BorderThickness = new Thickness(1,1,1,0),
            Cursor = Cursors.SizeAll,
            Child = new TextBlock { Text = "••••••••••••", FontSize = 8, TextAlignment = TextAlignment.Center, Foreground = Brushes.DimGray }
        };
        grip.MouseLeftButtonDown += (_, e) =>
        {
            try { DragMove(); } catch (InvalidOperationException) { }
            e.Handled = true;
        };
        grip.ToolTip = "Drag to move Deskbar";
        return grip;
    }

    private void BuildMenu()
    {
        AddMenuItem("About Deskbar", ShowAbout);
        AddMenuItem("Find…", OpenSearch);
        AddMenuItem("Show Replicants", () => MessageBox.Show(
            "Windows does not provide the BeOS Replicant protocol. Deskbar extensions are planned as a native plug-in surface.",
            "Replicants", MessageBoxButton.OK, MessageBoxImage.Information));
        AddSeparator();
        AddMenuItem("Recent Documents", () => ShowRecent(Environment.GetFolderPath(Environment.SpecialFolder.Recent)));
        AddMenuItem("Recent Applications", () => ShowRecent(Environment.GetFolderPath(Environment.SpecialFolder.Recent)));
        AddSeparator();
        AddMenuItem("Applications", () => OpenFolder(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu)));
        AddMenuItem("Preferences", () => OpenFolder(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Windows", "Start Menu", "Programs")));
        AddSeparator();
        AddMenuItem("Restart…", () => SystemAction("shutdown", "/r /t 0"));
        AddMenuItem("Shut Down…", () => SystemAction("shutdown", "/s /t 0"));
    }

    private void AddMenuItem(string label, Action action)
    {
        var item = new Button
        {
            Content = label,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(8,5,8,5),
            Margin = new Thickness(1),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = Brushes.Black
        };
        item.MouseEnter += (_, _) => item.Background = new SolidColorBrush(Color.FromRgb(60,100,160));
        item.MouseLeave += (_, _) => item.Background = Brushes.Transparent;
        item.Click += (_, _) => { HideMenu(); action(); };
        _menuPanel.Children.Add(item);
    }

    private void AddSeparator() => _menuPanel.Children.Add(new Border
    {
        Height = 1, Margin = new Thickness(4,3,4,3), Background = Brushes.Gray
    });

    private Border PopupBorder(UIElement content) => new()
    {
        Child = content,
        Background = new SolidColorBrush(Color.FromRgb(232,232,232)),
        BorderBrush = Brushes.Black,
        BorderThickness = new Thickness(1),
        Padding = new Thickness(3),
        Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 8, ShadowDepth = 2, Opacity = .35 }
    };

    private void ToggleMenu()
    {
        if (_menuVisible) { HideMenu(); return; }
        var menu = new ContextMenu { PlacementTarget = this, Placement = System.Windows.Controls.Primitives.PlacementMode.Left };
        foreach (var child in _menuPanel.Children.OfType<Button>())
        {
            var item = new MenuItem { Header = child.Content?.ToString() };
            item.Click += (_, _) => child.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
        _menuVisible = true;
        menu.Closed += (_, _) => _menuVisible = false;
    }

    private void HideMenu() => _menuVisible = false;

    private void RefreshApplications()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(RefreshApplications);
            return;
        }
        _applicationPanel.Children.Clear();
        foreach (var group in _shell.Tasks.GroupedWindows.Groups)
        {
            if (group is not CollectionViewGroup category) continue;
            var windows = category.Items.OfType<ApplicationWindow>().ToList();
            if (windows.Count == 0) continue;
            var appButton = new Button
            {
                Padding = new Thickness(5,4,5,4),
                Margin = new Thickness(2,1,2,1),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new TextBlock { Text = "◆", FontSize = 12, Margin = new Thickness(2,0,7,0) },
                        new TextBlock { Text = string.IsNullOrWhiteSpace(category.Name?.ToString()) ? windows[0].Title : category.Name.ToString(), TextTrimming = TextTrimming.CharacterEllipsis }
                    }
                },
                ToolTip = $"{windows.Count} window(s)"
            };
            appButton.Click += (_, _) => ShowWindowMenu(appButton, windows);
            _applicationPanel.Children.Add(appButton);
        }
        if (_applicationPanel.Children.Count == 0)
        {
            _applicationPanel.Children.Add(new TextBlock { Text = "No running applications", Margin = new Thickness(8), Foreground = Brushes.Gray });
        }
    }

    private void ShowWindowMenu(FrameworkElement target, List<ApplicationWindow> windows)
    {
        var menu = new ContextMenu { PlacementTarget = target, Placement = System.Windows.Controls.Primitives.PlacementMode.Right };
        foreach (var win in windows)
        {
            var item = new MenuItem { Header = win.Title, IsCheckable = true, IsChecked = win.State == ApplicationWindow.WindowState.Active };
            item.Click += (_, _) => win.Activate();
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var activate = new MenuItem { Header = "Show all windows" };
        activate.Click += (_, _) => windows.ForEach(w => w.Show());
        menu.Items.Add(activate);
        var hide = new MenuItem { Header = "Hide all windows" };
        hide.Click += (_, _) => windows.ForEach(w => w.Minimize());
        menu.Items.Add(hide);
        var close = new MenuItem { Header = "Close all windows" };
        close.Click += (_, _) => windows.ForEach(w => _shell.TasksService.CloseWindow(w));
        menu.Items.Add(close);
        menu.IsOpen = true;
    }

    private void OnWindowsChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        Dispatcher.BeginInvoke(RefreshApplications);

    private void UpdateClock()
    {
        var now = DateTime.Now;
        _clock.Text = now.ToString("h:mm tt");
        _date.Text = now.ToString("ddd, d MMM yyyy");
        _clock.Visibility = _dateVisible ? Visibility.Collapsed : Visibility.Visible;
        _date.Visibility = _dateVisible ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void ShowRecent(string path) => OpenFolder(path);

    private static void OpenSearch()
    {
        Process.Start(new ProcessStartInfo("search-ms:", UseShellExecute: true));
    }

    private static void OpenFolder(string path)
    {
        if (Directory.Exists(path)) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private static void SystemAction(string file, string args)
    {
        if (MessageBox.Show($"Are you sure you want to {args.Contains("/r") ? "restart" : "shut down"} Windows?",
            "Deskbar", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = false, CreateNoWindow = true });
    }

    private static void ShowAbout() => MessageBox.Show(
        "Deskbar is a BeOS-inspired application launcher and running-application roster for Windows.\n\nBuilt with ManagedShell.",
        "About Deskbar", MessageBoxButton.OK, MessageBoxImage.Information);

    protected override void CustomClosing()
    {
        if (AllowClose)
            _shell.TasksService.Windows.CollectionChanged -= OnWindowsChanged;
    }
}

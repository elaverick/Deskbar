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

/// <summary>BeOS R5-inspired Deskbar. ManagedShell provides AppBar and shell tracking.</summary>
public sealed class DeskbarWindow : AppBarWindow
{
    private readonly ShellManager _shell;
    private readonly StackPanel _applicationPanel = new() { Orientation = Orientation.Vertical };
    private readonly StackPanel _menuPanel = new() { Orientation = Orientation.Vertical };
    private readonly TextBlock _clock = new() { FontSize = 12, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center };
    private readonly TextBlock _date = new() { FontSize = 10, TextAlignment = TextAlignment.Center, Visibility = Visibility.Collapsed };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _dateVisible;
    private bool _isDisposed;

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

        root.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _applicationPanel,
            Background = new SolidColorBrush(Color.FromRgb(218, 218, 218))
        });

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
            Background = new LinearGradientBrush(Colors.White, Color.FromRgb(190,190,190), 90),
            BorderBrush = Brushes.Gray,
            ToolTip = "Be Menu"
        };
        be.Click += (_, _) => ToggleMenu();
        row.Children.Add(be);
        row.Children.Add(new TextBlock { Text = "Deskbar", FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8,0,0,0) });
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

        // ManagedShell exposes native tray icon objects and their WPF ImageSource.
        var tray = new ItemsControl { Margin = new Thickness(0,5,0,0), ItemsSource = _shell.NotificationArea?.PinnedIcons };
        tray.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(WrapPanel)));
        tray.ItemTemplate = new DataTemplate { VisualTree = TrayItemFactory() };
        stack.Children.Add(tray);

        panel.Child = stack;
        panel.MouseLeftButtonUp += (_, _) =>
        {
            _dateVisible = !_dateVisible;
            _clock.Visibility = _dateVisible ? Visibility.Collapsed : Visibility.Visible;
            _date.Visibility = _dateVisible ? Visibility.Visible : Visibility.Collapsed;
            UpdateClock();
        };
        return panel;
    }

    private static FrameworkElementFactory TrayItemFactory()
    {
        var image = new FrameworkElementFactory(typeof(Image));
        image.SetValue(FrameworkElement.WidthProperty, 16d);
        image.SetValue(FrameworkElement.HeightProperty, 16d);
        image.SetBinding(Image.SourceProperty, new Binding("Icon"));
        var button = new FrameworkElementFactory(typeof(Button));
        button.SetValue(Button.PaddingProperty, new Thickness(3));
        button.SetValue(Button.MarginProperty, new Thickness(1));
        button.SetValue(Button.ToolTipProperty, new Binding("Title"));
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
            "The BeOS Replicant protocol is specific to BeOS/Haiku and is not provided by Windows or ManagedShell.",
            "Replicants", MessageBoxButton.OK, MessageBoxImage.Information));
        AddSeparator();
        AddMenuItem("Recent Documents", () => OpenFolder(Environment.GetFolderPath(Environment.SpecialFolder.Recent)));
        AddMenuItem("Recent Applications", () => OpenFolder(Environment.GetFolderPath(Environment.SpecialFolder.Recent)));
        AddSeparator();
        AddMenuItem("Applications", () => OpenFolder(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu)));
        AddMenuItem("Preferences", () => OpenFolder(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Windows", "Start Menu", "Programs")));
        AddSeparator();
        AddMenuItem("Restart…", () => SystemAction("/r"));
        AddMenuItem("Shut Down…", () => SystemAction("/s"));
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
        item.Click += (_, _) => action();
        _menuPanel.Children.Add(item);
    }

    private void AddSeparator() => _menuPanel.Children.Add(new Border
    {
        Height = 1, Margin = new Thickness(4,3,4,3), Background = Brushes.Gray
    });

    private void ToggleMenu()
    {
        // Use a native WPF ContextMenu so keyboard navigation and dismissal behave normally.
        var menu = new ContextMenu { PlacementTarget = this, Placement = System.Windows.Controls.Primitives.PlacementMode.Left };
        foreach (var element in _menuPanel.Children)
        {
            if (element is Button button)
            {
                var item = new MenuItem { Header = button.Content?.ToString() };
                item.Click += (_, _) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                menu.Items.Add(item);
            }
            else menu.Items.Add(new Separator());
        }
        menu.IsOpen = true;
    }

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

            var title = string.IsNullOrWhiteSpace(category.Name?.ToString())
                ? windows[0].Title
                : category.Name.ToString();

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
                        new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis }
                    }
                },
                ToolTip = $"{windows.Count} window(s)"
            };
            appButton.Click += (_, _) => ShowWindowMenu(appButton, windows);
            _applicationPanel.Children.Add(appButton);
        }
        if (_applicationPanel.Children.Count == 0)
            _applicationPanel.Children.Add(new TextBlock { Text = "No running applications", Margin = new Thickness(8), Foreground = Brushes.Gray });
    }

    private void ShowWindowMenu(FrameworkElement target, List<ApplicationWindow> windows)
    {
        var menu = new ContextMenu { PlacementTarget = target, Placement = System.Windows.Controls.Primitives.PlacementMode.Right };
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

    private static void OpenSearch() =>
        Process.Start(new ProcessStartInfo("search-ms:", UseShellExecute: true));

    private static void OpenFolder(string path)
    {
        if (Directory.Exists(path))
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private static void SystemAction(string action)
    {
        var restart = action == "/r";
        var verb = restart ? "restart" : "shut down";
        if (MessageBox.Show($"Are you sure you want to {verb} Windows?", "Deskbar",
            MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            Process.Start(new ProcessStartInfo("shutdown", $"{action} /t 0") { UseShellExecute = false, CreateNoWindow = true });
    }

    private static void ShowAbout() => MessageBox.Show(
        "Deskbar is a BeOS-inspired application launcher and running-application roster for Windows.\n\nBuilt with ManagedShell.",
        "About Deskbar", MessageBoxButton.OK, MessageBoxImage.Information);

    protected override void CustomClosing()
    {
        if (AllowClose && !_isDisposed)
        {
            _isDisposed = true;
            _timer.Stop();
            _shell.TasksService.Windows.CollectionChanged -= OnWindowsChanged;
        }
    }
}

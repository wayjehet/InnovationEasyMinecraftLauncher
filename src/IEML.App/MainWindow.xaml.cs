using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Runtime.InteropServices;
using IEML.Core.Services;

namespace IEML.App;

public partial class MainWindow : Window
{
    bool _firstRunGuideChecked;
    enum GuideAction { Closed, Back, Next, Skip, ManageAccounts, CreateInstance, Finish }
    readonly record struct GuideStep(string TitleKey, string BodyKey, FrameworkElement Target);
    Action? _closeTour;
    Action? _refreshTour;

    public MainWindow()
    {
        Motion.Prewarm();
        InitializeComponent();
        ContentRendered += OnFirstContentRendered;
        ApplyLayout(LoadLayoutPref());                  // 新版（XMCL 風格）或舊版三欄
        Loc.LanguageChanged += UpdateLayoutBtn;
        var mainVm = new MainViewModel();
        DataContext = mainVm;
        ContentRendered += async (_, _) => await ShowFirstRunGuideAsync(mainVm);
        Loaded += async (_, _) => { try { await mainVm.AutoCheckUpdateAsync(); } catch { } };   // 啟動時背景檢查更新
        // 素材換皮：監看素材資料夾，圖片一變動畫面立刻更新；標誌有圖就顯示圖，沒有就顯示文字 IEML
        SkinManager.Instance.Start();
        SkinMotion.Attach(this);   // 視窗最小化時暫停動態圖／影片
        GameLog.Exited += info => Dispatcher.InvokeAsync(() => OnGameExitedAsync(info));   // 遊戲異常結束時詢問要不要分析原因
        SkinManager.Instance.Changed += ApplyLogo;
        ApplyLogo();
        LoadTheme();
        Plugins = new PluginManager(mainVm);
        Loaded += (_, _) => { Plugins.LoadAll(); Plugins.Emit("launcher.ready", null); };
        Loaded += (_, _) => Motion.Float(EmptyHint);
        SizeChanged += (_, _) => _refreshTour?.Invoke();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            if (_closeTour is not null) { _closeTour(); e.Handled = true; }
            else if (_modalClose is not null) { _modalClose(false); e.Handled = true; }
        };
        mainVm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.Status)) ToastForStatus(mainVm.Status); };
    }

    void OnFirstContentRendered(object? sender, EventArgs e)
    {
        ContentRendered -= OnFirstContentRendered;
        UpdateService.ConfirmStartup();
        if (!SystemParameters.ClientAreaAnimation)
        {
            MainRoot.Opacity = 1;
            return;
        }

        var leftPane = _classic ? ClassicLeftPane : SidebarRail;
        var paneRight = leftPane.TransformToAncestor(MainRoot).Transform(new Point(leftPane.ActualWidth, 0)).X;
        var width = MainRoot.ActualWidth;
        var height = MainRoot.ActualHeight;
        if (width <= paneRight || height <= 0)
        {
            MainRoot.Opacity = 1;
            return;
        }

        var startWidth = Math.Clamp(paneRight, 0, width);
        var clip = new RectangleGeometry(new Rect(0, 0, startWidth, height));
        MainRoot.Clip = clip;
        var rise = new TranslateTransform(0, 30);
        MainRoot.RenderTransform = rise;
        MainRoot.Opacity = 0;

        var fade = Motion.GetAnimation(0, 1, 220, Motion.Ease.CubicOut);
        fade.Completed += (_, _) => { MainRoot.BeginAnimation(OpacityProperty, null); MainRoot.Opacity = 1; };
        MainRoot.BeginAnimation(OpacityProperty, fade);
        rise.BeginAnimation(TranslateTransform.YProperty,
            Motion.GetAnimation(30, 0, 280, Motion.Ease.CubicOut));

        var expand = Motion.GetRectAnimation(
            new Rect(0, 0, startWidth, height),
            new Rect(0, 0, width, height),
            440,
            delayMs: 240);
        expand.Completed += (_, _) =>
        {
            MainRoot.Clip = null;
            MainRoot.RenderTransform = Transform.Identity;
        };
        clip.BeginAnimation(RectangleGeometry.RectProperty, expand);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(WindowProc);
    }

    IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WmGetMinMaxInfo) return IntPtr.Zero;

        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return IntPtr.Zero;

        var minMax = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        minMax.MaxPosition = new PointI
        {
            X = info.Work.Left - info.Monitor.Left,
            Y = info.Work.Top - info.Monitor.Top
        };
        minMax.MaxSize = new PointI
        {
            X = info.Work.Right - info.Work.Left,
            Y = info.Work.Bottom - info.Work.Top
        };
        Marshal.StructureToPtr(minMax, lParam, true);
        handled = true;
        return IntPtr.Zero;
    }

    const int WmGetMinMaxInfo = 0x0024;
    const uint MonitorDefaultToNearest = 2;

    [StructLayout(LayoutKind.Sequential)]
    struct PointI { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    struct MinMaxInfo
    {
        public PointI Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RectI { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo
    {
        public int Size;
        public RectI Monitor, Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    /// 重要的狀態訊息另外用提示條顯示（頁面蓋住左欄時看不到狀態文字）。
    void ToastForStatus(string s)
    {
        if (string.IsNullOrEmpty(s)) return;
        bool checkingUpdate = s == Loc.T("MainViewModel.011");
        bool upToDate = s == Loc.T("MainViewModel.012");
        bool updateFailed = s.StartsWith(Loc.T("MainViewModel.021"), StringComparison.Ordinal);
        if (checkingUpdate || upToDate) { ShowToast(s); return; }
        bool err = updateFailed || s.StartsWith(Loc.T("MainWindow.012")) || s.Contains(Loc.T("MainWindow.013"));
        bool ok = s.StartsWith(Loc.T("Common.075")) || s.StartsWith(Loc.T("MainWindow.014")) || s.StartsWith(Loc.T("MainWindow.015"));
        if (err || ok) ShowToast(s, err);
    }

    Action<bool>? _modalClose;

    /// 在視窗內顯示一個小對話框（取代彈出視窗）。build 收到的 close(結果) 讓內容自己關閉；Esc＝取消（false）。
    /// 已有對話框開著時，舊的會以 false 結束。回傳 Task 在關閉時完成。
    public Task<bool> ShowModal(string title, Func<Action<bool>, UIElement> build, double width = 420)
    {
        _modalClose?.Invoke(false);
        var tcs = new TaskCompletionSource<bool>();
        void Close(bool result)
        {
            if (tcs.Task.IsCompleted) return;
            if (_modalClose == (Action<bool>)Close) _modalClose = null;
            ModalLayer.Visibility = Visibility.Collapsed;
            ModalBody.Content = null;
            tcs.SetResult(result);
        }
        _modalClose = Close;
        ModalTitle.Text = title;
        ModalBox.Width = width;
        ModalBody.Content = build(Close);
        ModalLayer.Visibility = Visibility.Visible;
        Motion.FadeSlideIn(ModalBox, 0, 160);
        return tcs.Task;
    }

    /// 插件系統（沙盒）：掃描、啟停、授權、事件。
    public PluginManager Plugins { get; }

    int _toastId;
    public void ShowToast(string text, bool error = false)
    {
        int id = ++_toastId;
        ToastText.Text = text;
        ToastHost.BorderBrush = error ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0x5C, 0x6C))
                                      : (System.Windows.Media.Brush)FindResource("AccentBrush");
        ToastHost.Visibility = Visibility.Visible;
        Motion.Toast(ToastHost, error ? 4500 : 2200, () => { if (id == _toastId) ToastHost.Visibility = Visibility.Collapsed; });
    }

    protected override void OnClosed(EventArgs e)
    {
        try { Vm.Shutdown(); } catch { }
        base.OnClosed(e);
    }

    // ---------- 新版／舊版介面切換 ----------
    // 兩種版面共用同一批控制項：切換時把各個「群組」搬到另一套版面的空位裡，所以功能和綁定都不用重複。
    bool _classic;
    static string LayoutPrefPath => System.IO.Path.Combine(AppPaths.Root, "layout.txt");

    static bool LoadLayoutPref()
    {
        try { return System.IO.File.Exists(LayoutPrefPath) && System.IO.File.ReadAllText(LayoutPrefPath).Trim() == "classic"; } catch { return false; }
    }

    static void Detach(FrameworkElement e)
    {
        switch (e.Parent)
        {
            case Decorator d: d.Child = null; break;
            case Panel p: p.Children.Remove(e); break;
            case ContentControl c: c.Content = null; break;
        }
    }

    void ApplyLayout(bool classic, bool save = false)
    {
        _classic = classic;
        foreach (var g in new FrameworkElement[] { GBrand, GAvatar, GInstInfo, GAccount, GStatus, GLaunch, GInstBtns, GNav, GMusic, GCards })
            Detach(g);
        if (classic)
        {
            HBrandC.Child = GBrand; HAvatarC.Child = GAvatar; HInstInfoC.Child = GInstInfo; HAccountC.Child = GAccount;
            HStatusC.Child = GStatus; HLaunchC.Child = GLaunch; HInstBtnsC.Child = GInstBtns;
            HNavC.Child = GNav; HMusicC.Child = GMusic; HCardsC.Child = GCards;
        }
        else
        {
            HBrandN.Child = GBrand; HAvatarN.Child = GAvatar; HInstInfoN.Child = GInstInfo; HAccountN.Child = GAccount;
            HStatusN.Child = GStatus; HLaunchN.Child = GLaunch; HInstBtnsN.Child = GInstBtns;
            HNavN.Child = GNav; HMusicN.Child = GMusic; HCardsN.Child = GCards;
        }
        // 新版是固定寬度的橫列；舊版在左欄裡要撐滿寬度
        GAccount.Width = classic ? double.NaN : 200;
        GLaunch.Width = classic ? double.NaN : 260;
        GInstBtns.Width = classic ? double.NaN : 180;
        GInstBtns.Height = classic ? 40 : 36;
        Logo.HorizontalAlignment = LogoText.HorizontalAlignment = classic ? HorizontalAlignment.Left : HorizontalAlignment.Center;

        ShellNew.Visibility = classic ? Visibility.Collapsed : Visibility.Visible;
        ShellClassic.Visibility = classic ? Visibility.Visible : Visibility.Collapsed;

        // 疊層（對話框／提示條／功能頁）的欄位跟著版面走
        OverlayGrid.ColumnDefinitions.Clear();
        if (classic)
        {
            OverlayGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(311, GridUnitType.Star), MinWidth = 240 });
            OverlayGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(551, GridUnitType.Star) });
            OverlayGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(117, GridUnitType.Star), MinWidth = 96 });
        }
        else
        {
            OverlayGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
            OverlayGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        Grid.SetColumn(StageOverlay, classic ? 0 : 1);
        Grid.SetColumnSpan(StageOverlay, classic ? 2 : 1);
        Grid.SetColumnSpan(ModalLayer, classic ? 3 : 2);
        Grid.SetColumnSpan(ToastHost, classic ? 3 : 2);
        Grid.SetColumnSpan(TourLayer, classic ? 3 : 2);

        UpdateLayoutBtn();
        if (save) { try { System.IO.File.WriteAllText(LayoutPrefPath, classic ? "classic" : "xmcl"); } catch { } }
    }

    /// 按鈕上寫的是「按下去會變成哪一版」。
    void UpdateLayoutBtn() => LayoutBtn.Content = Loc.T(_classic ? "MainWindow.045" : "MainWindow.044");

    void Layout_Click(object sender, RoutedEventArgs e) => ApplyLayout(!_classic, save: true);

    // ---------- 自繪標題列（系統標題列已隱藏）----------
    void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Max_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        var max = WindowState == WindowState.Maximized;
        MaxGlyph.Text = max ? "\uE923" : "\uE922";   // 還原 / 最大化 圖示
        // 無邊框視窗最大化時，邊緣會超出螢幕一圈；補上同樣大小的內距讓內容不被切到
        Padding = max ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
    }

    /// 右欄「下載」「更多」：按下去彈出選單（選單項目的指令綁定到 MainViewModel）
    void OpenMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.ContextMenu is null) return;
        b.ContextMenu.DataContext = DataContext;
        b.ContextMenu.PlacementTarget = b;
        b.ContextMenu.Placement = PlacementMode.Left;
        b.ContextMenu.IsOpen = true;
    }

    // ---------- 快捷啟動卡片：拖拉 ----------
    CardItem? _dragCard;
    Point _dragStart, _cardStart;
    bool _dragging;
    int _zTop;

    MainViewModel Vm => (MainViewModel)DataContext;

    void CardsHost_SizeChanged(object sender, SizeChangedEventArgs e) => Vm.SetCardsArea(CardsHost.ActualWidth, CardsHost.ActualHeight);

    /// 啟動鍵旁的 ▾：列出目前實例記錄的伺服器，選一個就啟動並直接加入（只這一次）。
    void ServerMenu_Click(object sender, RoutedEventArgs e)
    {
        var btn = (Button)sender;
        var menu = new ContextMenu
        {
            PlacementTarget = btn, Placement = PlacementMode.Top,
            Background = (System.Windows.Media.Brush)FindResource("PanelBg"),
            BorderBrush = (System.Windows.Media.Brush)FindResource("LineBrush"),
            Foreground = (System.Windows.Media.Brush)FindResource("TextBrush")
        };
        var servers = Vm.SelectedInstance?.Servers ?? new();
        if (servers.Count == 0)
            menu.Items.Add(new MenuItem { Header = Loc.T("MainWindow.016"), IsEnabled = false });
        foreach (var s in servers)
        {
            var addr = s.Address;
            var label = string.IsNullOrWhiteSpace(s.Name) || s.Name == s.Address ? s.Address : $"{s.Name}　{s.Address}";
            var mi = new MenuItem { Header = label, Foreground = menu.Foreground };
            mi.Click += (_, _) => Vm.LaunchToServerCommand.Execute(addr);
            menu.Items.Add(mi);
        }
        menu.IsOpen = true;
    }

    void Card_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CardItem c } el)
            Motion.CardIn(el, Vm.Cards.IndexOf(c));
    }

    void Card_Down(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: CardItem c }) return;
        _dragCard = c; _dragging = false;
        c.Z = ++_zTop;                                  // 按下就拉到最上層
        _dragStart = e.GetPosition(CardsHost);          // 相對於固定不動的畫布，卡片移動時不會回授
        _cardStart = new Point(c.X, c.Y);
        (sender as UIElement)?.CaptureMouse();          // 拖快一點滑鼠離開拖曳區也不會斷
    }

    void Card_Move(object sender, MouseEventArgs e)
    {
        if (_dragCard is null || e.LeftButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(CardsHost);
        double dx = p.X - _dragStart.X, dy = p.Y - _dragStart.Y;
        if (!_dragging && Math.Abs(dx) < SystemParameters.MinimumHorizontalDragDistance
                       && Math.Abs(dy) < SystemParameters.MinimumVerticalDragDistance) return;
        _dragging = true;
        _dragCard.X = Math.Clamp(_cardStart.X + dx, 0, Math.Max(0, CardsHost.ActualWidth - MainViewModel.CardWidth));
        _dragCard.Y = Math.Clamp(_cardStart.Y + dy, 0, Math.Max(0, CardsHost.ActualHeight - MainViewModel.CardHeight));
    }

    async void Card_Up(object sender, MouseButtonEventArgs e)
    {
        var c = _dragCard; var moved = _dragging;
        _dragCard = null; _dragging = false;
        (sender as UIElement)?.ReleaseMouseCapture();
        if (c is null || !moved) return;                         // 啟動／設置改由卡片上的按鈕負責
        try { await Vm.SaveCardPositionAsync(c); } catch { }
    }

    TaskCompletionSource<(bool Saved, string? Server)>? _settingsTcs;

    /// 把實例設置頁嵌進覆蓋頁；按保存回傳 true，取消或按「← 返回」回傳 false（取消會還原修改）。
    public Task<(bool Saved, string? Server)> ShowInstanceSettingsPage(IEML.Core.Models.InstanceConfig inst, IReadOnlyList<IEML.Core.Models.Account> accounts)
    {
        _settingsTcs?.TrySetResult((false, null));
        var tcs = _settingsTcs = new TaskCompletionSource<(bool Saved, string? Server)>();
        _navKey = null;
        ShowStage(Loc.T("MainWindow.017") + inst.Name, Loc.T("MainWindow.018"));
        StageScroll.Visibility = Visibility.Collapsed;
        StageHost.Visibility = Visibility.Visible;
        InstanceSettingsPage? page = null;
        page = new InstanceSettingsPage(inst, accounts, new InstanceService(), ok =>
        {
            tcs.TrySetResult((ok, ok ? page!.LaunchServer : null));
            _navKey = null;
            int tok = ++_closeToken;
            Motion.FadeOut(StageOverlay, () => { if (tok != _closeToken) return; StageOverlay.Visibility = Visibility.Collapsed; StageHost.Content = null; });
        });
        StageHost.Content = page;
        return tcs.Task;
    }

    readonly Stack<(string Title, string Footer, UIElement Page)> _pageStack = new();
    TaskCompletionSource? _pageTcs;

    /// 在覆蓋頁裡顯示一個頁面（取代彈出視窗）。回傳的 Task 在整個覆蓋頁關閉（或被別的頁面取代）時完成。
    /// push＝true：疊在目前頁面上，按「← 返回」會回到上一頁；scroll＝true：頁面太高時整頁可捲動。
    public Task ShowPage(string title, string footer, UIElement page, bool push = false, bool scroll = false)
    {
        UIElement content = scroll ? new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = page } : page;
        if (push && StageHost.Visibility == Visibility.Visible && StageHost.Content is UIElement cur)
        {
            _pageStack.Push((StageTitle.Text, StageFooter.Text, cur));
            StageTitle.Text = title; StageFooter.Text = footer;
            StageHost.Content = content;
            Motion.FadeSlideIn(StageHost);
            return (_pageTcs ??= new()).Task;
        }
        ShowStage(title, footer);                 // 會結束上一個頁面的 Task、清掉返回堆疊
        _pageTcs = new();
        StageScroll.Visibility = Visibility.Collapsed;
        StageHost.Visibility = Visibility.Visible;
        StageHost.Content = content;
        return _pageTcs.Task;
    }

    // 右欄按鈕「再按一次就收回去」：記住目前覆蓋頁是哪個按鈕開的（覆蓋頁遮住左＋中欄，所以只有右欄按鈕能在頁面開著時被按到）
    string? _navKey;
    int _closeToken;

    /// 已經開著同一個按鈕的頁面 → 關掉並回傳 true（呼叫端直接 return）；否則記下這個按鈕並回傳 false。
    bool ToggleNav(string key)
    {
        if (StageOverlay.Visibility == Visibility.Visible && _navKey == key)
        {
            _pageStack.Clear();                       // 不管疊了幾層，一次全部收回
            StageBack_Click(this, new RoutedEventArgs());
            return true;
        }
        _navKey = key;
        return false;
    }

    /// 側邊欄「首頁」：關掉功能覆層，回到卡片首頁（清掉多層頁面的返回堆疊）。
    void Home_Click(object sender, RoutedEventArgs e)
    {
        if (StageOverlay.Visibility != Visibility.Visible) return;
        _pageStack.Clear();
        StageBack_Click(sender, e);
    }

    void StageBack_Click(object sender, RoutedEventArgs e)
    {
        if (StageHost.Content is InstanceSettingsPage p) { p.Discard(); _settingsTcs?.TrySetResult((false, null)); }
        else if (_pageStack.Count > 0)
        {
            var s = _pageStack.Pop();
            StageTitle.Text = s.Title; StageFooter.Text = s.Footer;
            StageHost.Content = s.Page;
            Motion.FadeSlideIn(StageHost);
            return;
        }
        _navKey = null;
        int tok = ++_closeToken;
        Motion.FadeOut(StageOverlay, () =>
        {
            if (tok != _closeToken) return;          // 淡出途中又開了別的頁面：不要把新頁面關掉
            StageOverlay.Visibility = Visibility.Collapsed;
            StageHost.Content = null;                // 觸發頁面的 Unloaded（取消事件訂閱、停計時器）
            _pageStack.Clear();
            _pageTcs?.TrySetResult(); _pageTcs = null;
        });
    }

    void AddStageAction(string title, string description, ICommand command)
    {
        var card = new Button
        {
            Margin = new Thickness(0, 0, 8, 8),
            Style = (Style)FindResource("GhostButton"),
            Command = command,
            Content = new StackPanel
            {
                Margin = new Thickness(10),
                Children =
                {
                    new TextBlock { Text = title, FontWeight = FontWeights.Bold, Foreground = (System.Windows.Media.Brush)FindResource("TextBrush") },
                    new TextBlock { Text = description, Foreground = (System.Windows.Media.Brush)FindResource("MutedBrush"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,4,0,0) }
                }
            }
        };
        StageActions.Children.Add(card);
    }

    void ShowStage(string title, string footer)
    {
        _closeToken++;                                // 取消還沒做完的淡出關閉
        StageActions.Children.Clear();
        _pageStack.Clear(); _pageTcs?.TrySetResult(); _pageTcs = null;
        StageHost.Content = null; StageHost.Visibility = Visibility.Collapsed; StageScroll.Visibility = Visibility.Visible;
        StageTitle.Text = title;
        StageFooter.Text = footer;
        StageOverlay.Visibility = Visibility.Visible;
        Motion.FadeSlideIn(StageOverlay);
    }

    /// 「更多」「P2P」這種按鈕清單頁：項目依序淡入。
    void StaggerActions() => Motion.Stagger(StageActions);

    void ApplyLogo()
    {
        Logo.Source = SkinManager.Instance.Get("logo");
        LogoText.Visibility = Logo.Source is null ? Visibility.Visible : Visibility.Collapsed;
    }

    /// 遊戲以非 0 代碼結束＝多半是崩潰：問一下要不要分析原因。
    async Task OnGameExitedAsync(GameLog.LaunchInfo info)
    {
        if (info.ExitCode is null or 0 || string.IsNullOrEmpty(info.GameDir)) return;
        if (!await Dialogs.ConfirmAsync(Loc.T("CrashAnalysis.001"), Loc.T("CrashAnalysis.008", info.ExitCode), Loc.T("CrashAnalysis.009"))) return;
        await ShowPage(Loc.T("CrashAnalysis.001"), Loc.T("CrashAnalysis.002"), new CrashPage(info.GameDir, info.StartedAt));
    }

    /// 「更多」裡的崩潰原因分析：分析目前選的實例最近一次崩潰。
    void OpenCrashAnalysis()
    {
        var inst = Vm.SelectedInstance;
        if (inst is null) { _ = Dialogs.InfoAsync(Loc.T("CrashAnalysis.001"), Loc.T("CrashAnalysis.101")); return; }
        var dir = new InstanceService().GetInstanceDir(inst.Id);
        _ = ShowPage(Loc.T("CrashAnalysis.001"), Loc.T("CrashAnalysis.002"), new CrashPage(dir), push: true);
    }

    void SettingsStage_Click(object sender, RoutedEventArgs e)
    {
        if (ToggleNav("settings")) return;
        ShowStage(Loc.T("MainWindow.005"), Loc.T("MainWindow.019"));
        StageActions.Children.Clear();
        StageActions.ItemWidth = double.NaN;
        StageActions.ItemHeight = double.NaN;

        var panel = new StackPanel { Margin = new Thickness(4) };
        panel.Children.Add(new GeneralSettingsPanel(Vm));   // 語言、CurseForge 金鑰、檢查更新
        panel.Children.Add(new GoogleDriveBackupPanel(Vm));
        var guideButton = new Button
        {
            Content = Loc.T("Onboarding.006"),
            Padding = new Thickness(12, 6, 12, 6),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 8, 0, 4)
        };
        guideButton.Click += async (_, _) => await ShowGettingStartedGuideAsync(Vm, markSeen: true);
        panel.Children.Add(guideButton);
        panel.Children.Add(new LocalInstanceBackupPanel(Vm));
        panel.Children.Add(new LauncherDiagnosticsPanel());
        panel.Children.Add(new TextBlock { Text = Loc.T("MainWindow.020"), FontSize = 16, FontWeight = FontWeights.Bold, Margin = new Thickness(0,0,0,12) });
        var editor = new ThemeEditor(_theme, () => ApplyTheme());
        panel.Children.Add(Dyn(new TextBlock { Text = Loc.T("MainWindow.021"), Margin = new Thickness(0,0,0,6) }, TextBlock.ForegroundProperty, "MutedBrush"));
        var swatches = new WrapPanel { Margin = new Thickness(0,0,0,12) };
        foreach (var c in new[] { "#00FFFF", "#7CFF6B", "#FFB020", "#FF5C8A", "#8B7CFF", "#FFFFFF" })
        {
            var swatch = new Border
            {
                Width = 36, Height = 36, Margin = new Thickness(0,0,8,8), CornerRadius = new CornerRadius(6),
                Background = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(c)),
                BorderThickness = new Thickness(1),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = c
            };
            swatch.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
            // 不用 Button：全域 ArtButton 樣式的範本會忽略 Background，六個色塊會全部變成同一個青色
            swatch.MouseLeftButtonUp += (_, _) => { _theme.Accent = c; editor.Refresh(); ApplyTheme(); };
            swatches.Children.Add(swatch);
        }
        panel.Children.Add(swatches);
        panel.Children.Add(Dyn(new TextBlock { Text = Loc.T("MainWindow.022"), FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,8) }, TextBlock.ForegroundProperty, "MutedBrush"));
        panel.Children.Add(editor);

        panel.Children.Add(new TextBlock { Text = Loc.T("ThemePack.001"), FontSize = 16, FontWeight = FontWeights.Bold, Margin = new Thickness(0,20,0,8) });
        panel.Children.Add(new ThemePackEditor(
            colors => { foreach (var kv in colors) _theme.Set(kv.Key, kv.Value); editor.Refresh(); ApplyTheme(); },
            () => ThemeSettings.Parts.ToDictionary(p => p.Key, p => _theme.Get(p.Key))));

        panel.Children.Add(new TextBlock { Text = Loc.T("MainWindow.023"), FontSize = 16, FontWeight = FontWeights.Bold, Margin = new Thickness(0,20,0,8) });
        panel.Children.Add(new SkinEditor());

        var actions = new WrapPanel { Margin = new Thickness(0,8,0,0) };
        actions.Children.Add(new Button { Content = Loc.T("Common.063"), Command = Vm.OpenAccountsCommand, Height = 36, Padding = new Thickness(12,4,12,4), Margin = new Thickness(0,0,8,8) });
        var resetButton = new Button { Content = Loc.T("MainWindow.024"), Height = 36, Padding = new Thickness(12,4,12,4) };
        resetButton.Click += (_, _) => { _theme.CopyFrom(new ThemeSettings()); editor.Refresh(); ApplyTheme(); };
        actions.Children.Add(resetButton);
        panel.Children.Add(actions);
        panel.Children.Add(Dyn(new TextBlock { Text = Loc.T("MainWindow.025", AppInfo.Version, AppInfo.Repo), Margin = new Thickness(0,12,0,0), TextWrapping = TextWrapping.Wrap }, TextBlock.ForegroundProperty, "MutedBrush"));

        StageActions.Children.Add(panel);
        StageOverlay.Visibility = Visibility.Visible;
    }

    /// 讓元素的屬性綁到主題資源（DynamicResource）：配色改變時會立刻重繪，不用重開。
    static T Dyn<T>(T el, DependencyProperty prop, string key) where T : FrameworkElement { el.SetResourceReference(prop, key); return el; }

    void DownloadStage_Click(object sender, RoutedEventArgs e)
    {
        if (ToggleNav("download")) return;
        ShowStage(Loc.T("Common.074"), Loc.T("MainWindow.026"));
        var control = new DownloadStageControl(new InstanceService(), Vm.SelectedInstance?.Id);
        control.InstanceCreated += () => _ = Vm.RefreshInstancesPublicAsync();
        control.Margin = new Thickness(0);
        StageScroll.Visibility = Visibility.Collapsed;
        StageHost.Visibility = Visibility.Visible;
        StageHost.Content = control;
    }

    void P2PStage_Click(object sender, RoutedEventArgs e)
    {
        if (ToggleNav("p2p")) return;
        ShowStage(Loc.T("Common.076"), Loc.T("MainWindow.027"));
        AddStageAction(Loc.T("Common.077"), Loc.T("Common.068"), Vm.OpenTerracottaCommand);
        AddStageAction(Loc.T("Common.069"), Loc.T("Common.070"), Vm.OpenRoomCommand);
        StaggerActions();
    }

    async Task ShowFirstRunGuideAsync(MainViewModel mainVm)
    {
        if (_firstRunGuideChecked) return;
        _firstRunGuideChecked = true;
        try
        {
            await mainVm.InitialLoad;
        }
        catch (Exception ex)
        {
            mainVm.Status = Loc.T("Onboarding.007", ex.Message);
            return;
        }
        if (mainVm.Instances.Count != 0 || mainVm.Accounts.Count != 0 || System.IO.File.Exists(OnboardingPath)) return;
        await ShowGettingStartedGuideAsync(mainVm, markSeen: true);
    }

    async Task ShowGettingStartedGuideAsync(MainViewModel mainVm, bool markSeen)
    {
        if (StageOverlay.Visibility == Visibility.Visible)
        {
            Home_Click(this, new RoutedEventArgs());
            if (SystemParameters.ClientAreaAnimation) await Task.Delay(Motion.PageOutMs + 60);
        }

        var steps = new[]
        {
            new GuideStep("Onboarding.011", "Onboarding.012", GAvatar),
            new GuideStep("Onboarding.013", "Onboarding.014", GInstBtns),
            new GuideStep("Onboarding.025", "Onboarding.026", mainVm.Cards.Count == 0 ? AddFirstCardButton : AddCardButton),
            new GuideStep("Onboarding.015", "Onboarding.016", GLaunch),
            new GuideStep("Onboarding.017", "Onboarding.018", GNav)
        };
        var step = 0;
        var action = GuideAction.Closed;
        while (step < steps.Length)
        {
            action = await ShowGuideStepAsync(steps[step], step, steps.Length);
            if (action == GuideAction.Back) step--;
            else if (action == GuideAction.Next) step++;
            else break;
        }

        if (markSeen)
        {
            try
            {
                System.IO.Directory.CreateDirectory(AppPaths.Root);
                System.IO.File.WriteAllText(OnboardingPath, "dismissed");
            }
            catch (Exception ex)
            {
                mainVm.Status = Loc.T("Onboarding.007", ex.Message);
            }
        }
        if (action == GuideAction.ManageAccounts) mainVm.OpenAccountsCommand.Execute(null);
        else if (action == GuideAction.CreateInstance) mainVm.AddInstanceCommand.Execute(null);
    }

    Task<GuideAction> ShowGuideStepAsync(GuideStep step, int index, int total)
    {
        var completion = new TaskCompletionSource<GuideAction>();
        TourLayer.Children.Clear();
        TourLayer.Visibility = Visibility.Visible;
        TourLayer.UpdateLayout();

        void Complete(GuideAction action)
        {
            _closeTour = null;
            _refreshTour = null;
            TourLayer.Visibility = Visibility.Collapsed;
            TourLayer.Children.Clear();
            completion.TrySetResult(action);
        }

        void Render()
        {
            var bounds = new Rect(0, 0, TourLayer.ActualWidth, TourLayer.ActualHeight);
            var focus = step.Target.TransformToVisual(TourLayer).TransformBounds(
                new Rect(0, 0, step.Target.ActualWidth, step.Target.ActualHeight));
            focus.Inflate(8, 8);
            focus.Intersect(bounds);

            var canvas = new Canvas();
            TourLayer.Children.Clear();
            TourLayer.Children.Add(canvas);

            var mask = new CombinedGeometry(
                GeometryCombineMode.Exclude,
                new RectangleGeometry(bounds),
                new RectangleGeometry(focus, 10, 10));
            var dimmer = new System.Windows.Shapes.Path
            {
                Data = mask,
                Fill = new SolidColorBrush(Color.FromArgb(0xA6, 0, 0, 0)),
                Width = bounds.Width,
                Height = bounds.Height,
                Stretch = Stretch.Fill
            };
            canvas.Children.Add(dimmer);

            var frame = new Border
            {
                Width = focus.Width,
                Height = focus.Height,
                Background = Brushes.Transparent,
                BorderBrush = (System.Windows.Media.Brush)FindResource("AccentBrush"),
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(10),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 0, Opacity = 0.6 }
            };
            Canvas.SetLeft(frame, focus.Left);
            Canvas.SetTop(frame, focus.Top);
            Panel.SetZIndex(frame, 1);
            canvas.Children.Add(frame);

            var panel = new StackPanel();
            panel.Children.Add(new TextBlock
            {
                Text = Loc.T("Onboarding.008", index + 1, total),
                Foreground = (System.Windows.Media.Brush)FindResource("MutedBrush"),
                Margin = new Thickness(0, 0, 0, 8)
            });
            panel.Children.Add(new ProgressBar
            {
                Minimum = 0,
                Maximum = total,
                Value = index + 1,
                Height = 4,
                Foreground = (System.Windows.Media.Brush)FindResource("AccentBrush"),
                Margin = new Thickness(0, 0, 0, 18)
            });
            panel.Children.Add(new TextBlock
            {
                Text = Loc.T(step.TitleKey),
                FontSize = 19,
                FontWeight = FontWeights.SemiBold,
                Foreground = (System.Windows.Media.Brush)FindResource("TextBrush"),
                Margin = new Thickness(0, 0, 0, 10)
            });
            panel.Children.Add(new TextBlock
            {
                Text = Loc.T(step.BodyKey),
                TextWrapping = TextWrapping.Wrap,
                FontSize = 14,
                LineHeight = 23,
                Foreground = (System.Windows.Media.Brush)FindResource("TextBrush")
            });

            var buttons = new List<Button>();
            void AddButton(string key, GuideAction result, bool primary = false)
            {
                var button = new Button
                {
                    Content = Loc.T(key),
                    MinWidth = 84,
                    Height = 34,
                    Padding = new Thickness(14, 0, 14, 0),
                    Margin = new Thickness(8, 0, 0, 0)
                };
                if (!primary) button.Style = (Style)FindResource("GhostButton");
                button.Click += (_, _) => Complete(result);
                buttons.Add(button);
            }

            if (index < total - 1)
            {
                AddButton("Onboarding.023", GuideAction.Next, primary: true);
                AddButton("Onboarding.021", GuideAction.Skip);
            }
            else
            {
                AddButton("Onboarding.024", GuideAction.Finish, primary: true);
                AddButton("Onboarding.020", GuideAction.CreateInstance);
                AddButton("Onboarding.019", GuideAction.ManageAccounts);
            }

            var actions = new DockPanel { Margin = new Thickness(0, 22, 0, 0) };
            if (index > 0)
            {
                var back = new Button
                {
                    Content = Loc.T("Onboarding.022"),
                    MinWidth = 84,
                    Height = 34,
                    Padding = new Thickness(14, 0, 14, 0)
                };
                back.Style = (Style)FindResource("GhostButton");
                back.Click += (_, _) => Complete(GuideAction.Back);
                DockPanel.SetDock(back, Dock.Left);
                actions.Children.Add(back);
            }
            var buttonRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            foreach (var button in buttons.AsEnumerable().Reverse()) buttonRow.Children.Add(button);
            actions.Children.Add(buttonRow);
            panel.Children.Add(actions);

            var calloutWidth = Math.Min(420, bounds.Width - 32);
            var callout = new Border
            {
                Width = calloutWidth,
                Padding = new Thickness(16),
                CornerRadius = new CornerRadius(10),
                Background = (System.Windows.Media.Brush)FindResource("PanelBg"),
                BorderBrush = (System.Windows.Media.Brush)FindResource("AccentBrush"),
                BorderThickness = new Thickness(1),
                Child = panel
            };
            callout.Measure(new Size(calloutWidth, bounds.Height - 32));
            var left = focus.Right + 18;
            if (left + calloutWidth > bounds.Width - 16) left = focus.Left - calloutWidth - 18;
            if (left < 16) left = Math.Clamp((bounds.Width - calloutWidth) / 2, 16, bounds.Width - calloutWidth - 16);
            var top = Math.Clamp(focus.Top, 16, Math.Max(16, bounds.Height - callout.DesiredSize.Height - 16));
            Canvas.SetLeft(callout, left);
            Canvas.SetTop(callout, top);
            Panel.SetZIndex(callout, 2);
            canvas.Children.Add(callout);
            TourLayer.Focus();
        }

        _closeTour = () => Complete(GuideAction.Closed);
        _refreshTour = Render;
        Render();
        return completion.Task;
    }

    static string OnboardingPath => System.IO.Path.Combine(AppPaths.Root, "onboarding-dismissed.txt");

    void MoreStage_Click(object sender, RoutedEventArgs e)
    {
        if (ToggleNav("more")) return;
        ShowStage(Loc.T("MainWindow.028"), Loc.T("MainWindow.029"));
        // 固定 2 欄 × 3 列，順序固定，不隨視窗大小跑位；最後一格預留
        // 內建 7 項 ＋ 使用者核准過的插件釘選入口（每格都會標明來源插件）
        var pins = Plugins.ResolvePins().Visible;
        int rows = Math.Max(4, (8 + pins.Count + 2) / 2);
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Rows = rows, Height = rows * 84, VerticalAlignment = VerticalAlignment.Top };
        void Add(string t, string d, ICommand cmd)
        {
            var b = new Button
            {
                Margin = new Thickness(0, 0, 8, 8), Style = (Style)FindResource("GhostButton"), Command = cmd,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = new StackPanel
                {
                    Margin = new Thickness(10), VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock { Text = t, FontWeight = FontWeights.Bold, Foreground = (System.Windows.Media.Brush)FindResource("TextBrush") },
                        new TextBlock { Text = d, Foreground = (System.Windows.Media.Brush)FindResource("MutedBrush"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,4,0,0) }
                    }
                }
            };
            grid.Children.Add(b);
        }
        Add(Loc.T("Common.060"), Loc.T("Common.061"), Vm.OpenServersCommand);
        Add(Loc.T("Common.062"), Loc.T("MainWindow.030"), Vm.OpenLogCommand);
        Add(Loc.T("CrashAnalysis.001"), Loc.T("CrashAnalysis.002"), new CommunityToolkit.Mvvm.Input.RelayCommand(OpenCrashAnalysis));
        Add(Loc.T("Common.066"), Loc.T("Common.067"), Vm.OpenSeedMapCommand);
        Add(Loc.T("Common.037"), Loc.T("Common.038"), Vm.OpenMapsCommand);
        Add(Loc.T("Common.063"), Loc.T("Common.064"), Vm.OpenAccountsCommand);
        Add(Loc.T("Common.078"), Loc.T("MainWindow.031"),
            new CommunityToolkit.Mvvm.Input.RelayCommand(() =>
                ShowPage(Loc.T("Common.078"), Loc.T("MainWindow.032"), new RoguelikePage(Vm.SelectedAccount), push: true)));
        Add(Loc.T("Common.079"), Loc.T("MainWindow.033"),
            new CommunityToolkit.Mvvm.Input.RelayCommand(() =>
                ShowPage(Loc.T("Common.079"), Loc.T("MainWindow.034"), new PluginsPage(Plugins), push: true)));
        foreach (var pin in pins)
        {
            var captured = pin;
            Add((pin.Icon.Length > 0 ? pin.Icon + " " : "") + pin.Label, Loc.T("MainWindow.035", pin.PluginName),
                new CommunityToolkit.Mvvm.Input.RelayCommand(() => Plugins.OpenPin(captured)));
        }
        StageScroll.Visibility = Visibility.Collapsed;
        StageHost.Visibility = Visibility.Visible;
        StageHost.Content = rows > 4
            ? new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = grid }
            : grid;
        Motion.Stagger(grid);
    }

    void MusicStage_Click(object sender, RoutedEventArgs e)
    {
        if (ToggleNav("music")) return;
        ShowStage(Loc.T("Common.080"), Loc.T("MainWindow.036"));
        StageActions.Children.Clear();
        var panel = new StackPanel { Margin = new Thickness(4) };
        panel.Children.Add(new TextBlock { Text = Vm.MusicTitle, FontSize = 15, FontWeight = FontWeights.Bold, Margin = new Thickness(0,0,0,12) });
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0,0,0,12) };
        controls.Children.Add(new Button { Content = "⏮", Width = 44, Height = 36, Command = Vm.PrevMusicCommand, Margin = new Thickness(0,0,6,0) });
        controls.Children.Add(new Button { Content = "▶", Width = 44, Height = 36, Command = Vm.PlayMusicCommand, Margin = new Thickness(0,0,6,0) });
        controls.Children.Add(new Button { Content = "⏸", Width = 44, Height = 36, Command = Vm.PauseMusicCommand, Margin = new Thickness(0,0,6,0) });
        controls.Children.Add(new Button { Content = "⏭", Width = 44, Height = 36, Command = Vm.NextMusicCommand });
        panel.Children.Add(controls);
        panel.Children.Add(new Slider { Minimum = 0, Maximum = 1, Value = Vm.MusicVolume, Margin = new Thickness(0,0,0,12) });
        panel.Children.Add(new Button { Content = Loc.T("MainWindow.037"), Command = Vm.AddMusicFolderCommand, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(12,6,12,6) });
        StageActions.ItemWidth = double.NaN;
        StageActions.ItemHeight = double.NaN;
        StageActions.Children.Add(panel);
        StageOverlay.Visibility = Visibility.Visible;
    }
}

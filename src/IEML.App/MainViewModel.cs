using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IEML.Core.Contracts;
using IEML.Core.Models;
using IEML.Core.Services;
namespace IEML.App;

/// A quick-launch card on the main screen: one instance + one specific account.
public partial class CardItem : ObservableObject
{
    public Guid InstanceId { get; init; }
    public Guid CardId { get; init; }
    public string InstanceName { get; init; } = "";
    public string AccountName { get; init; } = "";
    public ICommand LaunchCommand { get; init; } = null!;
    public ICommand SettingsCommand { get; init; } = null!;
    public string Initial => string.IsNullOrEmpty(AccountName) ? "?" : AccountName[..1].ToUpperInvariant();
    /// 在卡片畫布上的位置（拖拉時即時更新）
    [ObservableProperty] double x;
    [ObservableProperty] double y;
    /// 重疊時的前後順序（按下卡片就拉到最上層，只影響畫面，不存檔）
    [ObservableProperty] int z;
}

public partial class MainViewModel : ObservableObject
{
    readonly IInstanceService _instances = new InstanceService();
    readonly IAccountService _accounts = new AccountService();
    readonly ILaunchService _launcher;
    readonly MusicService _music = new();
    readonly EasyTierService _easyTier = new();
    readonly TerracottaService _terracotta = new();

    public ObservableCollection<InstanceConfig> Instances { get; } = new();
    public ObservableCollection<Account> Accounts { get; } = new();
    public ObservableCollection<CardItem> Cards { get; } = new();
    public Task InitialLoad { get; }
    [ObservableProperty] InstanceConfig? selectedInstance;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(AvatarInitial))] Account? selectedAccount;
    [ObservableProperty] string status = Loc.T("MainViewModel.001");
    [ObservableProperty] double progressPercent;
    [ObservableProperty] bool isBusy;
    [ObservableProperty] string musicTitle = Loc.T("MainViewModel.002");
    [ObservableProperty] double musicVolume = 0.7;
    [ObservableProperty] string? avatarUrl;

    static readonly string LastInstanceFile = Path.Combine(AppPaths.Root, "last-instance.txt");
    bool _firstRefresh = true;

    static Guid? LoadLastInstanceId()
    {
        try { if (File.Exists(LastInstanceFile) && Guid.TryParse(File.ReadAllText(LastInstanceFile).Trim(), out var g)) return g; } catch { }
        return null;
    }

    static void SaveLastInstanceId(Guid id)
    {
        try { File.WriteAllText(LastInstanceFile, id.ToString()); } catch { }
    }

    public string AvatarInitial => string.IsNullOrEmpty(SelectedAccount?.Name) ? "?" : SelectedAccount!.Name[..1].ToUpperInvariant();

    public MainViewModel()
    {
        _launcher = new LaunchService(_instances, _accounts);
        _music.Changed += () => Application.Current.Dispatcher.Invoke(() =>
            MusicTitle = _music.Current?.Title ?? Loc.T("MainViewModel.003", _music.Playlist.Count));
        InitialLoad = RefreshAsync();
    }
    // ---------- 快捷啟動卡片：自由拖拉擺放 ----------
    public const double CardWidth = 210, CardHeight = 104;
    double _cardsW, _cardsH;

    /// 畫布大小改變時由視窗通知；把跑出畫面的卡片拉回來（只改畫面，不改已存的位置）
    public void SetCardsArea(double w, double h) { _cardsW = w; _cardsH = h; ClampCards(); }

    void ClampCards()
    {
        if (_cardsW <= 0 || _cardsH <= 0) return;
        foreach (var c in Cards)
        {
            c.X = Math.Clamp(c.X, 0, Math.Max(0, _cardsW - CardWidth));
            c.Y = Math.Clamp(c.Y, 0, Math.Max(0, _cardsH - CardHeight));
        }
    }

    public async Task SaveCardPositionAsync(CardItem c)
    {
        var inst = Instances.FirstOrDefault(i => i.Id == c.InstanceId);
        var q = inst?.QuickCards.FirstOrDefault(x => x.Id == c.CardId);
        if (inst is null || q is null) return;
        q.X = c.X; q.Y = c.Y;
        await _instances.SaveAsync(inst);
    }

    /// 「整齊排列」：照目前的閱讀順序（由上到下、由左到右）排成整齊的格子，並把位置存起來。
    [RelayCommand] async Task ArrangeCards()
    {
        if (Cards.Count == 0) return;
        const double gap = 12, pad = 12;
        double w = _cardsW > 0 ? _cardsW : 700;
        int cols = Math.Max(1, (int)Math.Floor((w - pad * 2 + gap) / (CardWidth + gap)));
        double rowH = CardHeight / 2;
        var ordered = Cards.OrderBy(c => Math.Round(c.Y / rowH)).ThenBy(c => c.X).ToList();
        for (int i = 0; i < ordered.Count; i++)
        {
            ordered[i].X = pad + (i % cols) * (CardWidth + gap);
            ordered[i].Y = pad + (i / cols) * (CardHeight + gap);
        }
        foreach (var grp in ordered.GroupBy(c => c.InstanceId))
        {
            var inst = Instances.FirstOrDefault(i => i.Id == grp.Key);
            if (inst is null) continue;
            foreach (var c in grp)
            {
                var q = inst.QuickCards.FirstOrDefault(x => x.Id == c.CardId);
                if (q != null) { q.X = c.X; q.Y = c.Y; }
            }
            await _instances.SaveAsync(inst);
        }
    }

    [RelayCommand] async Task ResetCardLayout()
    {
        foreach (var i in Instances)
        {
            bool changed = false;
            foreach (var q in i.QuickCards)
                if (q.X != null || q.Y != null) { q.X = null; q.Y = null; changed = true; }
            if (changed) await _instances.SaveAsync(i);
        }
        await RefreshAsync();
    }

    partial void OnMusicVolumeChanged(double value) => _music.Volume = (float)value;

    /// 給設置頁（實例目錄變更後重新掃描實例清單）。
    public Task RefreshInstancesPublicAsync() => RefreshAsync();

    async Task RefreshAsync()
    {
        var keep = SelectedInstance?.Id;
        Instances.Clear(); Accounts.Clear(); Cards.Clear();
        foreach (var a in await _accounts.ListAsync()) Accounts.Add(a);
        int n = 0;
        foreach (var i in await _instances.ListAsync())
        {
            Instances.Add(i);
            foreach (var c in i.QuickCards)
            {
                var acc = Accounts.FirstOrDefault(a => a.Id == c.AccountId);
                if (acc is null) continue;
                var (iid, aid) = (i.Id, acc.Id);
                int k = n++;
                Cards.Add(new CardItem
                {
                    InstanceId = i.Id, CardId = c.Id, InstanceName = i.Name, AccountName = acc.Name,
                    LaunchCommand = new AsyncRelayCommand(() => RunLaunch(iid, aid)),
                    SettingsCommand = new AsyncRelayCommand(() => OpenSettingsFor(iid)),
                    // 還沒擺過：預設照草圖——上排兩張（右邊略低）、第三張置中在下，之後的往下排
                    X = c.X ?? (k == 1 ? 268 : k == 2 ? 146 : 24),
                    Y = c.Y ?? (k == 0 ? 30 : k == 1 ? 44 : k == 2 ? 190 : 60 + k * 14)
                });
            }
        }
        Guid? restore = _firstRefresh ? LoadLastInstanceId() : null;
        _firstRefresh = false;
        SelectedInstance = Instances.FirstOrDefault(i => i.Id == keep)
            ?? Instances.FirstOrDefault(i => restore is { } r && i.Id == r)
            ?? Instances.FirstOrDefault();
        ClampCards();
    }

    // 使用者「目前選的帳號」：換實例時以它為準（不被新實例舊的綁定蓋掉），重新整理清單時也靠它還原
    Guid? _currentAccountId;

    partial void OnSelectedInstanceChanged(InstanceConfig? value)
    {
        if (value is not null) SaveLastInstanceId(value.Id);
        if (value is null) { SelectedAccount = null; return; }
        var wanted = _currentAccountId is { } cur ? Accounts.FirstOrDefault(a => a.Id == cur) : null;
        // 還沒選過帳號（剛開啟）才退回該實例原本綁的帳號，再不行用第一個
        wanted ??= Accounts.FirstOrDefault(a => a.Id == value.AccountId) ?? Accounts.FirstOrDefault();
        SelectedAccount = wanted; // 變更時 OnSelectedAccountChanged 會把它綁到新實例
    }

    partial void OnSelectedAccountChanged(Account? value)
    {
        if (value is not null) _currentAccountId = value.Id; // 清單重新整理造成的 null 不算使用者的選擇
        // 正版帳號用皮膚頭像（第三方服務 mc-heads.net）；離線帳號沒有，介面會顯示預設圖
        AvatarUrl = value is { Type: AccountType.Microsoft, Uuid.Length: > 0 } ? $"https://mc-heads.net/avatar/{value.Uuid}/128" : null;
        if (value is null || SelectedInstance is null || SelectedInstance.AccountId == value.Id) return;
        _ = _instances.BindAccountAsync(SelectedInstance.Id, value.Id);
        SelectedInstance.AccountId = value.Id;
    }

    [RelayCommand] async Task AddInstance()
    {
        if (Application.Current.MainWindow is not MainWindow mw) return;
        NewInstancePanel? panel = null;
        var name = Loc.T("MainViewModel.004", Instances.Count + 1);
        if (!await mw.ShowModal(Loc.T("Common.047"), close => panel = new NewInstancePanel(name, close), 380) || panel is null) return;
        InstanceRoots.SetActive(panel.RootPath);   // 新實例建立在選的目錄（並記住，下次預設用它）
        await _instances.CreateAsync(new InstanceConfig { Name = panel.InstanceName, McVersion = panel.McVersion, Loader = panel.Loader });
        await RefreshAsync();
    }

    [RelayCommand] async Task DeleteInstance()
    {
        if (SelectedInstance is null) return;
        if (!await Dialogs.ConfirmAsync(Loc.T("Common.048"), Loc.T("MainViewModel.005", SelectedInstance.Name), Loc.T("Common.007"))) return;
        if (SelectedInstance is null) return;
        await _instances.DeleteAsync(SelectedInstance.Id);
        SelectedInstance = null;
        await RefreshAsync();
    }

    [RelayCommand] async Task DeleteAccount()
    {
        if (SelectedAccount is null) return;
        if (!await Dialogs.ConfirmAsync(Loc.T("Common.005"), Loc.T("Common.006", SelectedAccount.Name), Loc.T("Common.007"))) return;
        if (SelectedAccount is null) return;
        await _accounts.RemoveAsync(SelectedAccount.Id);
        await RefreshAsync();
    }

    [RelayCommand] async Task OpenContent()
    {
        await ShowPage(Loc.T("MainViewModel.006"), Loc.T("MainViewModel.007"), new ContentView(SelectedInstance, new ModrinthService(_instances)));
        await RefreshAsync();
    }

    /// 在主畫面的覆蓋頁顯示頁面（取代彈出視窗）；回傳的 Task 在頁面關閉時完成。
    static Task ShowPage(string title, string footer, System.Windows.UIElement page, bool scroll = false) =>
        (Application.Current.MainWindow as MainWindow)?.ShowPage(title, footer, page, scroll: scroll) ?? Task.CompletedTask;

    [RelayCommand] Task OpenServers() =>
        ShowPage(Loc.T("Common.060"), Loc.T("Common.061"), new ServerPage());

    [RelayCommand] Task OpenLog() =>
        ShowPage(Loc.T("Common.062"), Loc.T("MainViewModel.008"), new LogPage());

    [RelayCommand] async Task OpenCurseForge()
    {
        await ShowPage(Loc.T("MainViewModel.009"), Loc.T("MainViewModel.010"), new CurseForgePage(_instances, SelectedInstance));
        await RefreshAsync();
    }


    // ---------- 自動更新 ----------
    [RelayCommand] Task CheckUpdate() => RunUpdateCheckAsync(manual: true);

    /// 啟動時呼叫：有開啟自動檢查、且距離上次檢查超過 12 小時才會去問 GitHub。
    public Task AutoCheckUpdateAsync() =>
        UpdateSettings.AutoCheck && DateTime.UtcNow - UpdateSettings.LastCheckUtc > TimeSpan.FromHours(12)
            ? RunUpdateCheckAsync(manual: false) : Task.CompletedTask;

    async Task RunUpdateCheckAsync(bool manual)
    {
        try
        {
            if (manual) Status = Loc.T("MainViewModel.011");
            var up = await UpdateService.CheckAsync(AppInfo.Version);
            UpdateSettings.MarkChecked();
            if (up is null) { Status = manual ? Loc.T("MainViewModel.012") : Loc.T("MainViewModel.001"); return; }
            if (!manual && UpdateSettings.SkipTag == up.Tag) return;

            var notes = up.Notes.Length > 500 ? up.Notes[..500] + "…" : up.Notes;
            var ans = await Dialogs.ChoiceAsync(Loc.T("MainViewModel.013"),
                Loc.T("MainViewModel.014", up.Tag, AppInfo.Version, notes) +
                Loc.T("MainViewModel.015", (UpdateService.SignatureEnabled ? Loc.T("MainViewModel.031") : "")),
                Loc.T("MainViewModel.016"), Loc.T("MainViewModel.017"), Loc.T("MainViewModel.018"));
            if (ans == 2) { UpdateSettings.SkipTag = up.Tag; return; }
            if (ans != 0) return;

            IsBusy = true; Status = Loc.T("MainViewModel.019"); ProgressPercent = 0;
            var dir = await UpdateService.DownloadAndVerifyAsync(up, new Progress<double>(p => ProgressPercent = p));
            Status = Loc.T("MainViewModel.020");
            UpdateService.ApplyAndRestart(dir);
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            GameLog.Append(Loc.T("MainViewModel.021") + ex.Message);
            if (manual) Status = Loc.T("MainViewModel.021") + ex.Message;
        }
        finally { IsBusy = false; }
    }

    [RelayCommand] Task OpenMaps()
    {
        if (SelectedInstance is null) { Status = Loc.T("MainViewModel.022"); return Task.CompletedTask; }
        return ShowPage(Loc.T("Common.037"), Loc.T("Common.038"), new MapsPage(_instances, SelectedInstance));
    }

    [RelayCommand] async Task OpenAccounts()
    {
        await ShowPage(Loc.T("Common.063"), Loc.T("Common.064"), new AccountPage(_accounts));
        await RefreshAsync();
    }

    [RelayCommand] async Task OpenLauncherSettings()
    {
        await ShowPage(Loc.T("Common.065"), Loc.T("MainViewModel.023"), new LauncherSettingsPage(this));   // 頁面自己有 ScrollViewer，不要再包一層（雙層會吃掉滾輪）
        await RefreshAsync();
    }

    [RelayCommand] Task OpenInstancePicker() =>
        (Application.Current.MainWindow as MainWindow)?.ShowModal(Loc.T("MainViewModel.024"), close => new InstancePickerPanel(this, close), 420) ?? Task.CompletedTask;

    [RelayCommand] Task OpenSeedMap() =>
        ShowPage(Loc.T("Common.066"), Loc.T("Common.067"), new SeedMapPage(SelectedInstance));

    [RelayCommand] Task OpenTerracotta() =>
        ShowPage(Loc.T("MainViewModel.025"), Loc.T("Common.068"), new TerracottaPage(_terracotta));   // 同上

    /// 啟動器關閉時結束陶瓦行程
    public void Shutdown() => _terracotta.StopBlocking();

    [RelayCommand] Task OpenRoom() =>
        ShowPage(Loc.T("Common.069"), Loc.T("Common.070"), new RoomPage(_easyTier));   // 同上

    [RelayCommand] void AddMusicFolder()
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog();
        if (dlg.ShowDialog() == true) _music.AddFolder(dlg.FolderName);
    }
    [RelayCommand] void PlayMusic() => _music.Play();
    [RelayCommand] void PauseMusic() => _music.Pause();
    [RelayCommand] void NextMusic() => _music.Next();
    [RelayCommand] void PrevMusic() => _music.Previous();

    [RelayCommand] async Task AddMicrosoftAccount()
    {
        try
        {
            Status = Loc.T("Common.002");
            var acc = await _accounts.AddMicrosoftAsync();
            await RefreshAsync();
            Status = Loc.T("Common.003", acc.Name);
        }
        catch (Exception ex) { Status = Loc.T("Common.004") + ex.Message; }
    }

    [RelayCommand] async Task AddOfflineAccount()
    {
        await _accounts.AddOfflineAsync($"Player{Accounts.Count + 1}");
        await RefreshAsync();
    }

    [RelayCommand] Task OpenSettings()
    {
        if (SelectedInstance is null) { Status = Loc.T("MainViewModel.026"); return Task.CompletedTask; }
        return OpenSettingsFor(SelectedInstance.Id);
    }

    async Task OpenSettingsFor(Guid instanceId)
    {
        var inst = Instances.FirstOrDefault(i => i.Id == instanceId);
        if (inst is null) return;
        if (Application.Current.MainWindow is not MainWindow mw) return;
        var (saved, server) = await mw.ShowInstanceSettingsPage(inst, Accounts.ToList());
        if (saved) await _instances.SaveAsync(inst);
        await RefreshAsync();
        if (saved && server is not null) await RunLaunch(inst.Id, SelectedAccount?.Id, server);   // 伺服器分頁的「啟動並加入」
    }

    /// 給插件系統（token.read 權限）用：目前選的正版帳號的存取權杖；離線帳號、失敗或逾時回傳 null。
    /// 在背景執行緒取得、最多等 10 秒（若剛好需要互動登入，視窗可能要等逾時後才出現——原型的限制）。
    public string? GetSelectedAccountToken()
    {
        var acc = SelectedAccount;
        if (acc is null || acc.Type != AccountType.Microsoft) return null;
        var task = Task.Run(() => _accounts.GetSessionAsync(acc.Id));
        return task.Wait(TimeSpan.FromSeconds(10)) ? task.Result.AccessToken : null;
    }

    /// 啟動鍵旁 ▾ 選的伺服器：啟動並直接加入（只這一次，不改設定）。
    [RelayCommand] Task LaunchToServer(string address) =>
        SelectedInstance is null || string.IsNullOrWhiteSpace(address)
            ? Task.CompletedTask : RunLaunch(SelectedInstance.Id, SelectedAccount?.Id, address);

    /// 用目前選的帳號為目前實例新增一張快捷卡片（位置由預設排列決定，之後可拖動）。
    [RelayCommand] async Task AddCard()
    {
        var inst = SelectedInstance;
        if (inst is null) { Status = Loc.T("MainViewModel.026"); return; }
        var acc = SelectedAccount ?? Accounts.FirstOrDefault();
        if (acc is null) { Status = Loc.T("MainViewModel.027"); return; }
        inst.QuickCards.Add(new QuickLaunchCard { AccountId = acc.Id });
        await _instances.SaveAsync(inst);
        await RefreshAsync();
        Status = Loc.T("MainViewModel.028", acc.DisplayName);
    }

    [RelayCommand] Task Launch() =>
        SelectedInstance is null ? Task.CompletedTask : RunLaunch(SelectedInstance.Id, SelectedAccount?.Id); // 以畫面上目前選的帳號啟動，不依賴磁碟上的綁定

    async Task RunLaunch(Guid instanceId, Guid? accountOverride, string? server = null)
    {
        if (IsBusy) { Status = Loc.T("MainViewModel.029"); return; }
        // 插件事件：只給名稱、版本、載入器（有 hooks 權限且訂閱了的插件才會收到）
        if (Instances.FirstOrDefault(i => i.Id == instanceId) is { } launching)
            (Application.Current.MainWindow as MainWindow)?.Plugins.Emit("instance.launch", new System.Text.Json.Nodes.JsonObject
            { ["name"] = launching.Name, ["mcVersion"] = launching.McVersion, ["loader"] = launching.Loader.ToString() });
        IsBusy = true; ProgressPercent = 0;
        try
        {
            var prog = new Progress<(string Stage, double Percent)>(p =>
            { Status = $"{p.Stage} {p.Percent:0}%"; ProgressPercent = Math.Clamp(p.Percent, 0, 100); });
            var pid = await _launcher.LaunchAsync(instanceId, prog, default, accountOverride, server);
            Status = Loc.T("MainViewModel.030", pid);
        }
        catch (Exception ex) { Status = Loc.T("Common.071") + ex.Message; }
        finally { IsBusy = false; ProgressPercent = 0; }
    }
}

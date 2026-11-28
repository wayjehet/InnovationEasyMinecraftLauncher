using System.Windows;
using System.Windows.Controls;
using IEML.Core.Contracts;
using IEML.Core.Models;
using IEML.Core.Services;
namespace IEML.App;

public record StructItem(string Display, string Key);

public partial class SeedMapPage : UserControl
{
    readonly ISeedMapService _svc = new SeedMapService();
    readonly List<StructureHit> _hits = new();

    public SeedMapPage(InstanceConfig? inst)
    {
        InitializeComponent();
        StructBox.ItemsSource = SeedMapService.StructureTypes.Select(t => new StructItem(t.Display, t.Key)).ToList();
        StructBox.SelectedIndex = 0;
        VersionBox.Text = inst?.McVersion ?? "";
        Loaded += (_, _) =>
        {
            if (!SeedMapService.IsAvailable())
                StatusText.Text = Loc.T("SeedMapPage.010");
        };
    }

    bool ReadInputs(out long seed, out int cx, out int cz, out int r)
    {
        seed = 0; cx = cz = r = 0;
        if (string.IsNullOrWhiteSpace(VersionBox.Text)) { StatusText.Text = Loc.T("SeedMapPage.011"); return false; }
        if (!int.TryParse(CxBox.Text, out cx) || !int.TryParse(CzBox.Text, out cz)) { StatusText.Text = Loc.T("SeedMapPage.012"); return false; }
        if (!int.TryParse(RadiusBox.Text, out r) || r < 16 || r > 20000) { StatusText.Text = Loc.T("SeedMapPage.013"); return false; }
        seed = SeedMapService.ParseSeed(SeedBox.Text);
        return true;
    }

    async void Find_Click(object s, RoutedEventArgs e)
    {
        if (!ReadInputs(out var seed, out var cx, out var cz, out var r)) return;
        if (StructBox.SelectedItem is not StructItem sel) return;
        string key = sel.Key, display = sel.Display, mc = VersionBox.Text.Trim();
        StatusText.Text = Loc.T("Common.024");
        try
        {
            // 大範圍可能要算一陣子，放到背景執行緒避免卡住介面
            var hits = await Task.Run(() => _svc.FindStructures(seed, mc, key, cx, cz, r));
            _hits.Clear(); _hits.AddRange(hits);
            HitList.ItemsSource = hits.Select(h =>
            {
                var dist = (int)Math.Sqrt((double)(h.X - cx) * (h.X - cx) + (double)(h.Z - cz) * (h.Z - cz));
                return Loc.T("SeedMapPage.014", $"{h.X,7}", $"{h.Z,7}", dist);
            }).ToList();
            StatusText.Text = Loc.T("SeedMapPage.015", hits.Count, display, seed);
        }
        catch (Exception ex) { StatusText.Text = Loc.T("Common.055") + ex.Message; }
    }

    async void Biome_Click(object s, RoutedEventArgs e)
    {
        if (!ReadInputs(out var seed, out var cx, out var cz, out _)) return;
        var mc = VersionBox.Text.Trim();
        try
        {
            var b = await Task.Run(() => _svc.GetBiome(seed, mc, cx, cz));
            StatusText.Text = Loc.T("SeedMapPage.016", cx, cz, b);
        }
        catch (Exception ex) { StatusText.Text = Loc.T("Common.055") + ex.Message; }
    }

    void Copy_Click(object s, RoutedEventArgs e)
    {
        var i = HitList.SelectedIndex;
        if (i < 0 || i >= _hits.Count) { StatusText.Text = Loc.T("SeedMapPage.017"); return; }
        Clipboard.SetText($"{_hits[i].X} {_hits[i].Z}");
        StatusText.Text = Loc.T("SeedMapPage.018", _hits[i].X, _hits[i].Z);
    }
}

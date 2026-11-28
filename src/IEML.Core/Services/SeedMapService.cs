using System.Runtime.InteropServices;
using System.Text;
using IEML.Core.Contracts;
namespace IEML.Core.Services;

/// 種子結構／群系查詢，底層是 Cubiomes（native/ieml_cubiomes_shim.c 編成 ieml_cubiomes.dll）。未編譯、未實測。
public class SeedMapService : ISeedMapService
{
    const string Dll = "ieml_cubiomes";

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    static extern int ieml_find_structures([MarshalAs(UnmanagedType.LPStr)] string mc, [MarshalAs(UnmanagedType.LPStr)] string structure,
        long seed, int cx, int cz, int radius, int[] output, int maxOut);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    static extern int ieml_biome_at([MarshalAs(UnmanagedType.LPStr)] string mc, long seed, int x, int z, StringBuilder buf, int bufLen);

    /// (顯示名稱, Cubiomes 結構名稱)
    public static readonly (string Display, string Key)[] StructureTypes =
    {
        (Loc.T("SeedMapService.001"), "Village"), (Loc.T("SeedMapService.002"), "Desert_Pyramid"), (Loc.T("SeedMapService.003"), "Jungle_Temple"), (Loc.T("SeedMapService.004"), "Swamp_Hut"),
        (Loc.T("SeedMapService.005"), "Igloo"), (Loc.T("SeedMapService.006"), "Ocean_Ruin"), (Loc.T("SeedMapService.007"), "Shipwreck"), (Loc.T("SeedMapService.008"), "Monument"),
        (Loc.T("SeedMapService.009"), "Mansion"), (Loc.T("SeedMapService.010"), "Outpost"), (Loc.T("SeedMapService.011"), "Treasure"), (Loc.T("SeedMapService.012"), "Ruined_Portal"),
        (Loc.T("SeedMapService.013"), "Ancient_City"), (Loc.T("SeedMapService.014"), "Trail_Ruins"), (Loc.T("SeedMapService.015"), "Trial_Chambers"),
        (Loc.T("SeedMapService.016"), "Fortress"), (Loc.T("SeedMapService.017"), "Bastion"), (Loc.T("SeedMapService.018"), "End_City"),
    };

    public static bool IsAvailable()
    {
        try { ieml_biome_at("1.21", 0, 0, 0, new StringBuilder(64), 64); return true; }
        catch (DllNotFoundException) { return false; }
        catch (BadImageFormatException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
        catch { return true; } // DLL 在，只是這次呼叫失敗
    }

    static string Missing => Loc.T("SeedMapService.019");

    public IReadOnlyList<StructureHit> FindStructures(long seed, string mcVersion, string structureType, int centerX, int centerZ, int radius)
    {
        const int max = 2000;
        var buf = new int[max * 2];
        int n;
        try { n = ieml_find_structures(NormalizeMc(mcVersion), structureType, seed, centerX, centerZ, radius, buf, max); }
        catch (DllNotFoundException) { throw new InvalidOperationException(Missing); }
        if (n < 0) throw new InvalidOperationException(n switch
        {
            -1 => Loc.T("SeedMapService.020", mcVersion),
            -2 => Loc.T("SeedMapService.021", structureType),
            -3 => Loc.T("SeedMapService.022", mcVersion, structureType),
            _ => Loc.T("SeedMapService.023", n)
        });
        var list = new List<StructureHit>(n);
        for (int i = 0; i < n; i++) list.Add(new StructureHit(structureType, buf[i * 2], buf[i * 2 + 1]));
        return list.OrderBy(h => (long)(h.X - centerX) * (h.X - centerX) + (long)(h.Z - centerZ) * (h.Z - centerZ)).ToList();
    }

    public string GetBiome(long seed, string mcVersion, int x, int z)
    {
        var sb = new StringBuilder(64);
        int r;
        try { r = ieml_biome_at(NormalizeMc(mcVersion), seed, x, z, sb, sb.Capacity); }
        catch (DllNotFoundException) { throw new InvalidOperationException(Missing); }
        if (r != 0) throw new InvalidOperationException(Loc.T("SeedMapService.024", r));
        return sb.ToString();
    }

    /// "1.21.1" -> 保留；"1.20.4-pre1" 之類取數字部分。Cubiomes 只認 "1.21" 這種主版本字串的話會往下對齊。
    static string NormalizeMc(string v)
    {
        var m = System.Text.RegularExpressions.Regex.Match(v ?? "", @"^\d+\.\d+(\.\d+)?");
        return m.Success ? m.Value : v ?? "";
    }

    /// 與遊戲相同的種子規則：純數字就當 long；空字串＝隨機（呼叫端處理）；其他文字用 Java String.hashCode()。
    public static long ParseSeed(string text)
    {
        text = (text ?? "").Trim();
        if (long.TryParse(text, out var n)) return n;
        int h = 0;
        foreach (var ch in text) h = unchecked(31 * h + ch);
        return h;
    }
}

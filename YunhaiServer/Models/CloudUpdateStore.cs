using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace YunhaiServer.Models;

/// <summary>
/// Releases.json 索引条目（服务端本地维护，不下发客户端）。
/// PackageAppxUrl / PackageCertUrl 为相对路径，形如 "1.0.2.0/Yunhai_1.0.2.0.appx"，
/// 相对 Data/CloudUpdate/{Platform}/ 解析。
/// </summary>
public class ReleasesItem
{
    public int VerMajor { get; set; }
    public int VerMinor { get; set; }
    public int VerBuild { get; set; }
    public int VerRevision { get; set; }
    public string NewFeatures { get; set; } = string.Empty;
    public string PackageAppxUrl { get; set; } = string.Empty;
    public string PackageCertUrl { get; set; } = string.Empty;
    public string PackageAppxSHA { get; set; } = string.Empty;
    public string PackageCertSHA { get; set; } = string.Empty;
    public bool IsMandatory { get; set; } = false;
}

/// <summary>约差日志条目，序列化为 UpdateLogs(JSON 字符串) 承载。</summary>
public class UpdateDetailDto
{
    public int VerMajor { get; set; }
    public int VerMinor { get; set; }
    public int VerBuild { get; set; }
    public int VerRevision { get; set; }
    public string NewFeatures { get; set; } = string.Empty;
}

/// <summary>
/// 软件自更新：读取 Data/CloudUpdate/{Platform}/Releases.json，
/// 完成版本比较、约差日志、cer 差异判断、文件定位（含路径穿越防护）。
/// </summary>
public static class CloudUpdateStore
{
    private static readonly JsonSerializerOptions JsonOpts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
    private static readonly HashSet<string> ValidPlatforms = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "uwp", "mac", "android", "hmos"
    };

    private static string ReleasesDir => Path.Combine(AppContext.BaseDirectory, "Data", "CloudUpdate");

    public static bool IsValidPlatform(string? platform)
        => !string.IsNullOrWhiteSpace(platform) && ValidPlatforms.Contains(platform);

    /// <summary>读取指定平台的索引；不存在或损坏时返回空列表。</summary>
    public static List<ReleasesItem> Load(string platform)
    {
        try
        {
            var path = Path.Combine(ReleasesDir, platform, "Releases.json");
            if (!File.Exists(path)) return new List<ReleasesItem>();
            var json = File.ReadAllText(path);
            var list = JsonSerializer.Deserialize<List<ReleasesItem>>(json, JsonOpts);
            return list ?? new List<ReleasesItem>();
        }
        catch { return new List<ReleasesItem>(); }
    }

    /// <summary>四段版本号比较：a>b 返回正数，相等 0，a&lt;b 返回负数。</summary>
    public static int Compare(ReleasesItem a, ReleasesItem b)
    {
        if (a.VerMajor != b.VerMajor) return a.VerMajor.CompareTo(b.VerMajor);
        if (a.VerMinor != b.VerMinor) return a.VerMinor.CompareTo(b.VerMinor);
        if (a.VerBuild != b.VerBuild) return a.VerBuild.CompareTo(b.VerBuild);
        return a.VerRevision.CompareTo(b.VerRevision);
    }

    public static int Compare(ReleasesItem item, int ma, int mi, int bu, int re)
        => Compare(item, new ReleasesItem { VerMajor = ma, VerMinor = mi, VerBuild = bu, VerRevision = re });

    /// <summary>取版本号最大的条目作为最新版本。</summary>
    public static ReleasesItem? Latest(List<ReleasesItem> items)
    {
        ReleasesItem? best = null;
        foreach (var it in items)
            if (best == null || Compare(it, best) > 0) best = it;
        return best;
    }

    /// <summary>按四段版本号精确查找条目。</summary>
    public static ReleasesItem? Find(List<ReleasesItem> items, int ma, int mi, int bu, int re)
        => items.FirstOrDefault(x => x.VerMajor == ma && x.VerMinor == mi && x.VerBuild == bu && x.VerRevision == re);

    /// <summary>
    /// 约差日志：版本大于客户端、且不超过目标版本的条目，按版本降序（最新在前）。
    /// 客户端版本在索引中缺失时，退化为"所有不超过目标版本"的条目。
    /// </summary>
    public static List<UpdateDetailDto> BuildUpdateLogs(List<ReleasesItem> items, ReleasesItem? clientItem, ReleasesItem target)
    {
        return items
            .Where(x => Compare(x, target) <= 0 && (clientItem == null || Compare(x, clientItem) > 0))
            .OrderByDescending(x => x.VerMajor).ThenByDescending(x => x.VerMinor).ThenByDescending(x => x.VerBuild).ThenByDescending(x => x.VerRevision)
            .Select(x => new UpdateDetailDto
            {
                VerMajor = x.VerMajor,
                VerMinor = x.VerMinor,
                VerBuild = x.VerBuild,
                VerRevision = x.VerRevision,
                NewFeatures = x.NewFeatures ?? string.Empty
            })
            .ToList();
    }

    /// <summary>
    /// cer 是否变化：比较客户端版本与目标版本对应的 PackageCertUrl。
    /// 地址不同（或客户端版本条目缺失）则视为需要更新。
    /// </summary>
    public static bool IsCertUpdated(ReleasesItem? clientItem, ReleasesItem target)
    {
        if (clientItem == null) return true;
        return !string.Equals(clientItem.PackageCertUrl, target.PackageCertUrl, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 把索引里的相对路径解析为绝对路径；拒绝绝对路径与 .. 穿越。
    /// 文件不存在返回 null（调用方据此"不流"）。
    /// </summary>
    public static string? ResolveFilePath(string platform, string relativeUrl)
    {
        if (string.IsNullOrWhiteSpace(relativeUrl)) return null;
        try
        {
            var root = Path.GetFullPath(Path.Combine(ReleasesDir, platform));
            var full = Path.GetFullPath(Path.Combine(root, relativeUrl));
            var rootPrefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
            if (!full.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)) return null;
            return File.Exists(full) ? full : null;
        }
        catch { return null; }
    }
}

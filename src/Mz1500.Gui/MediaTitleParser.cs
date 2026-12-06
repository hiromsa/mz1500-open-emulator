using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Mz1500.Gui;

/// <summary>Supported library media classification based on file extension.</summary>
public enum LibraryMediaKind
{
    QuickDisk,
    Tape,
    MztDual,
}

/// <summary>Preferred target drive when inserting a library item.</summary>
public enum LibraryInsertTarget
{
    Auto,
    QuickDisk,
    Tape,
}

/// <summary>Parsed grouping metadata for one media file or ZIP entry.</summary>
public sealed record ParsedMediaName(
    string GroupTitle,
    string ItemLabel,
    int SortOrder,
    bool UsedContainerTitle);

/// <summary>
/// Normalizes filenames and archive paths into a shared game title and a concise
/// side / disk label (e.g., A面 / B面, Disk 1 / Disk 2, PCG Data, Program / Data).
/// Handles both trailing markers and TOSEC/archive-style inline markers like
/// <c>Title (Side A)(1984)(Publisher)</c> or <c>Title (PCG Data)(1984)(Publisher)</c>.
/// </summary>
public static partial class MediaTitleParser
{
    private static readonly HashSet<string> QuickDiskOnlyExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".qdf",
        ".q20",
    };

    private static readonly HashSet<string> TapeOnlyExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mzf",
        ".m12",
    };

    private static readonly HashSet<string> DualExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mzt",
    };

    private static readonly HashSet<string> GenericStemWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "disk", "disc", "side", "qd", "tape", "cmt", "program", "prog",
        "data", "pcg", "pcgdata", "pcg data", "system", "sys", "boot", "main",
        "opening", "open", "op", "ending", "end", "scenario", "scen",
        "a", "b", "c", "d", "1", "2", "3", "4",
        "disk1", "disk2", "disk3", "disk4", "diska", "diskb", "sidea", "sideb",
    };

    public static bool IsSupportedMediaExtension(string? extension) =>
        !string.IsNullOrEmpty(extension) &&
        (QuickDiskOnlyExtensions.Contains(extension) ||
         TapeOnlyExtensions.Contains(extension) ||
         DualExtensions.Contains(extension));

    public static LibraryMediaKind? ClassifyExtension(string? extension)
    {
        if (string.IsNullOrEmpty(extension))
        {
            return null;
        }

        if (QuickDiskOnlyExtensions.Contains(extension))
        {
            return LibraryMediaKind.QuickDisk;
        }

        if (TapeOnlyExtensions.Contains(extension))
        {
            return LibraryMediaKind.Tape;
        }

        if (DualExtensions.Contains(extension))
        {
            return LibraryMediaKind.MztDual;
        }

        return null;
    }

    public static LibraryInsertTarget ResolveInsertTarget(
        LibraryMediaKind kind,
        LibraryInsertTarget preferredTarget,
        bool mztDefaultsToTape) => kind switch
    {
        LibraryMediaKind.QuickDisk => LibraryInsertTarget.QuickDisk,
        LibraryMediaKind.Tape => LibraryInsertTarget.Tape,
        LibraryMediaKind.MztDual => preferredTarget switch
        {
            LibraryInsertTarget.QuickDisk => LibraryInsertTarget.QuickDisk,
            LibraryInsertTarget.Tape => LibraryInsertTarget.Tape,
            _ => mztDefaultsToTape ? LibraryInsertTarget.Tape : LibraryInsertTarget.QuickDisk,
        },
        _ => LibraryInsertTarget.QuickDisk,
    };

    /// <summary>
    /// Extracts a normalized group title and disk/side label from a media filename and optional container name
    /// (such as a parent folder or ZIP archive stem).
    /// </summary>
    public static ParsedMediaName ParseTitleAndLabel(string fileName, string? containerTitle = null)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName).Trim();

        // Normalize container title too (e.g. "SampleTitle (Side A)(198X)(Publisher)" -> "SampleTitle (198X)(Publisher)")
        string? normalizedContainer = null;
        string? containerLabel = null;
        var containerOrder = 0;
        if (!string.IsNullOrWhiteSpace(containerTitle))
        {
            if (TryExtractTag(containerTitle.Trim(), out var cBase, out var cLbl, out var cOrd))
            {
                normalizedContainer = CleanTitle(cBase);
                containerLabel = cLbl;
                containerOrder = cOrd;
            }
            else
            {
                normalizedContainer = CleanTitle(containerTitle);
            }
        }

        // Case 1: bare single-letter/single-digit/role-only filename like "a.qdf", "b.qdf", "boot.qdf", "pcg_data.qdf"
        if (TryClassifyShortOrRoleStem(stem, out var stemLabel, out var stemOrder))
        {
            if (!string.IsNullOrEmpty(normalizedContainer))
            {
                return new ParsedMediaName(normalizedContainer, stemLabel, stemOrder, UsedContainerTitle: true);
            }

            return new ParsedMediaName(stem, stemLabel, stemOrder, UsedContainerTitle: false);
        }

        // Case 2: filename contains inline or trailing disk/side/role markers
        if (TryExtractTag(stem, out var baseTitle, out var label, out var order))
        {
            var cleanedBase = CleanTitle(baseTitle);
            if (string.IsNullOrEmpty(cleanedBase) || GenericStemWords.Contains(cleanedBase))
            {
                if (!string.IsNullOrEmpty(normalizedContainer))
                {
                    return new ParsedMediaName(normalizedContainer, label, order, UsedContainerTitle: true);
                }

                cleanedBase = stem;
            }

            return new ParsedMediaName(cleanedBase, label, order, UsedContainerTitle: false);
        }

        var cleanedStem = CleanTitle(stem);
        if (string.IsNullOrEmpty(cleanedStem))
        {
            cleanedStem = stem;
        }

        if (GenericStemWords.Contains(cleanedStem) && !string.IsNullOrEmpty(normalizedContainer))
        {
            return new ParsedMediaName(
                normalizedContainer,
                containerLabel ?? cleanedStem,
                containerOrder > 0 ? containerOrder : 100,
                UsedContainerTitle: true);
        }

        // If container carried a role/side tag (e.g. "SampleTitle (PCG Data)(198X)(Publisher)\data.mzt" or single file),
        // prefer the normalized container title if it matches cleanly.
        if (!string.IsNullOrEmpty(normalizedContainer) &&
            !string.IsNullOrEmpty(containerLabel) &&
            string.Equals(cleanedStem, normalizedContainer, StringComparison.OrdinalIgnoreCase))
        {
            return new ParsedMediaName(normalizedContainer, containerLabel, containerOrder, UsedContainerTitle: true);
        }

        return new ParsedMediaName(cleanedStem, "本体", 0, UsedContainerTitle: false);
    }

    /// <summary>
    /// Reads the 17-byte internal filename stored in an MZT / MZF / M12 header when present.
    /// </summary>
    public static string? TryReadMztInternalTitle(ReadOnlySpan<byte> headerOrFile)
    {
        if (headerOrFile.Length < 18)
        {
            return null;
        }

        var sb = new StringBuilder(17);
        for (var i = 1; i <= 17; i++)
        {
            var b = headerOrFile[i];
            if (b == 0x0D || b == 0x00)
            {
                break;
            }

            if (b is >= 0x20 and <= 0x7E)
            {
                sb.Append((char)b);
            }
        }

        var text = sb.ToString().Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    private static bool TryExtractTag(
        string text,
        out string baseTitle,
        out string label,
        out int sortOrder)
    {
        // 1. Inline parenthesized/bracketed tags anywhere in name: "(Side A)", "(Disk 1 of 2)", "(PCG Data)", "[B]"
        var inlineFrac = InlineFractionRegex().Match(text);
        if (inlineFrac.Success)
        {
            var num = int.Parse(inlineFrac.Groups["n"].Value);
            var total = int.Parse(inlineFrac.Groups["total"].Value);
            baseTitle = RemoveSpan(text, inlineFrac.Index, inlineFrac.Length);
            label = $"{num}/{total}";
            sortOrder = 10 + num;
            return true;
        }

        var inlineSide = InlineSideRegex().Match(text);
        if (inlineSide.Success)
        {
            var ch = char.ToUpperInvariant(inlineSide.Groups["side"].Value[0]);
            baseTitle = RemoveSpan(text, inlineSide.Index, inlineSide.Length);
            label = $"{ch}面";
            sortOrder = ch - 'A' + 1;
            return true;
        }

        var inlineDiskNum = InlineDiskNumberRegex().Match(text);
        if (inlineDiskNum.Success)
        {
            var num = int.Parse(inlineDiskNum.Groups["num"].Value);
            var prefix = inlineDiskNum.Groups["kind"].Value;
            baseTitle = RemoveSpan(text, inlineDiskNum.Index, inlineDiskNum.Length);
            label = prefix.StartsWith("vol", StringComparison.OrdinalIgnoreCase)
                ? $"Vol.{num}"
                : $"Disk {num}";
            sortOrder = 20 + num;
            return true;
        }

        var inlineRole = InlineRoleRegex().Match(text);
        if (inlineRole.Success)
        {
            baseTitle = RemoveSpan(text, inlineRole.Index, inlineRole.Length);
            (label, sortOrder) = NormalizeRoleLabel(inlineRole.Groups["role"].Value);
            return true;
        }

        // 2. Trailing unparenthesized suffixes: "_A", " Side B", "-Disk1", " A面", "_Data"
        var frac = TrailingFractionRegex().Match(text);
        if (frac.Success)
        {
            var num = int.Parse(frac.Groups["n"].Value);
            var total = int.Parse(frac.Groups["total"].Value);
            baseTitle = text[..frac.Index];
            label = $"{num}/{total}";
            sortOrder = 10 + num;
            return true;
        }

        var side = TrailingSideRegex().Match(text);
        if (side.Success)
        {
            var ch = char.ToUpperInvariant(side.Groups["side"].Value[0]);
            baseTitle = text[..side.Index];
            label = $"{ch}面";
            sortOrder = ch - 'A' + 1;
            return true;
        }

        var diskNum = TrailingDiskNumberRegex().Match(text);
        if (diskNum.Success)
        {
            var num = int.Parse(diskNum.Groups["num"].Value);
            var prefix = diskNum.Groups["kind"].Value;
            baseTitle = text[..diskNum.Index];
            label = prefix.StartsWith("vol", StringComparison.OrdinalIgnoreCase)
                ? $"Vol.{num}"
                : $"Disk {num}";
            sortOrder = 20 + num;
            return true;
        }

        var role = TrailingRoleRegex().Match(text);
        if (role.Success)
        {
            baseTitle = text[..role.Index];
            (label, sortOrder) = NormalizeRoleLabel(role.Groups["role"].Value);
            return true;
        }

        baseTitle = text;
        label = "本体";
        sortOrder = 0;
        return false;
    }

    private static bool TryClassifyShortOrRoleStem(string stem, out string label, out int sortOrder)
    {
        var trimmed = stem.Trim();
        if (trimmed.Length == 1)
        {
            var ch = char.ToUpperInvariant(trimmed[0]);
            if (ch is >= 'A' and <= 'D')
            {
                label = $"{ch}面";
                sortOrder = ch - 'A' + 1;
                return true;
            }

            if (ch is >= '1' and <= '9')
            {
                label = $"Disk {ch}";
                sortOrder = 20 + (ch - '0');
                return true;
            }
        }

        var sideStem = ShortSideStemRegex().Match(trimmed);
        if (sideStem.Success)
        {
            var ch = char.ToUpperInvariant(sideStem.Groups["side"].Value[0]);
            label = $"{ch}面";
            sortOrder = ch - 'A' + 1;
            return true;
        }

        var diskStem = ShortDiskStemRegex().Match(trimmed);
        if (diskStem.Success)
        {
            var num = int.Parse(diskStem.Groups["num"].Value);
            label = $"Disk {num}";
            sortOrder = 20 + num;
            return true;
        }

        if (ExactRoleRegex().IsMatch(trimmed))
        {
            (label, sortOrder) = NormalizeRoleLabel(trimmed);
            return true;
        }

        label = string.Empty;
        sortOrder = 0;
        return false;
    }

    private static (string Label, int Order) NormalizeRoleLabel(string raw)
    {
        var lower = raw.Trim().Replace('_', ' ').ToLowerInvariant();
        return lower switch
        {
            "program" or "prog" or "program disk" or "プログラム" or "プログラムディスク" => ("Program", 1),
            "boot" or "ブート" or "system" or "sys" or "システム" => ("System", 2),
            "opening" or "open" or "op" or "オープニング" => ("Opening", 3),
            "main" or "メイン" => ("Main", 4),
            "data" or "data disk" or "データ" or "データディスク" => ("Data", 5),
            "scenario" or "scen" or "シナリオ" => ("Scenario", 6),
            "pcg" or "pcg data" or "pcgdata" or "pcgデータ" => ("PCG Data", 8),
            "ending" or "end" or "エンディング" => ("Ending", 9),
            "前編" => ("前編", 1),
            "中編" => ("中編", 2),
            "後編" => ("後編", 3),
            _ => (raw.Trim(), 50),
        };
    }

    private static string RemoveSpan(string text, int index, int length)
    {
        var before = text[..index].TrimEnd();
        var after = text[(index + length)..].TrimStart();
        if (before.Length == 0)
        {
            return after;
        }

        if (after.Length == 0)
        {
            return before;
        }

        return $"{before} {after}";
    }

    private static string CleanTitle(string title) =>
        title.Trim().TrimEnd('_', '-', '.', ' ', '\u3000').Trim();

    [GeneratedRegex(@"\s*[\(\[]\s*(?:disk|disc|side)?\s*(?<n>[1-9])\s*(?:of|/)\s*(?<total>[1-9])\s*[\)\]]", RegexOptions.IgnoreCase)]
    private static partial Regex InlineFractionRegex();

    [GeneratedRegex(@"\s*[\(\[]\s*(?:side|disk|disc|qd)?\s*(?<side>[A-D])\s*[\)\]]", RegexOptions.IgnoreCase)]
    private static partial Regex InlineSideRegex();

    [GeneratedRegex(@"\s*[\(\[]\s*(?<kind>disk|disc|vol\.?|d|no\.?)?\s*(?<num>[1-9])\s*[\)\]]", RegexOptions.IgnoreCase)]
    private static partial Regex InlineDiskNumberRegex();

    [GeneratedRegex(@"\s*[\(\[]\s*(?<role>pcg[\s_]*data|pcgdata|pcg|program[\s_]*disk|data[\s_]*disk|program|prog|boot|system|sys|opening|open|op|main|data|scenario|scen|ending|end|前編|中編|後編|プログラム(?:ディスク)?|データ(?:ディスク)?|pcgデータ|システム|シナリオ)\s*[\)\]]", RegexOptions.IgnoreCase)]
    private static partial Regex InlineRoleRegex();

    [GeneratedRegex(@"(?:\s+|[_-])(?<n>[1-9])\s*(?:of|/)\s*(?<total>[1-9])\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingFractionRegex();

    [GeneratedRegex(@"(?:[\s._-]+(?:side|disk|disc)\s*|[_-])(?<side>[A-D])\s*$|\s*(?<side>[A-D])面\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingSideRegex();

    [GeneratedRegex(@"(?:[\s._-]+(?<kind>disk|disc|vol\.?|d|#)|[_-])(?<num>[1-9])\s*$|\s*(?<num>[1-9])(?:枚目|面)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingDiskNumberRegex();

    [GeneratedRegex(@"[\s._-]+(?<role>pcg[\s_]*data|pcgdata|program|prog|boot|system|data|scenario|ending|前編|中編|後編|プログラム(?:ディスク)?|データ(?:ディスク)?)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingRoleRegex();

    [GeneratedRegex(@"^(?:side|disk|disc|qd)[\s_-]*(?<side>[A-D])$|^(?<side>[A-D])面$", RegexOptions.IgnoreCase)]
    private static partial Regex ShortSideStemRegex();

    [GeneratedRegex(@"^(?:disk|disc|d)[\s_-]*(?<num>[1-9])$|^(?<num>[1-9])(?:枚目|面)$", RegexOptions.IgnoreCase)]
    private static partial Regex ShortDiskStemRegex();

    [GeneratedRegex(@"^(?:pcg[\s_]*data|pcgdata|pcg|program[\s_]*disk|data[\s_]*disk|program|prog|boot|system|sys|opening|open|op|main|data|scenario|scen|ending|end|前編|中編|後編|プログラム(?:ディスク)?|データ(?:ディスク)?|pcgデータ|システム|シナリオ)$", RegexOptions.IgnoreCase)]
    private static partial Regex ExactRoleRegex();
}

namespace NextWin.Models;

/// <summary>One file in the cleanup preview (largest first).</summary>
public sealed record CleanupPreviewFile(string Name, string Folder, string Size, string Date, string FullPath);

/// <summary>
/// One cleanup item in the preview under a cleanup card: what it would delete (totals, the rule it follows, the largest
/// files) and its folder to open in Explorer. Built by <see cref="ViewModels.CleanupSteps"/>; nothing is deleted.
/// </summary>
public sealed record CleanupPreviewSection(
    string Title,
    string Summary,
    string Rule,
    string? Root,
    string LargestHeader,
    IReadOnlyList<CleanupPreviewFile> Files)
{
    public bool HasRoot => !string.IsNullOrEmpty(Root);
    public bool HasFiles => Files.Count > 0;
}

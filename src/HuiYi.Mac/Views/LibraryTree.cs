using System.ComponentModel;

namespace HuiYi.Mac;

/// The meeting records' sidebar: groups holding meetings (the Windows app's LibraryTree).
public abstract class LibraryNode : INotifyPropertyChanged
{
    private bool expanded = true;
    private bool selected;
    public abstract bool IsGroup { get; }
    public bool IsExpanded
    {
        get => expanded;
        set { if (expanded == value) return; expanded = value; Raise(nameof(IsExpanded)); }
    }
    public bool IsSelected
    {
        get => selected;
        set { if (selected == value) return; selected = value; Raise(nameof(IsSelected)); }
    }
    private bool multiSelected, batchSelecting;
    /// Picked with ⌘ or Shift for a batch move or archive (only meetings ever are; on the node so the
    /// row template can bind it for groups too).
    public bool IsMultiSelected
    {
        get => multiSelected;
        set { if (multiSelected == value) return; multiSelected = value; Raise(nameof(IsMultiSelected)); }
    }
    /// A batch pick is going on: the meeting open in the details stops looking picked unless it is.
    public bool IsBatchSelecting
    {
        get => batchSelecting;
        set { if (batchSelecting == value) return; batchSelecting = value; Raise(nameof(IsBatchSelecting)); }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Raise(string name) => PropertyChanged?.Invoke(this, new(name));
}

public sealed class SessionRow(string id, string title, string meta) : LibraryNode
{
    public override bool IsGroup => false;
    public string Id { get; } = id;
    private string title = title, meta = meta;
    private bool isChecked, checkVisible;
    /// Changed in place while a meeting runs (its line count, its title from the notes), so the
    /// list isn't rebuilt for every line.
    public string Title { get => title; set { if (title == value) return; title = value; Raise(nameof(Title)); } }
    public string Meta { get => meta; set { if (meta == value) return; meta = value; Raise(nameof(Meta)); } }
    public bool Archived { get; init; }
    internal DateTime StartedAt { get; init; }
    public bool IsChecked { get => isChecked; set { if (isChecked == value) return; isChecked = value; Raise(nameof(IsChecked)); } }
    public bool CheckVisible { get => checkVisible; set { if (checkVisible == value) return; checkVisible = value; Raise(nameof(CheckVisible)); } }
}

public sealed class SessionGroupNode(string id, string title, IReadOnlyList<SessionRow> children) : LibraryNode
{
    public override bool IsGroup => true;
    public string Id { get; } = id;
    public string Title { get; } = title;
    public IReadOnlyList<SessionRow> Children { get; } = children;
    public int Count => Children.Count;
    public string? ExportFolder { get; init; }
    public bool HasExport => ExportFolder != null;
}

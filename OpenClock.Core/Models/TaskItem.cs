namespace OpenClock.Core.Models;

public sealed class TaskItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = string.Empty;
    public bool IsCompleted { get; set; }
    public bool IsSelectedForFocus { get; set; }
    public int SortOrder { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAtUtc { get; set; }

    public TaskItem Clone() => new()
    {
        Id = Id,
        Title = Title,
        IsCompleted = IsCompleted,
        IsSelectedForFocus = IsSelectedForFocus,
        SortOrder = SortOrder,
        CreatedAtUtc = CreatedAtUtc,
        CompletedAtUtc = CompletedAtUtc,
    };
}

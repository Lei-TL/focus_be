namespace Application.SessionModule.Contracts;

public sealed record SessionNotes(string? QuickNote, string? Done, string? NextAction,
    int Version, int ContextVersion);

// null ở cấp trường biểu thị bỏ qua. Trường được gửi có thể chứa giá trị null để xóa.
public readonly record struct NoteText(string? Value)
{
    public static NoteText From(string? text) =>
        new(string.IsNullOrWhiteSpace(text) ? null : text.Trim());
}

public sealed record SaveSessionNotes(int Version, int? ContextVersion,
    NoteText? QuickNote, NoteText? Done, NoteText? NextAction);

public enum SaveSessionNotesOutcome { Saved, NotFound, Conflict }

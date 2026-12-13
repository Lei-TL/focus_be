using Application.SessionModule.Contracts;
namespace WebApis.Endpoints.SessionModule.Notes;

public sealed class SaveSessionNotesRequest
{
    public Guid Id { get; set; }
    public int? Version { get; set; }
    public int? ContextVersion { get; set; }
    public string? QuickNote { get; set { field = value; HasQuickNote = true; } }
    public string? Done { get; set { field = value; HasDone = true; } }
    public string? NextAction { get; set { field = value; HasNextAction = true; } }

    internal bool HasQuickNote { get; private set; }
    internal bool HasDone { get; private set; }
    internal bool HasNextAction { get; private set; }

    internal SaveSessionNotes ToCommand() => new(Version!.Value, ContextVersion,
        HasQuickNote ? NoteText.From(QuickNote) : null,
        HasDone ? NoteText.From(Done) : null,
        HasNextAction ? NoteText.From(NextAction) : null);
}

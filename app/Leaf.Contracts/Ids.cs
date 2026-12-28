using System.Diagnostics.CodeAnalysis;

namespace Leaf.Contracts;

/// <summary>S6.1 X4 A (ADR-0001): one type per kind of ID, each a <see cref="Guid"/>. New IDs are version 7
/// (<see cref="Guid.CreateVersion7()"/>, time ordered, built into .NET). An empty Guid is never a valid ID. Any other
/// Guid is accepted, so the Guids already in .tnote files can be used as they are. Text form: lower-case "D"
/// (8-4-4-4-12). There is no implicit conversion between kinds, or from or to Guid.</summary>
public interface ILeafId<TSelf> where TSelf : struct, ILeafId<TSelf>
{
    Guid Value { get; }
    /// <summary>The kind's name in errors and JSON, e.g. "workspace".</summary>
    static abstract string Kind { get; }
    static abstract TSelf FromGuid(Guid value);
}

/// <summary>Creating, parsing and checking the IDs of every kind.</summary>
public static class LeafIds
{
    /// <summary>A new version 7 ID of the kind.</summary>
    public static T New<T>() where T : struct, ILeafId<T> => T.FromGuid(Guid.CreateVersion7());

    /// <summary>An existing Guid as an ID; false for the empty Guid.</summary>
    public static bool TryFrom<T>(Guid value, out T id) where T : struct, ILeafId<T>
    {
        id = value == Guid.Empty ? default : T.FromGuid(value);
        return value != Guid.Empty;
    }

    /// <summary>Only the lower-case 36-character "D" form; false for anything else and for the empty Guid.</summary>
    public static bool TryParse<T>([NotNullWhen(true)] string? text, out T id) where T : struct, ILeafId<T>
    {
        id = default;
        if (text is null || text.Length != 36 || text != text.ToLowerInvariant()) return false;
        return Guid.TryParseExact(text, "D", out var g) && TryFrom(g, out id);
    }

    public static bool IsValid<T>(T id) where T : struct, ILeafId<T> => id.Value != Guid.Empty;

    public static string Format<T>(T id) where T : struct, ILeafId<T> => id.Value.ToString("D");
}

public readonly record struct WorkspaceId(Guid Value) : ILeafId<WorkspaceId>
{
    public static string Kind => "workspace";
    public static WorkspaceId FromGuid(Guid value) => new(value);
    public override string ToString() => Value.ToString("D");
}

public readonly record struct ProjectId(Guid Value) : ILeafId<ProjectId>
{
    public static string Kind => "project";
    public static ProjectId FromGuid(Guid value) => new(value);
    public override string ToString() => Value.ToString("D");
}

public readonly record struct NoteId(Guid Value) : ILeafId<NoteId>
{
    public static string Kind => "note";
    public static NoteId FromGuid(Guid value) => new(value);
    public override string ToString() => Value.ToString("D");
}

public readonly record struct SourceId(Guid Value) : ILeafId<SourceId>
{
    public static string Kind => "source";
    public static SourceId FromGuid(Guid value) => new(value);
    public override string ToString() => Value.ToString("D");
}

public readonly record struct ArtifactId(Guid Value) : ILeafId<ArtifactId>
{
    public static string Kind => "artifact";
    public static ArtifactId FromGuid(Guid value) => new(value);
    public override string ToString() => Value.ToString("D");
}

public readonly record struct TaskId(Guid Value) : ILeafId<TaskId>
{
    public static string Kind => "task";
    public static TaskId FromGuid(Guid value) => new(value);
    public override string ToString() => Value.ToString("D");
}

public readonly record struct RunId(Guid Value) : ILeafId<RunId>
{
    public static string Kind => "run";
    public static RunId FromGuid(Guid value) => new(value);
    public override string ToString() => Value.ToString("D");
}

public readonly record struct StepId(Guid Value) : ILeafId<StepId>
{
    public static string Kind => "step";
    public static StepId FromGuid(Guid value) => new(value);
    public override string ToString() => Value.ToString("D");
}

public readonly record struct AttemptId(Guid Value) : ILeafId<AttemptId>
{
    public static string Kind => "attempt";
    public static AttemptId FromGuid(Guid value) => new(value);
    public override string ToString() => Value.ToString("D");
}

public readonly record struct HandoffId(Guid Value) : ILeafId<HandoffId>
{
    public static string Kind => "handoff";
    public static HandoffId FromGuid(Guid value) => new(value);
    public override string ToString() => Value.ToString("D");
}

// From Leaf Stem v5.4.0 (3cade0c), S6.60.
namespace LeafStem.Core.Models;

/// <summary>
/// Unified symbol kinds across Python AST and multi-language lightweight structure parsers.
/// </summary>
public enum CodeSymbolKind
{
    Module,
    Class,
    Method,
    Function,
    AsyncFunction,
    Variable,
    Field,
    Import,
    MatlabSection
}

/// <summary>
/// Hierarchical symbol outline node representing a class, function, method, field, variable, import, or section.
/// Line, Column, and EndLine are all 1-based.
/// </summary>
public sealed record CodeSymbolNode(
    string Name,
    CodeSymbolKind Kind,
    string Detail,
    string FilePath,
    int Line,
    int Column,
    int EndLine,
    IReadOnlyList<CodeSymbolNode> Children)
{
    public string BadgeGlyph => Kind switch
    {
        CodeSymbolKind.Module => "m",
        CodeSymbolKind.Class => "C",
        CodeSymbolKind.Method => "M",
        CodeSymbolKind.Function => "f",
        CodeSymbolKind.AsyncFunction => "f",
        CodeSymbolKind.Variable => "v",
        CodeSymbolKind.Field => "v",
        CodeSymbolKind.Import => "i",
        CodeSymbolKind.MatlabSection => "#",
        _ => "•"
    };
}

/// <summary>
/// Represents an exact definition or reference occurrence of an identifier in source code
/// (strictly excluding occurrences inside string literals and comments).
/// Line and StartColumn are 1-based.
/// </summary>
public sealed record SymbolOccurrence(
    string FilePath,
    int Line,
    int StartColumn,
    int Length,
    string LinePreview,
    bool IsDefinition);

public enum RenameSearchScope
{
    CurrentFileOnly,
    EntireWorkspace
}

public sealed record CodeStructureAnalysisResult(
    IReadOnlyList<CodeSymbolNode> Symbols,
    bool UsedPythonAstBridge,
    string EngineLabel,
    string? ParseWarning = null);

public sealed record DefinitionLookupResult(
    string SymbolName,
    IReadOnlyList<CodeSymbolNode> Candidates,
    string StatusMessage);

public sealed record SymbolRenameFilePreview(
    string FilePath,
    string OriginalContent,
    string ProposedContent,
    IReadOnlyList<SymbolOccurrence> SelectedOccurrences);

public sealed record CodeFormattingResult(
    bool Succeeded,
    string FormattedText,
    bool ContentChanged,
    string EngineUsed,
    string StatusMessage,
    bool UsedFallbackFormatter = false);

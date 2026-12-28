// From Leaf Stem v5.4.0 (3cade0c), S6.60.
namespace LeafStem.Core.Models;

/// <summary>v5.4.0-A：原生測試總管支援的測試框架種類。</summary>
public enum TestFrameworkKind
{
    DotNetXUnit,
    DotNetNUnit,
    DotNetMsTest,
    PythonPytest,
    PythonUnittest
}

/// <summary>單一測試目前的執行狀態。</summary>
public enum TestRunStatus
{
    NotRun,
    Running,
    Passed,
    Failed,
    Skipped
}

/// <summary>
/// 離線探索到的單一測試案例（不可變；狀態更新以 <c>with</c> 運算式產生新實例）。
/// </summary>
public sealed record DiscoveredTestCase
{
    /// <summary>穩定識別碼：<c>{FilePath}|{FullyQualifiedName}</c>。</summary>
    public string Id { get; init; } = string.Empty;
    public TestFrameworkKind Framework { get; init; }
    public string FilePath { get; init; } = string.Empty;
    /// <summary>測試方法宣告所在的 1-based 行號。</summary>
    public int Line { get; init; }
    /// <summary>所屬類別（Python 頂層函式為空字串）。</summary>
    public string ClassName { get; init; } = string.Empty;
    public string MethodName { get; init; } = string.Empty;
    /// <summary>C#：Namespace.Class.Method；Python：module.Class.func（module 相對於 <see cref="ProjectOrRootPath"/>）。</summary>
    public string FullyQualifiedName { get; init; } = string.Empty;
    /// <summary>C#：所屬 .csproj 完整路徑；Python：測試根目錄（最上層無 __init__.py 之目錄）。</summary>
    public string ProjectOrRootPath { get; init; } = string.Empty;
    public TestRunStatus Status { get; init; } = TestRunStatus.NotRun;
    public double DurationMs { get; init; }
    public string ErrorMessage { get; init; } = string.Empty;
    public string StackTrace { get; init; } = string.Empty;

    public bool IsDotNet => Framework is TestFrameworkKind.DotNetXUnit or TestFrameworkKind.DotNetNUnit or TestFrameworkKind.DotNetMsTest;

    public static string BuildId(string filePath, string fullyQualifiedName) => $"{filePath}|{fullyQualifiedName}";
}

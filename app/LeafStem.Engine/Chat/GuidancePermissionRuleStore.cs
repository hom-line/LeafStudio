// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LeafStem.Core.Security;

namespace LeafStem.Engine.Chat;

/// <summary>
/// Persisted permission rule entry for workspace-scoped auto-approval.
/// Stored strictly under (stem)\permission-rules.json (never inside target project folders).
/// </summary>
public sealed record WorkspacePermissionRule(
    string WorkspaceKey,
    string RuleKey,
    GuidanceRiskLevel MaxAllowedRisk,
    DateTimeOffset GrantedAtUtc);

/// <summary>
/// Result of checking whether a command or tool invocation is already covered by a remembered rule.
/// </summary>
public sealed record PermissionCheckResult(
    bool IsAutoAllowed,
    GuidanceOptionScope? MatchedScope,
    GuidanceRiskLevel ClassifiedRisk);

/// <summary>
/// Three-tier permission rule store (Once / SessionAlways / WorkspaceAlways) with a pure C# command risk classifier.
/// Persists workspace rules strictly under (stem)\permission-rules.json so target source directories
/// remain 100% untouched.
/// </summary>
public sealed class GuidancePermissionRuleStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static readonly Regex DestructiveWriteRegex = new(
        @"(^|\s|;|&&|\|\|)(rm|del|erase|rmdir|rd|remove-item|set-content|add-content|out-file|clear-content|move-item|rename-item|new-item|copy-item|chmod|chown|icacls|reg\s+add|reg\s+delete|format|diskpart|shutdown|restart-computer|git\s+(reset\s+--hard|clean|push\s+--force|push\s+-f|checkout\s+--|commit|merge|rebase|cherry-pick)|npm\s+publish|dotnet\s+nuget\s+push)\b|(?<!2)>{1,2}\s*[^\s&]",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex IsolatedExecutionRegex = new(
        @"(^|\s)(dotnet\s+(build|test|run|restore|format\s+--verify-no-changes)|pytest|python(\.exe)?|py\s|npm\s+(test|run\s+build|run\s+lint)|cargo\s+(build|test|check)|go\s+(build|test)|msbuild|cmake\s+--build|gradlew|mvn\s+(test|compile))\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ReadOnlyCommandRegex = new(
        @"^\s*(select-string|git\s+(status|diff|log|show|branch|rev-parse|ls-files|blame|tag|worktree\s+list)|dir|ls|get-childitem|get-content|cat|type|head|tail|rg|ripgrep|findstr|where(\.exe)?|which|pwd|get-location|tree|wc|stat|file)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly object _gate = new();
    private readonly string _rulesFilePath;
    private readonly HashSet<string> _sessionAllowKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<WorkspacePermissionRule> _workspaceRules = new();

    public GuidancePermissionRuleStore(string explicitFilePath)
    {
        _rulesFilePath = StemFiles.Given(explicitFilePath, nameof(explicitFilePath));
        LoadWorkspaceRules();
    }

    public string RulesFilePath => _rulesFilePath;

    /// <summary>
    /// Classifies a shell/CLI command into ReadOnlySafe, IsolatedExecution, or WriteAuthorization.
    /// Destructive/write patterns are ALWAYS evaluated first so piped or chained destructive commands
    /// can never be misclassified as safe.
    /// </summary>
    public static GuidanceRiskLevel ClassifyCommandRisk(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return GuidanceRiskLevel.ReadOnlySafe;
        }

        string trimmed = command.Trim();

        // 1. Destructive / write / redirection checks always take highest priority.
        if (DestructiveWriteRegex.IsMatch(trimmed))
        {
            return GuidanceRiskLevel.WriteAuthorization;
        }

        // 2. Build / test / runtime execution commands -> IsolatedExecution.
        if (IsolatedExecutionRegex.IsMatch(trimmed))
        {
            return GuidanceRiskLevel.IsolatedExecution;
        }

        // 3. Strictly read-only query commands -> ReadOnlySafe (when not chaining unknown commands).
        if (ReadOnlyCommandRegex.IsMatch(trimmed) && !trimmed.Contains(';') && !trimmed.Contains("&&", StringComparison.Ordinal))
        {
            return GuidanceRiskLevel.ReadOnlySafe;
        }

        // 4. Unknown commands default conservatively to IsolatedExecution.
        return GuidanceRiskLevel.IsolatedExecution;
    }

    /// <summary>
    /// Builds a stable, normalized permission key for a command or tool invocation.
    /// </summary>
    public static string NormalizeRuleKey(string? rawCommandOrTool)
    {
        if (string.IsNullOrWhiteSpace(rawCommandOrTool))
        {
            return "unknown";
        }

        return Regex.Replace(rawCommandOrTool.Trim(), @"\s+", " ").ToLowerInvariant();
    }

    /// <summary>
    /// Checks whether a command/tool is already auto-allowed for the given session or workspace.
    /// </summary>
    public PermissionCheckResult CheckPermission(string? sessionId, string? workspacePath, string commandOrToolKey, GuidanceRiskLevel? explicitRisk = null)
    {
        var risk = explicitRisk ?? ClassifyCommandRisk(commandOrToolKey);
        string ruleKey = NormalizeRuleKey(commandOrToolKey);

        lock (_gate)
        {
            if (!string.IsNullOrWhiteSpace(sessionId))
            {
                string sessionComposite = BuildSessionCompositeKey(sessionId, ruleKey);
                if (_sessionAllowKeys.Contains(sessionComposite))
                {
                    return new PermissionCheckResult(true, GuidanceOptionScope.SessionAlways, risk);
                }
            }

            string wsKey = NormalizeWorkspaceKey(workspacePath);
            if (!string.IsNullOrEmpty(wsKey))
            {
                bool matched = _workspaceRules.Any(r =>
                    string.Equals(r.WorkspaceKey, wsKey, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(r.RuleKey, ruleKey, StringComparison.OrdinalIgnoreCase) &&
                    r.MaxAllowedRisk >= risk);
                if (matched)
                {
                    return new PermissionCheckResult(true, GuidanceOptionScope.WorkspaceAlways, risk);
                }
            }
        }

        return new PermissionCheckResult(false, null, risk);
    }

    /// <summary>
    /// Records a user's permission decision for SessionAlways (in-memory) or WorkspaceAlways (persisted in LocalAppData).
    /// Once / SandboxDryRun / Reject / CustomInput do not create persistent allow rules.
    /// </summary>
    public void RecordDecision(
        string? sessionId,
        string? workspacePath,
        string commandOrToolKey,
        GuidanceOptionScope scope,
        GuidanceRiskLevel risk)
    {
        string ruleKey = NormalizeRuleKey(commandOrToolKey);

        if (scope == GuidanceOptionScope.SessionAlways && !string.IsNullOrWhiteSpace(sessionId))
        {
            lock (_gate)
            {
                _sessionAllowKeys.Add(BuildSessionCompositeKey(sessionId, ruleKey));
            }
            return;
        }

        if (scope == GuidanceOptionScope.WorkspaceAlways)
        {
            string wsKey = NormalizeWorkspaceKey(workspacePath);
            if (string.IsNullOrEmpty(wsKey))
            {
                return;
            }

            lock (_gate)
            {
                _workspaceRules.RemoveAll(r =>
                    string.Equals(r.WorkspaceKey, wsKey, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(r.RuleKey, ruleKey, StringComparison.OrdinalIgnoreCase));
                _workspaceRules.Add(new WorkspacePermissionRule(wsKey, ruleKey, risk, DateTimeOffset.UtcNow));
                SaveWorkspaceRulesLocked();
            }
        }
    }

    public IReadOnlyList<WorkspacePermissionRule> GetWorkspaceRules(string? workspacePath = null)
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(workspacePath))
            {
                return _workspaceRules.ToList();
            }

            string wsKey = NormalizeWorkspaceKey(workspacePath);
            return _workspaceRules
                .Where(r => string.Equals(r.WorkspaceKey, wsKey, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
    }

    public void ClearSessionRules(string? sessionId = null)
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(sessionId))
            {
                _sessionAllowKeys.Clear();
            }
            else
            {
                string prefix = sessionId.Trim() + "::";
                _sessionAllowKeys.RemoveWhere(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            }
        }
    }

    private static string BuildSessionCompositeKey(string sessionId, string ruleKey) =>
        $"{sessionId.Trim()}::{ruleKey}";

    private static string NormalizeWorkspaceKey(string? workspacePath)
    {
        if (string.IsNullOrWhiteSpace(workspacePath))
        {
            return string.Empty;
        }

        return workspacePath.Trim().TrimEnd('\\', '/').ToLowerInvariant();
    }

    private void LoadWorkspaceRules()
    {
        try
        {
            if (!File.Exists(_rulesFilePath))
            {
                return;
            }

            string json = File.ReadAllText(_rulesFilePath, Encoding.UTF8);
            var parsed = JsonSerializer.Deserialize<List<WorkspacePermissionRule>>(json, JsonOptions);
            if (parsed is not null)
            {
                lock (_gate)
                {
                    _workspaceRules.Clear();
                    _workspaceRules.AddRange(parsed);
                }
            }
        }
        catch
        {
            // Ignore malformed file safely and start fresh in memory.
        }
    }

    private void SaveWorkspaceRulesLocked()
    {
        StemFiles.Write(Path.GetDirectoryName(_rulesFilePath)!, _rulesFilePath, JsonSerializer.Serialize(_workspaceRules, JsonOptions));
    }
}

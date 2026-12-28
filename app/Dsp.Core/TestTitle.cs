namespace DuplexScanPDF.Dsp;

/// <summary>S6.83i (I4 A, the user 2026-12-25): a window opened by an automated test says so in its title. The test suite sets
/// LEAF_TEST_TITLE (for example "LeafStudio-測試-筆記"); otherwise the title is unchanged.</summary>
public static class TestTitle
{
    public const string Variable = "LEAF_TEST_TITLE";

    public static string Of(string title) =>
        Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } test ? test + " · " + title : title;
}

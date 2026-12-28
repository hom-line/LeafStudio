using System.Collections;
using System.Diagnostics.CodeAnalysis;

// S6.60 (F5 A): just enough of xUnit's names for the tests that come from Leaf Stem, so that no package is needed.
namespace Xunit
{
    [AttributeUsage(AttributeTargets.Method)]
    public class FactAttribute : Attribute;

    public sealed class TheoryAttribute : FactAttribute;

    [AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
    public sealed class InlineDataAttribute(params object?[]? data) : Attribute
    {
        public object?[] Data { get; } = data ?? [null];
    }

    public sealed class AssertException(string message) : Exception(message);

    /// <summary>S6.60: something that the test needs is not on this computer. Counted apart, never as passed.</summary>
    public sealed class NotRunException(string why) : Exception(why);

    public static class Assert
    {
        private static string Show(object? value) => value switch
        {
            null => "null",
            string s => "\"" + s + "\"",
            IEnumerable all => "[" + string.Join(", ", all.Cast<object?>().Take(12)) + "]",
            _ => value.ToString() ?? "",
        };

        private static void Check([DoesNotReturnIf(false)] bool good, string message)
        {
            if (!good) throw new AssertException(message);
        }

        private static bool Alike(object? a, object? b)
        {
            if (Equals(a, b)) return true;
            if (a is null or string || b is null or string) return false;
            if (a is not IEnumerable x || b is not IEnumerable y) return false;
            var left = x.Cast<object?>().ToList();
            var right = y.Cast<object?>().ToList();
            return left.Count == right.Count && left.Zip(right).All(p => Alike(p.First, p.Second));
        }

        public static void Equal<T>(T expected, T actual) => Check(Alike(expected, actual), $"Equal: expected {Show(expected)}, got {Show(actual)}");
        public static void Equal<T>(IEnumerable<T>? expected, IEnumerable<T>? actual) => Check(Alike(expected, actual), $"Equal: expected {Show(expected)}, got {Show(actual)}");
        public static void Equal(string? expected, string? actual) => Check(expected == actual, $"Equal: expected {Show(expected)}, got {Show(actual)}");
        public static void Equal(string? expected, string? actual, bool ignoreCase) => Check(string.Equals(expected, actual, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal), $"Equal: expected {Show(expected)}, got {Show(actual)}");
        public static void Equal<T>(T expected, T actual, IEqualityComparer<T> how) => Check(how.Equals(expected, actual), $"Equal: expected {Show(expected)}, got {Show(actual)}");
        public static void Equal(double expected, double actual, int precision) => Check(Math.Round(expected, precision) == Math.Round(actual, precision), $"Equal: expected {expected}, got {actual}");
        public static void NotEqual<T>(T expected, T actual) => Check(!Alike(expected, actual), "NotEqual: " + Show(actual));
        public static void Same<T>(T expected, T actual) where T : class? => Check(ReferenceEquals(expected, actual), "Same: not the same object");
        public static void True([DoesNotReturnIf(false)] bool value, string? message = null) => Check(value, message ?? "True: was false");
        public static void False([DoesNotReturnIf(true)] bool value, string? message = null) => Check(!value, message ?? "False: was true");
        public static void True([DoesNotReturnIf(false)] bool? value, string? message = null) => Check(value == true, message ?? "True: was not true");
        public static void False([DoesNotReturnIf(true)] bool? value, string? message = null) => Check(value == false, message ?? "False: was not false");
        [DoesNotReturn]
        public static void Fail(string message) => throw new AssertException(message);
        public static void NotNull([NotNull] object? value) => Check(value is not null, "NotNull: was null");
        public static void Null(object? value) => Check(value is null, "Null: " + Show(value));
        public static void Contains(string part, string? text) => Contains(part, text, StringComparison.Ordinal);
        public static void Contains(string part, string? text, StringComparison how) => Check(text?.Contains(part, how) == true, $"Contains: {Show(part)} not in {Show(text)}");
        public static void Contains(string item, IEnumerable<string> all) => Check(all.Contains(item), $"Contains: {Show(item)} not in {Show(all)}");
        public static void Contains<T>(T item, IEnumerable<T> all) => Check(all.Any(x => Alike(x, item)), $"Contains: {Show(item)} not in {Show(all)}");
        public static void Contains<T>(T item, IEnumerable<T> all, IEqualityComparer<T> how) => Check(all.Contains(item, how), $"Contains: {Show(item)} not in {Show(all)}");
        public static void Contains<T>(IEnumerable<T> all, Predicate<T> which) => Check(all.Any(x => which(x)), "Contains: no match in " + Show(all));
        public static void DoesNotContain(string part, string? text) => Check(text?.Contains(part, StringComparison.Ordinal) != true, $"DoesNotContain: {Show(part)} in {Show(text)}");
        public static void DoesNotContain(string part, string? text, StringComparison how) => Check(text?.Contains(part, how) != true, $"DoesNotContain: {Show(part)} in {Show(text)}");
        public static void DoesNotContain<T>(T item, IEnumerable<T> all) => Check(!all.Any(x => Alike(x, item)), "DoesNotContain: " + Show(item));
        public static void DoesNotContain(string item, IEnumerable<string> all) => Check(!all.Contains(item), "DoesNotContain: " + Show(item));
        public static void DoesNotContain<T>(IEnumerable<T> all, Predicate<T> which) => Check(!all.Any(x => which(x)), "DoesNotContain: there is a match");
        public static void Empty(IEnumerable all) => Check(!all.Cast<object?>().Any(), "Empty: " + Show(all));
        public static void NotEmpty(IEnumerable all) => Check(all.Cast<object?>().Any(), "NotEmpty: is empty");
        public static void StartsWith(string part, string? text, StringComparison how) => Check(text?.StartsWith(part, how) == true, $"StartsWith: {Show(part)}, got {Show(text)}");
        public static void StartsWith(string part, string? text) => Check(text?.StartsWith(part, StringComparison.Ordinal) == true, $"StartsWith: {Show(part)}, got {Show(text)}");
        public static void EndsWith(string part, string? text, StringComparison how) => Check(text?.EndsWith(part, how) == true, $"EndsWith: {Show(part)}, got {Show(text)}");
        public static void EndsWith(string part, string? text) => Check(text?.EndsWith(part, StringComparison.Ordinal) == true, $"EndsWith: {Show(part)}, got {Show(text)}");

        public static T Single<T>(IEnumerable<T> all)
        {
            var list = all.ToList();
            Check(list.Count == 1, "Single: there are " + list.Count);
            return list[0];
        }

        public static T Single<T>(IEnumerable<T> all, Predicate<T> which) => Single(all.Where(x => which(x)));

        public static void Single(IEnumerable<string> all, string item) => Check(all.Count(x => x == item) == 1, "Single: " + Show(item));

        public static void All<T>(IEnumerable<T> all, Action<T> check)
        {
            foreach (T item in all) check(item);
        }

        /// <summary>Like xUnit: exactly this exception, not one derived from it.</summary>
        public static T Throws<T>(Action run) where T : Exception
        {
            try { run(); }
            catch (Exception e) when (e.GetType() == typeof(T)) { return (T)e; }
            catch (Exception e) { throw new AssertException($"Throws: expected {typeof(T).Name}, got {e.GetType().Name}: {e.Message}"); }
            throw new AssertException($"Throws: expected {typeof(T).Name}, got nothing");
        }

        public static T Throws<T>(Func<object?> run) where T : Exception => Throws<T>(() => { _ = run(); });

        public static async Task<T> ThrowsAsync<T>(Func<Task> run) where T : Exception
        {
            try { await run().ConfigureAwait(false); }
            catch (Exception e) when (e.GetType() == typeof(T)) { return (T)e; }
            catch (Exception e) { throw new AssertException($"Throws: expected {typeof(T).Name}, got {e.GetType().Name}: {e.Message}"); }
            throw new AssertException($"Throws: expected {typeof(T).Name}, got nothing");
        }
    }
}

namespace Xunit.Abstractions
{
    public interface ITestOutputHelper
    {
        void WriteLine(string message);
    }

    /// <summary>What a test writes is shown under its name.</summary>
    internal sealed class ConsoleOutput : ITestOutputHelper
    {
        public void WriteLine(string message) => Console.WriteLine("     " + message);
    }
}

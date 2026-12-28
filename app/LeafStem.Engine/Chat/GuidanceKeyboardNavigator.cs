// From Leaf Stem v5.4.0 (3cade0c), S6.60.
namespace LeafStem.Engine.Chat;

/// <summary>
/// Logical keyboard actions accepted by <see cref="GuidanceKeyboardNavigator"/>.
/// </summary>
public enum GuidanceKeyAction
{
    MoveUp,
    MoveDown,
    SelectNumber,
    ToggleMultiSelect,
    Confirm,
    Skip,
    ToggleInlineEdit
}

/// <summary>
/// Immutable state snapshot of a keyboard-driven guidance card.
/// </summary>
public sealed record GuidanceNavigatorState(
    int OptionCount,
    int FocusedIndex,
    bool AllowMultiSelect,
    bool AllowInlineEdit,
    bool IsInlineEditing,
    bool DirectSubmitOnNumberKey,
    IReadOnlyCollection<int> CheckedIndices,
    int LastPressedNumberIndex = -1);

/// <summary>
/// Outcome of applying a single keyboard action to <see cref="GuidanceNavigatorState"/>.
/// </summary>
public sealed record GuidanceNavigationResult(
    GuidanceNavigatorState NextState,
    bool ShouldSubmit,
    bool ShouldSkip,
    bool Handled);

/// <summary>
/// Pure, deterministic keyboard navigation state machine for <c>LeafGuidanceCardControl</c>.
/// Supports Up/Down wrap movement, 1-9 direct index jump (with configurable DirectSubmitOnNumberKey
/// and safe double-tap confirmation), Space multi-select toggle, Enter confirm, Esc skip, and E inline edit toggle.
/// </summary>
public static class GuidanceKeyboardNavigator
{
    public static GuidanceNavigatorState CreateInitial(
        int optionCount,
        bool allowMultiSelect = false,
        bool allowInlineEdit = false,
        bool directSubmitOnNumberKey = false)
    {
        int clampedCount = Math.Max(0, optionCount);
        int focused = clampedCount > 0 ? 0 : -1;
        return new GuidanceNavigatorState(
            OptionCount: clampedCount,
            FocusedIndex: focused,
            AllowMultiSelect: allowMultiSelect,
            AllowInlineEdit: allowInlineEdit,
            IsInlineEditing: false,
            DirectSubmitOnNumberKey: directSubmitOnNumberKey,
            CheckedIndices: Array.Empty<int>(),
            LastPressedNumberIndex: -1);
    }

    public static GuidanceNavigationResult HandleKey(
        GuidanceNavigatorState state,
        GuidanceKeyAction action,
        int numberOneBased = 0)
    {
        ArgumentNullException.ThrowIfNull(state);

        switch (action)
        {
            case GuidanceKeyAction.Skip:
                if (state.IsInlineEditing)
                {
                    // Esc inside inline edit exits inline editing first without skipping the card.
                    return new GuidanceNavigationResult(
                        state with { IsInlineEditing = false, LastPressedNumberIndex = -1 },
                        ShouldSubmit: false,
                        ShouldSkip: false,
                        Handled: true);
                }

                return new GuidanceNavigationResult(
                    state with { LastPressedNumberIndex = -1 },
                    ShouldSubmit: false,
                    ShouldSkip: true,
                    Handled: true);

            case GuidanceKeyAction.ToggleInlineEdit:
                if (!state.AllowInlineEdit)
                {
                    return new GuidanceNavigationResult(state, false, false, Handled: false);
                }

                return new GuidanceNavigationResult(
                    state with { IsInlineEditing = !state.IsInlineEditing, LastPressedNumberIndex = -1 },
                    ShouldSubmit: false,
                    ShouldSkip: false,
                    Handled: true);

            case GuidanceKeyAction.MoveUp:
                if (state.OptionCount <= 0)
                {
                    return new GuidanceNavigationResult(state, false, false, Handled: false);
                }

                int prev = state.FocusedIndex <= 0 ? state.OptionCount - 1 : state.FocusedIndex - 1;
                return new GuidanceNavigationResult(
                    state with { FocusedIndex = prev, LastPressedNumberIndex = -1 },
                    ShouldSubmit: false,
                    ShouldSkip: false,
                    Handled: true);

            case GuidanceKeyAction.MoveDown:
                if (state.OptionCount <= 0)
                {
                    return new GuidanceNavigationResult(state, false, false, Handled: false);
                }

                int next = state.FocusedIndex < 0 || state.FocusedIndex >= state.OptionCount - 1
                    ? 0
                    : state.FocusedIndex + 1;
                return new GuidanceNavigationResult(
                    state with { FocusedIndex = next, LastPressedNumberIndex = -1 },
                    ShouldSubmit: false,
                    ShouldSkip: false,
                    Handled: true);

            case GuidanceKeyAction.SelectNumber:
                if (numberOneBased < 1 || numberOneBased > state.OptionCount)
                {
                    return new GuidanceNavigationResult(state, false, false, Handled: false);
                }

                int targetIdx = numberOneBased - 1;
                if (state.AllowMultiSelect)
                {
                    var toggled = ToggleChecked(state.CheckedIndices, targetIdx);
                    return new GuidanceNavigationResult(
                        state with
                        {
                            FocusedIndex = targetIdx,
                            CheckedIndices = toggled,
                            LastPressedNumberIndex = -1
                        },
                        ShouldSubmit: false,
                        ShouldSkip: false,
                        Handled: true);
                }

                // Single-select: direct submit if preference enabled OR user double-tapped the same number key.
                bool shouldDirectSubmit = state.DirectSubmitOnNumberKey ||
                                          (state.FocusedIndex == targetIdx && state.LastPressedNumberIndex == targetIdx);
                return new GuidanceNavigationResult(
                    state with
                    {
                        FocusedIndex = targetIdx,
                        LastPressedNumberIndex = shouldDirectSubmit ? -1 : targetIdx
                    },
                    ShouldSubmit: shouldDirectSubmit,
                    ShouldSkip: false,
                    Handled: true);

            case GuidanceKeyAction.ToggleMultiSelect:
                if (!state.AllowMultiSelect || state.FocusedIndex < 0 || state.FocusedIndex >= state.OptionCount)
                {
                    return new GuidanceNavigationResult(state, false, false, Handled: false);
                }

                var updatedChecked = ToggleChecked(state.CheckedIndices, state.FocusedIndex);
                return new GuidanceNavigationResult(
                    state with { CheckedIndices = updatedChecked, LastPressedNumberIndex = -1 },
                    ShouldSubmit: false,
                    ShouldSkip: false,
                    Handled: true);

            case GuidanceKeyAction.Confirm:
                if (state.OptionCount <= 0)
                {
                    return new GuidanceNavigationResult(state, false, false, Handled: false);
                }

                return new GuidanceNavigationResult(
                    state with { IsInlineEditing = false, LastPressedNumberIndex = -1 },
                    ShouldSubmit: true,
                    ShouldSkip: false,
                    Handled: true);

            default:
                return new GuidanceNavigationResult(state, false, false, Handled: false);
        }
    }

    /// <summary>
    /// Resolves the final selected 0-based option indices on Confirm.
    /// In multi-select mode, falls back to the currently focused option if none are explicitly checked.
    /// </summary>
    public static IReadOnlyList<int> ResolveSelectedIndices(GuidanceNavigatorState state)
    {
        if (state.OptionCount <= 0)
        {
            return Array.Empty<int>();
        }

        if (state.AllowMultiSelect)
        {
            var valid = state.CheckedIndices
                .Where(i => i >= 0 && i < state.OptionCount)
                .Distinct()
                .OrderBy(i => i)
                .ToList();
            if (valid.Count > 0)
            {
                return valid;
            }
        }

        return state.FocusedIndex >= 0 && state.FocusedIndex < state.OptionCount
            ? [state.FocusedIndex]
            : [0];
    }

    private static IReadOnlyCollection<int> ToggleChecked(IReadOnlyCollection<int> current, int index)
    {
        var set = new SortedSet<int>(current);
        if (!set.Add(index))
        {
            set.Remove(index);
        }

        return set.ToList();
    }
}

using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;

namespace DuplexScanPDF.Shell.UI.Design;

/// <summary>Guards an asynchronous reply with the view's attachment and, when supplied, its document identity.</summary>
public static class ViewContinuation
{
    private sealed class Lifetime
    {
        public int AttachmentsEnded;
    }

    private static readonly ConditionalWeakTable<Control, Lifetime> Lifetimes = new();

    public static Func<bool> Capture(Control view) => Capture(view, static () => true);

    public static Func<bool> Capture<T>(Control view, Func<T> context)
    {
        var lifetime = Lifetimes.GetValue(view, control =>
        {
            var state = new Lifetime();
            control.DetachedFromVisualTree += (_, _) => state.AttachmentsEnded++;
            control.PropertyChanged += (_, args) =>
            {
                if (args.Property == Visual.IsVisibleProperty && !control.IsVisible)
                    state.AttachmentsEnded++;
            };
            return state;
        });
        int attachment = lifetime.AttachmentsEnded;
        var value = context();
        return () => attachment == lifetime.AttachmentsEnded && view.IsEffectivelyVisible &&
            EqualityComparer<T>.Default.Equals(value, context());
    }
}

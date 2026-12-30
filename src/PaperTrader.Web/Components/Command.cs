using Microsoft.Extensions.Localization;
using PaperTrader.Core;

namespace PaperTrader.Web.Components;

public sealed record Notice(string Text, bool Failed);

/// <summary>Sends one order at a time to the engine, and keeps what to tell the user about it.</summary>
public sealed class Command
{
    public bool Busy { get; private set; }
    public Notice? Notice { get; private set; }

    public void Clear() => Notice = null;

    /// <param name="done">What to say afterwards; nothing when the page itself already shows it.</param>
    public async Task RunAsync(IStringLocalizer L, Func<Task> order, Func<string>? done = null)
    {
        if (Busy) return;
        (Busy, Notice) = (true, null);
        try
        {
            await order();
            if (done is not null) Notice = new Notice(done(), false);
        }
        catch (OrderRejectedException e) { Notice = new Notice(L[e.Template, e.Values], true); }
        finally { Busy = false; }
    }
}

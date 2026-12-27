using System.Globalization;
using Microsoft.AspNetCore.Components;
using PaperTrader.Web.Trading;

namespace PaperTrader.Web.Components;

/// <summary>A page that shows the account and follows every change to it.</summary>
public abstract class EnginePage : ComponentBase, IDisposable
{
    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;

    [Inject] protected TradingEngine Engine { get; set; } = default!;

    protected override void OnInitialized() => Engine.Changed += Refresh;

    public virtual void Dispose()
    {
        Engine.Changed -= Refresh;
        GC.SuppressFinalize(this);
    }

    // The engine calls this on its own thread, which doesn't know the visitor's language. Being async keeps the
    // change of culture inside this method.
    private void Refresh() => _ = InvokeAsync(async () =>
    {
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = _culture;
        StateHasChanged();
        await Task.CompletedTask;
    });
}

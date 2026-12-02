namespace ProdKeeper;

public abstract class WorkspaceView(ContentPage host) : ContentView
{
    protected ContentPage Host { get; } = host;

    internal virtual void Deactivate() { }
}

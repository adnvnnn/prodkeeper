namespace ProdKeeper;

public abstract class WorkspaceView(ContentPage host) : ContentView
{
    protected ContentPage Host { get; } = host;

    protected readonly Label FormError = new() { IsVisible = false };

    protected void Edit(string title, View content, Action? cancel = null)
    {
        FormError.IsVisible = false;
        ((MainPage)Host).OpenEditor(title, cancel, content, FormError);
    }

    protected void ShowError(Exception error)
    {
        FormError.Text = error.Message;
        FormError.IsVisible = true;
    }

    protected void FinishEdit() => ((MainPage)Host).FinishEditor();

    protected static Button CommandButton(string text, Action command)
    {
        var button = new Button { Text = text };
        button.Clicked += (_, _) => command();
        return button;
    }

    internal virtual void Deactivate() { }
}

namespace ProdKeeper;

public abstract class WorkspaceView(ContentPage host) : ContentView
{
    protected ContentPage Host { get; } = host;

    protected readonly Label FormError = new() { Style = WorkspaceStyle.Get("DialogMessage"), Text = "" };

    protected Task<string?> PromptAsync(string title, string label, string accept = "OK",
        Func<string, string?>? validate = null) =>
        ((MainPage)Host).PromptFieldAsync(title, label, accept, validate);

    protected void Edit(string title, View content, Action? cancel = null)
    {
        FormError.Text = "";
        ((MainPage)Host).OpenEditor(title, cancel, content, FormError);
    }

    protected void ShowError(Exception error)
    {
        FormError.Text = error.Message;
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

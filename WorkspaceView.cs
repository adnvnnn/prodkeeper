namespace ProdKeeper;

public abstract class WorkspaceView(ContentPage host) : ContentView
{
    internal View? HeaderAction { get; private protected set; }

    protected ContentPage Host { get; } = host;

    protected Task<bool> ShowAlertAsync(string title, string message, string accept, string cancel) =>
        ((MainPage)Host).ShowAlertAsync(title, message, accept, cancel);

    protected readonly Label FormError = new() { Style = WorkspaceStyle.Get("DialogMessage"), Text = "" };

    protected Task<string?> PromptAsync(string title, string label, string accept = "OK",
        Func<string, string?>? validate = null) =>
        ((MainPage)Host).PromptFieldAsync(title, label, accept, validate);

    protected void Edit(string title, View content, Action? cancel = null)
    {
        FormError.Text = "";
        ((MainPage)Host).OpenEditor(title, cancel, content, FormError);
    }

    protected void ShowDialog(string title, params View[] controls) => ((MainPage)Host).ShowDialog(title, controls);
    protected void ShowDialog(string title, double maxWidth, params View[] controls) => ((MainPage)Host).ShowDialog(title, maxWidth, controls);
    protected void CloseDialog() => ((MainPage)Host).CloseDialog();
    protected Button ActionButton(string caption, Action action, string? style = null) => ((MainPage)Host).ActionButton(caption, action, style);

    protected void ShowError(Exception error)
    {
        FormError.Text = error.Message;
    }

    protected void FinishEdit() => ((MainPage)Host).FinishEditor();

    protected View EditorFooter(Button submit) => ((MainPage)Host).EditorFooter(submit);

    protected static Button CommandButton(string text, Action command)
    {
        var button = new Button { Text = text };
        button.Clicked += (_, _) => command();
        return button;
    }

    internal virtual void Deactivate() { }
}

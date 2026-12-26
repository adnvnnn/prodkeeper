using ProdKeeper.Core;
using static ProdKeeper.WorkspaceStyle;

namespace ProdKeeper;

public sealed partial class GitPage
{
    private readonly VerticalStackLayout graph = new() { Spacing = 0, IsVisible = false };

    // Git orders the lanes, including transitions between merge parents.
    private sealed class Lane(string symbols) : IDrawable
    {
        private static readonly Color[] Palette =
            [Color.FromArgb("#408CD4"), Color.FromArgb("#27A17F"), Color.FromArgb("#B478D0"), Color.FromArgb("#CC8132")];

        public void Draw(ICanvas canvas, RectF bounds)
        {
            canvas.StrokeSize = 2;
            for (var i = 0; i < symbols.Length; i++)
            {
                float x = i * 9 + 8;
                var y = bounds.Height / 2;
                canvas.StrokeColor = canvas.FillColor = Palette[(i / 2) % Palette.Length];
                switch (symbols[i])
                {
                    case '|': canvas.DrawLine(x, 0, x, bounds.Height); break;
                    case '*':
                        canvas.DrawLine(x, 0, x, bounds.Height);
                        canvas.FillCircle(x, y, 5);
                        break;
                    case '/': canvas.DrawLine(x + 9, 0, x - 9, bounds.Height); break;
                    case '\\': canvas.DrawLine(x - 9, 0, x + 9, bounds.Height); break;
                    case '_': case '-': canvas.DrawLine(x - 5, y, x + 5, y); break;
                    case '.': canvas.DrawLine(x - 5, y, x, y); canvas.DrawLine(x, y, x, bounds.Height); break;
                }
            }
        }
    }

    private async Task<string> DrawHistory(CancellationToken token)
    {
        var data = await GitStatus.InvokeAsync(directory, ["log", "--graph", "--all", "--decorate=short",
            "--no-color", "-100", "--format=%x09%H%x09%h  %cs  %s%d"], token);
        graph.Clear();
        var visible = 0;
        foreach (var line in data.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            token.ThrowIfCancellationRequested();
            var columns = line.TrimEnd('\r').Split('\t', 3);
            var row = new Grid
            {
                HeightRequest = columns.Length == 3 ? 34 : 14,
                ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)]
            };
            row.Add(new GraphicsView { Drawable = new Lane(columns[0]), WidthRequest = columns[0].Length * 9 + 8, InputTransparent = true });
            if (columns.Length == 3)
            {
                var name = new Label
                {
                    Text = columns[2], FontSize = 13, MaxLines = 1,
                    LineBreakMode = LineBreakMode.TailTruncation, VerticalOptions = LayoutOptions.Center
                };
                row.Add(name, 1);
                ToolTipProperties.SetText(row, columns[2]);
                var tap = new TapGestureRecognizer();
                tap.Tapped += async (_, _) =>
                {
                    if (active != null || preparing) return;
                    preparing = true;
                    try { await ShowCommitDetails(columns[1]); }
                    catch (Exception error) { SetOutput(output, error.Message, true); }
                    finally { preparing = false; }
                };
                row.GestureRecognizers.Add(tap);
                var hover = new PointerGestureRecognizer();
                hover.PointerEntered += (_, _) => row.SetAppThemeColor(BackgroundColorProperty,
                    Color.FromArgb("#ECECEF"), Color.FromArgb("#3C3C3F"));
                hover.PointerExited += (_, _) => row.BackgroundColor = Colors.Transparent;
                row.GestureRecognizers.Add(hover);
            }
            graph.Add(row);
            if (++visible % 14 == 0) await Task.Delay(1, token);
        }
        graph.IsVisible = visible > 0;
        return visible == 0 ? "No commits yet." : "";
    }

    private async Task ShowCommitDetails(string id)
    {
        var data = await GitStatus.InvokeAsync(directory, ["show", "--no-color", "--format=fuller", "--stat",
            "--patch", "--diff-merges=first-parent", id, "--"], default, raw: false);
        if (!IsLoaded || Page.EditorVisible) return;
        var start = data.IndexOf("\ndiff --git ", StringComparison.Ordinal);
        var content = new VerticalStackLayout { Spacing = 10 };
        content.Add(new Label { FontFamily = "Consolas", FontSize = 13, Text = start < 0 ? data : data[..start] });
        if (start >= 0)
            content.Add(Output(new Label { FontFamily = "Consolas", Text = data[(start + 1)..] }));
        Page.OpenEditor($"Commit {id[..8]}", 920, null, content);
    }
}

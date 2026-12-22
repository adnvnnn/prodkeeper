namespace ProdKeeper;

internal static class WorkspaceStyle
{
    internal static Style Get(string key) => (Style)Application.Current!.Resources[key];

    internal static BoxView Divider()
    {
        var rule = new BoxView { HeightRequest = 1, VerticalOptions = LayoutOptions.End, InputTransparent = true };
        rule.SetAppThemeColor(BoxView.ColorProperty, Color.FromArgb("#D8D8D8"), Color.FromArgb("#555555"));
        return rule;
    }

    internal static Border Panel(View content, Thickness padding = default, bool raised = false) => new()
    {
        Style = Get(raised ? "RaisedSurface" : "Surface"),
        VerticalOptions = LayoutOptions.Start,
        Padding = padding,
        Content = content
    };

    internal static View Section(string title, params View[] controls)
    {
        var content = new VerticalStackLayout { Spacing = 12 };
        if (title.Length > 0)
            content.Children.Add(new Label { Text = title, FontAttributes = FontAttributes.Bold });
        foreach (var control in controls)
            content.Children.Add(control);
        return Panel(content, new Thickness(16, 14));
    }

    internal static VerticalStackLayout Stack(params View[] sections)
    {
        var content = new VerticalStackLayout { Spacing = 12 };
        foreach (var section in sections)
            content.Children.Add(section);
        return content;
    }

    internal static Button DialogAction(Button button)
    {
        button.Style = Get("DialogPrimary");
        button.HorizontalOptions = LayoutOptions.End;
        button.Margin = new Thickness(0, 8, 0, 0);
        return button;
    }

    internal static FlexLayout Actions(params View[] controls)
    {
        var actions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center };
        foreach (var control in controls)
        {
            control.Margin = new Thickness(0, 0, 8, 4);
            actions.Children.Add(control);
        }
        return actions;
    }

    internal static Grid AdaptiveGrid(IReadOnlyList<View> items, double minimumWidth)
    {
        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
        foreach (var item in items)
            grid.Children.Add(item);

        void ArrangeItems()
        {
            var columns = Math.Max(1, (int)((grid.Width + grid.ColumnSpacing) / (minimumWidth + grid.ColumnSpacing)));
            if (columns == grid.ColumnDefinitions.Count)
                return;
            grid.ColumnDefinitions.Clear();
            grid.RowDefinitions.Clear();
            for (var column = 0; column < columns; column++)
                grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            for (var i = 0; i < items.Count; i++)
            {
                if (i % columns == 0)
                    grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                Grid.SetRow(items[i], i / columns);
                Grid.SetColumn(items[i], i % columns);
            }
        }

        ArrangeItems();
        grid.SizeChanged += (_, _) => ArrangeItems();
        return grid;
    }

    internal static void AlignToolbar(View item)
    {
        item.VerticalOptions = LayoutOptions.Center;
        if (item is Button or Picker or DatePicker or Entry)
            item.HeightRequest = 40;
        if (item is not Layout layout || item is not (HorizontalStackLayout or FlexLayout))
            return;

        foreach (var child in layout.Children.OfType<View>())
        {
            if (item is FlexLayout)
                child.Margin = new Thickness(child.Margin.Left, 2, child.Margin.Right, 2);
            AlignToolbar(child);
        }
    }

    internal static View Toolbar(View filters, View commands, bool embedded = false)
    {
        AlignToolbar(filters);
        AlignToolbar(commands);
        var bar = new Grid
        {
            ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)],
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto)],
            ColumnSpacing = 12
        };
        commands.HorizontalOptions = LayoutOptions.End;
        bar.Add(filters);
        bar.Add(commands, 1);
        bar.SizeChanged += (_, _) =>
        {
            var compact = bar.Width < 660;
            Grid.SetColumnSpan(filters, compact ? 2 : 1);
            Grid.SetRow(commands, compact ? 1 : 0);
            Grid.SetColumn(commands, compact ? 0 : 1);
            Grid.SetColumnSpan(commands, compact ? 2 : 1);
            bar.RowSpacing = compact ? 8 : 0;
        };
        return embedded ? bar : Panel(bar, new Thickness(14, 9));
    }

    internal static View Output(Label label, bool scrollable = false)
    {
        View content = label;
        if (scrollable)
        {
            var scroll = new ScrollView { Content = label, MaximumHeightRequest = 300 };
            label.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(Label.Text) && scroll.IsLoaded)
                    _ = scroll.ScrollToAsync(label, ScrollToPosition.End, false);
            };
            content = scroll;
        }
        var panel = Panel(content, new Thickness(14, 12), raised: true);
        panel.SetAppThemeColor(VisualElement.BackgroundColorProperty, Color.FromArgb("#E4E4E4"), Color.FromArgb("#191919"));
        label.FontSize = 12.5;
        label.LineBreakMode = LineBreakMode.CharacterWrap;
        panel.SetBinding(VisualElement.IsVisibleProperty, new Binding(nameof(Label.Text), source: label,
            converter: new HasTextConverter()));
        return panel;
    }

    private sealed class HasTextConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
            value is string { Length: > 0 };

        public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
            throw new NotSupportedException();
    }
}

namespace ProdKeeper;

internal static class WorkspaceStyle
{
    internal static Style Get(string key) => (Style)Application.Current!.Resources[key];

    internal static BoxView Divider()
    {
        var rule = new BoxView { HeightRequest = 1, VerticalOptions = LayoutOptions.End, InputTransparent = true };
        rule.SetAppThemeColor(BoxView.ColorProperty, Color.FromArgb("#E5E5E9"), Color.FromArgb("#1E1E22"));
        return rule;
    }

    internal static void HoverRow(View row)
    {
        var pointer = new PointerGestureRecognizer();
        pointer.PointerEntered += (_, _) => row.SetAppThemeColor(VisualElement.BackgroundColorProperty,
            Color.FromArgb("#F6F6F8"), Color.FromArgb("#151518"));
        pointer.PointerExited += (_, _) => row.ClearValue(VisualElement.BackgroundColorProperty);
        row.GestureRecognizers.Add(pointer);
    }

    internal static void HoverCard(Border card, View target)
    {
        var pointer = new PointerGestureRecognizer();
        pointer.PointerEntered += (_, _) => card.SetAppTheme<Brush>(Border.StrokeProperty,
            new SolidColorBrush(Color.FromArgb("#D3D3DA")), new SolidColorBrush(Color.FromArgb("#2B2B31")));
        pointer.PointerExited += (_, _) => card.ClearValue(Border.StrokeProperty);
        target.GestureRecognizers.Add(pointer);
    }

    internal static Border Panel(View content, Thickness padding = default, bool raised = false) => new()
    {
        Style = Get(raised ? "RaisedSurface" : "Surface"),
        Padding = padding,
        Content = content
    };

    internal static View Section(string title, params View[] controls)
    {
        var content = new VerticalStackLayout { Spacing = 10 };
        if (title.Length > 0)
            content.Children.Add(new Label { Text = title, FontAttributes = FontAttributes.Bold });
        foreach (var control in controls)
            content.Children.Add(control);
        return Panel(content, new Thickness(18, 16));
    }

    internal static VerticalStackLayout Stack(params View[] sections)
    {
        var content = new VerticalStackLayout { Spacing = 14 };
        foreach (var section in sections)
            content.Children.Add(section);
        return content;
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

    internal static View Output(Label label, bool scrollable = false)
    {
        View content = label;
        if (scrollable)
        {
            var scroll = new ScrollView { Content = label, HeightRequest = 300 };
            label.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(Label.Text) && scroll.IsLoaded)
                    _ = scroll.ScrollToAsync(label, ScrollToPosition.End, false);
            };
            content = scroll;
        }
        var panel = Panel(content, new Thickness(14, 12), raised: true);
        panel.SetAppThemeColor(VisualElement.BackgroundColorProperty, Color.FromArgb("#EBEBEE"), Color.FromArgb("#060607"));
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

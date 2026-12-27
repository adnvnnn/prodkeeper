namespace ProdKeeper;

internal static class WorkspaceStyle
{
    internal static Style Get(string key) => (Style)Application.Current!.Resources[key];

    internal static Label Caption(string text, double size = 12.5)
    {
        var label = new Label { Text = text, FontSize = size };
        label.SetAppThemeColor(Label.TextColorProperty, Color.FromArgb("#595959"), Color.FromArgb("#B9B9B9"));
        return label;
    }

    private static readonly BindableProperty ErrorLabelProperty =
        BindableProperty.CreateAttached("ErrorLabel", typeof(Label), typeof(WorkspaceStyle), null);

    internal static void FieldError(View input, string message)
    {
        if (input.GetValue(ErrorLabelProperty) is not Label error)
        {
            // Folder and password inputs share a grid with an action button.
            var row = input.Parent is Grid grid ? (View)grid : input;
            if (row.Parent is not VerticalStackLayout stack)
                throw new InvalidOperationException("Field errors require a stacked field.");
            error = new Label { Style = Get("DialogMessage"), Text = "" };
            stack.Children.Insert(stack.Children.IndexOf(row) + 1, error);
            input.SetValue(ErrorLabelProperty, error);
            input.Unloaded += (_, _) => error.Text = "";
            input.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName is nameof(InputView.Text) or nameof(Picker.SelectedIndex)
                    or nameof(DatePicker.Date) or nameof(View.IsVisible))
                    error.Text = "";
            };
        }
        error.Text = message;
    }

    internal static void ClearFieldError(View input)
    {
        if (input.GetValue(ErrorLabelProperty) is Label error)
            error.Text = "";
    }

    internal static string ResultText(string state) => state switch
    {
        "ok" => "Success", "fail" => "Failed", "cancel" or "killed" => "Stopped",
        "running" => "Running", _ => state
    };

    internal static void ApplyStatusColor(BindableObject target, BindableProperty property, string state)
    {
        var (light, dark) = state switch
        {
            "ok" => ("#15733B", "#65DC93"),
            "fail" or "bad" => ("#B42318", "#FF8982"),
            "warn" => ("#A14700", "#FFB45C"),
            _ => ("#595959", "#B9B9B9")
        };
        target.SetAppThemeColor(property, Color.FromArgb(light), Color.FromArgb(dark));
    }

    internal static Label ResultLabel(string state, string? text = null)
    {
        var label = new Label { Text = text ?? ResultText(state), FontSize = 12.5 };
        ApplyStatusColor(label, Label.TextColorProperty, state);
        return label;
    }

    internal static void SetOutput(Label output, string text, bool failed = false)
    {
        if (failed)
            ApplyStatusColor(output, Label.TextColorProperty, "fail");
        else
            output.SetAppThemeColor(Label.TextColorProperty, Color.FromArgb("#262626"), Color.FromArgb("#EAEAEA"));
        output.Text = text;
    }

    internal static View Field(View input, string? title = null) =>
        Field(input, new Label { Text = title ?? (input as Picker)?.Title });

    internal static View Field(View input, Label caption)
    {
        if (input is Picker picker)
        {
            SemanticProperties.SetDescription(picker, caption.Text);
            picker.Title = null;
        }
        caption.FontSize = 13;

        var group = new VerticalStackLayout { Spacing = 4, Children = { caption, input } };
        group.SetBinding(View.IsVisibleProperty, new Binding(nameof(View.IsVisible), source: input));
        return group;
    }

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

    internal static FlexLayout Tabs(params Button[] buttons)
    {
        var row = Actions(buttons);
        row.IsVisible = buttons.Length > 1;
        return row;
    }

    private static readonly BindableProperty TabSelectedProperty =
        BindableProperty.CreateAttached("TabSelected", typeof(bool), typeof(WorkspaceStyle), false);

    internal static void SetTabSelected(Button button, bool selected)
    {
        // Replacing the entire style repeatedly registers duplicate WinUI tap handlers.
        // Keep the base style and toggle only the selected tab's visual setters.
        if (!button.IsSet(TabSelectedProperty))
        {
            button.Style = Get("NavButton");
            var trigger = new Trigger(typeof(Button)) { Property = TabSelectedProperty, Value = true };
            foreach (var setter in Get("SelectedTab").Setters)
                trigger.Setters.Add(new Setter { Property = setter.Property, Value = setter.Value });
            button.Triggers.Add(trigger);
        }
        button.SetValue(TabSelectedProperty, selected);
    }

    internal static void SelectTab(IEnumerable<Button> buttons, Button selected)
    {
        foreach (var button in buttons)
            SetTabSelected(button, button == selected);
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
            var columns = Math.Clamp((int)((grid.Width + grid.ColumnSpacing) / (minimumWidth + grid.ColumnSpacing)),
                1, Math.Max(1, items.Count));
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

        if (layout is HorizontalStackLayout horizontal && horizontal.Spacing == 0)
            horizontal.Spacing = 8;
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
        // A wrapping FlexLayout in an Auto column can measure as its widest child.
        // Give it a finite share of the row and align the buttons inside that space.
        if (commands is FlexLayout buttons)
        {
            bar.ColumnDefinitions[1].Width = new GridLength(buttons.Children.Count > 2 ? 2 : 1, GridUnitType.Star);
            buttons.HorizontalOptions = LayoutOptions.Fill;
            buttons.JustifyContent = Microsoft.Maui.Layouts.FlexJustify.End;
            // Keep the trailing edge flush on every row, even when actions are hidden.
            foreach (var button in buttons.Children.OfType<View>())
            {
                var margin = button.Margin;
                button.Margin = new Thickness(margin.Right, margin.Top, 0, margin.Bottom);
            }
        }
        else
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

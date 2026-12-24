using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Views.Main;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>태그마다 한 줄 — 이름·색·미리 보기. 색을 누르면 그 줄 아래에서 고르거나 적는다.</summary>
internal sealed class TagColorEditor : StackPanel
{
    private readonly StackPanel _rows = new() { Spacing = 8 };

    /// <param name="map">데이터센터의 color-map 값.</param>
    public TagColorEditor(string map)
    {
        Spacing = 8;
        foreach (var color in TagColors.Parse(map)) Add(color);

        var add = ActionBar.IconButton(L.T("Lk_TagColorAdd"), "IconPlus", this, keepLabel: true);
        add.Margin = default;
        add.Click += (_, _) =>
        {
            var used = Rows.Select(row => row.Color.Back).ToList();
            Add(new TagColor("", TagColors.Palette.FirstOrDefault(back => !used.Contains(back)) ?? TagColors.Palette[0])).FocusName();
            Changed?.Invoke();
        };
        Children.AddRange([_rows, add]);
    }

    public event Action? Changed;

    public string Value => TagColors.Format(Rows.Select(row => row.Color));

    private IEnumerable<Row> Rows => _rows.Children.Cast<Row>();

    private Row Add(TagColor color)
    {
        var row = new Row(color, GuestTags.Allowed.Except(Rows.Select(other => other.Color.Name)));
        row.Changed += () => Changed?.Invoke();
        row.Removed += () =>
        {
            _rows.Children.Remove(row);
            Changed?.Invoke();
        };
        _rows.Children.Add(row);
        return row;
    }

    private sealed class Row : StackPanel
    {
        private readonly SuggestBox _name = new();
        private readonly TextBox _back = new() { MaxLength = 7 };
        private readonly TextBox _text = new() { MaxLength = 7, PlaceholderText = L.T("Lk_TagTextAuto") };
        private readonly Rectangle _swatch = new() { Width = 18, Height = 18, RadiusX = 4, RadiusY = 4 };
        private readonly TextBlock _code = new() { VerticalAlignment = VerticalAlignment.Center, IsVisible = PlatformInfo.IsDesktop };
        private readonly Decorator _preview = new() { Width = PlatformInfo.IsDesktop ? 96 : 76, VerticalAlignment = VerticalAlignment.Center };

        public Row(TagColor color, IEnumerable<string> tags)
        {
            _name.Fill(tags.Select(tag => (tag, tag)));
            _name.Text = color.Name;
            (_back.Text, _text.Text) = (color.Back, color.Text);
            AutomationProperties.SetName(_name.Editor, L.T("Table_Name"));

            var picker = Picker();
            var pick = new Button
            {
                Margin = new Thickness(8, 0), VerticalAlignment = VerticalAlignment.Stretch,
                Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _swatch, _code } }
            };
            ToolTip.SetTip(pick, L.T("Lk_TagPickColor"));
            AutomationProperties.SetName(pick, L.T("Lk_TagPickColor"));
            pick.Click += (_, _) => picker.IsVisible = !picker.IsVisible;

            var remove = ActionBar.IconButton(L.T("Common_Delete"), "IconTrash", this, iconOnly: true);
            remove.Margin = default;
            remove.Click += (_, _) => Removed?.Invoke();

            var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto") };
            foreach (var (control, column) in new Control[] { _name, pick, _preview, remove }.Select((control, column) => (control, column)))
            {
                Grid.SetColumn(control, column);
                line.Children.Add(control);
            }

            Spacing = 8;
            Children.AddRange([line, picker]);
            _name.TextChanged += Update;
            _back.TextChanged += (_, _) => Update();
            _text.TextChanged += (_, _) => Update();
            Show();
        }

        public event Action? Changed;

        public event Action? Removed;

        public TagColor Color => new(_name.Text.Trim(), Code(_back), Code(_text));

        public void FocusName()
        {
            _name.Editor.Focus();
        }

        private static string Code(TextBox box)
        {
            return (box.Text ?? string.Empty).Trim().TrimStart('#').ToUpperInvariant();
        }

        private void Update()
        {
            Show();
            Changed?.Invoke();
        }

        /// <summary>적는 중인 색은 다 적을 때까지 앞의 색으로 보인다.</summary>
        private void Show()
        {
            var color = Color;
            if (!TagColors.IsColor(color.Back) || color.Text.Length > 0 && !TagColors.IsColor(color.Text)) return;

            _swatch.Fill = MainConv.Solid("#" + color.Back);
            _code.Text = color.Back;
            if (color.Name.Length == 0)
            {
                _preview.Child = null;
                return;
            }

            _preview.Child = TagList.Chip(color.Name, _swatch.Fill, MainConv.Solid("#" + color.TextColor));
            _preview.Child.HorizontalAlignment = HorizontalAlignment.Left;
        }

        private StackPanel Picker()
        {
            var ready = new WrapPanel { ItemSpacing = 6, LineSpacing = 6 };
            var picker = new StackPanel
            {
                Spacing = 8, IsVisible = false, Margin = new Thickness(0, 0, 0, 8),
                Children =
                {
                    ready,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal, Spacing = 8,
                        Children = { Label("Lk_TagBack"), _back, Label("Lk_TagText"), _text }
                    }
                }
            };
            foreach (var back in TagColors.Palette)
            {
                var button = new Button
                {
                    Width = 32, Height = 32, Padding = default,
                    Content = new Rectangle { Width = 22, Height = 22, RadiusX = 4, RadiusY = 4, Fill = MainConv.Solid("#" + back) }
                };
                AutomationProperties.SetName(button, back);
                button.Click += (_, _) =>
                {
                    _back.Text = back;
                    picker.IsVisible = false;
                };
                ready.Children.Add(button);
            }

            AutomationProperties.SetName(_back, L.T("Lk_TagBack"));
            AutomationProperties.SetName(_text, L.T("Lk_TagText"));
            return picker;

            static TextBlock Label(string key) => new() { Text = L.T(key), VerticalAlignment = VerticalAlignment.Center };
        }
    }
}

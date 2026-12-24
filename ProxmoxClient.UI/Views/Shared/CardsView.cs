using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.UI.Converters;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>이름과 값의 묶음을 카드로 — 폭에 맞춰 나란히 놓는다. 서버가 준 원본은 단추로 본다.</summary>
public sealed class CardsView : UserControl
{
    private readonly CardsSpec _spec;
    private readonly ProgressBar _busy = new() { IsIndeterminate = true };
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Foreground = Conv.ErrorBrush, IsVisible = false };
    private readonly TilePanel _cards = new() { MinTileWidth = PlatformInfo.IsDesktop ? 380 : 340, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Button _raw;

    public CardsView(CardsSpec spec)
    {
        _spec = spec;
        _raw = ActionBar.IconButton(L.T("Tables_CephRaw"), "IconFile", this);
        _raw.HorizontalAlignment = HorizontalAlignment.Left;
        _raw.IsVisible = false;
        _raw.Click += async (_, _) => await ShowRawAsync();
        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Classes = { "body" }, Margin = PlatformInfo.IsDesktop ? new Thickness(20, 16) : new Thickness(12), Spacing = 12,
                Children = { _busy, _error, _cards, _raw }
            }
        };
        AttachedToVisualTree += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            var cards = await _spec.LoadCards();
            _cards.Children.Clear();
            // 하나뿐이면 이름과 값이 화면 양 끝으로 벌어지지 않게
            _cards.MaxWidth = cards.Count == 1 ? TextScale.Of(640) : double.PositiveInfinity;
            foreach (var card in cards)
            {
                var lines = StatCard.Create(card.TitleKey);
                foreach (var (labelKey, value) in card.Lines.Where(line => line.Value.Length > 0))
                    lines.Children.Add(card.Links.Contains(labelKey) ? StatCard.Link(L.T(labelKey), value) : StatCard.Line(L.T(labelKey), value));
                _cards.Children.Add(new Border { Classes = { "card" }, Child = lines });
            }

            _raw.IsVisible = _spec.Raw is not null;
            _error.IsVisible = false;
        }
        catch (Exception ex)
        {
            _error.Text = ErrorText.Describe(ex);
            _error.IsVisible = true;
        }

        _busy.IsVisible = false;
    }

    private async Task ShowRawAsync()
    {
        try
        {
            TextViewWindow.ShowModal(this, L.T("Tables_CephRaw"), await _spec.Raw!());
        }
        catch (Exception ex)
        {
            await Ask.ErrorAsync(ErrorText.Describe(ex));
        }
    }
}

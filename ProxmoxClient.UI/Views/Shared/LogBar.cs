using Avalonia;
using Avalonia.Controls;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>휴대폰에서 로그 위에 두는 것 — 조건과 찾기 줄을 폭이 되면 나란히 놓아, 눕혀도 로그가 보일 자리를 남긴다.</summary>
internal sealed class LogBar : Panel
{
    private const double Gap = 8;
    private const double MinFindWidth = 330; // 찾기 칸 150 과 단추 셋

    private readonly Control _head;
    private readonly ScrollViewer _fields;
    private readonly Control _find;
    private bool _isBeside;

    /// <param name="head">늘 보이는 조건.</param>
    /// <param name="fields">펼친 조건 — 자리가 모자라면 이것만 민다.</param>
    /// <param name="find">찾기 칸과 단추.</param>
    public LogBar(Control head, Control fields, Control find)
    {
        _head = head;
        _fields = new ScrollViewer { Content = fields };
        _find = find;
        Children.AddRange([_head, _fields, _find]);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = availableSize.Width;
        _head.Measure(Size.Infinity);
        _isBeside = _head.DesiredSize.Width + Gap + TextScale.Of(MinFindWidth) <= width;
        if (!_isBeside) _head.Measure(availableSize);
        _find.Measure(availableSize.WithWidth(_isBeside ? width - _head.DesiredSize.Width - Gap : width));
        var rows = Rows;
        _fields.Measure(new Size(width, Math.Max(0, availableSize.Height - rows - Gap)));
        var fields = _fields.DesiredSize.Height;
        return new Size(width, rows + (fields > 0 ? fields + Gap : 0));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (width, head, find) = (finalSize.Width, _head.DesiredSize, _find.DesiredSize.Height);
        var fields = Math.Max(0, finalSize.Height - Rows - Gap);
        if (_isBeside)
        {
            _head.Arrange(new Rect(0, 0, head.Width, Rows));
            _find.Arrange(new Rect(head.Width + Gap, 0, width - head.Width - Gap, Rows));
            _fields.Arrange(new Rect(0, Rows + Gap, width, fields));
        }
        else
        {
            _head.Arrange(new Rect(0, 0, width, head.Height));
            _fields.Arrange(new Rect(0, head.Height + Gap, width, fields));
            _find.Arrange(new Rect(0, finalSize.Height - find, width, find));
        }

        return finalSize;
    }

    /// <summary>펼친 조건을 뺀 높이.</summary>
    private double Rows => _isBeside
        ? Math.Max(_head.DesiredSize.Height, _find.DesiredSize.Height)
        : _head.DesiredSize.Height + Gap + _find.DesiredSize.Height;
}

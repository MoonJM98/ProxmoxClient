using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.TextInput;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>숫자만 받는 글자 칸 — 다른 글자는 바로 지우고, 휴대폰은 숫자 자판을 띄운다.</summary>
internal static class NumericText
{
    public static void Attach(TextBox box, bool decimals, bool negative = false)
    {
        // Digits 자판에는 소수점·빼기가 없다
        TextInputOptions.SetContentType(box, decimals || negative ? TextInputContentType.Number : TextInputContentType.Digits);
        var guard = false;
        box.TextChanged += (_, _) =>
        {
            if (guard || box.Text is not { } text) return;

            var filtered = new string(text.Where((c, i) =>
                char.IsAsciiDigit(c) || decimals && c == '.' || negative && c == '-' && i == 0).ToArray());
            if (filtered == text) return;

            guard = true;
            var caret = Math.Min(box.CaretIndex, filtered.Length);
            box.Text = filtered;
            box.CaretIndex = caret;
            guard = false;
        };
    }

    /// <summary>범위가 있는 칸 — 위·아래 키로 간격만큼 바꾼다.</summary>
    public static void Attach(TextBox box, NumberRange range)
    {
        Attach(box, range.Decimals, range.Min < 0);
        box.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key is not (Key.Up or Key.Down) || e.KeyModifiers != KeyModifiers.None) return;

            var step = e.Key == Key.Up ? range.Step : -range.Step;
            var value = double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var now)
                ? now + step
                : range.Min;
            box.Text = Math.Round(Math.Clamp(value, range.Min, range.Max), 6).ToString(CultureInfo.InvariantCulture);
            box.CaretIndex = box.Text.Length;
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }
}

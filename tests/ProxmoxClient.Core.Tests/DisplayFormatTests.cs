using System.Globalization;
using ProxmoxClient.Core.Formatting;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.Presentation.Shared;
using Xunit;

namespace ProxmoxClient.Core.Tests;

public class DisplayFormatTests
{
    [Fact]
    public void Times_look_the_same_in_every_culture()
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ko-KR");
        try
        {
            var time = new DateTime(2025, 3, 4, 15, 6, 7, DateTimeKind.Local).ToUniversalTime();
            Assert.Equal("2025-03-04 15:06:07", TimeFormatter.Full(time));
            Assert.Equal("2025-03-04 15:06", TimeFormatter.Minutes(time));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void Short_time_drops_what_today_and_this_year_already_say()
    {
        var today = DateTime.Today.AddHours(1);
        Assert.Equal("01:00:00", TimeFormatter.Short(today.ToUniversalTime()));

        var otherDay = new DateTime(today.Year, today is { Month: 1, Day: 1 } ? 2 : 1, 1, 9, 30, 0, DateTimeKind.Local);
        Assert.Equal(otherDay.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture), TimeFormatter.Short(otherDay.ToUniversalTime()));

        var lastYear = new DateTime(today.Year - 1, 5, 6, 9, 30, 0, DateTimeKind.Local);
        Assert.Equal($"{today.Year - 1}-05-06", TimeFormatter.Short(lastYear.ToUniversalTime()));
    }

    [Theory]
    [InlineData("0", "")]
    [InlineData("", "")]
    [InlineData("n/a", "n/a")]
    public void Missing_epoch_is_not_1970(string raw, string shown)
    {
        Assert.Equal(shown, TableFormats.EpochDate(raw));
        Assert.Equal(shown, TableFormats.EpochMinutes(raw));
        Assert.Equal(shown, TableFormats.NextRun(raw));
    }

    [Fact]
    public void Epoch_round_trips()
    {
        var time = new DateTime(2026, 7, 8, 9, 10, 11, DateTimeKind.Utc);
        Assert.Equal(TimeFormatter.Full(time), TableFormats.EpochDate(TableFormats.Epoch(time)));
        Assert.Equal("", TableFormats.Epoch(null));
        Assert.Equal("", TableFormats.Epoch(default(DateTime)));
    }

    [Theory]
    [InlineData("local:backup/vzdump-qemu-100.vma.zst", "vzdump-qemu-100.vma.zst")]
    [InlineData("local-lvm:vm-100-disk-0", "local-lvm:vm-100-disk-0")]
    [InlineData("https://acme.example/dir", "https://acme.example/dir")]
    [InlineData("fe80::1/64", "fe80::1/64")]
    public void Volume_name_drops_only_the_storage_path(string volid, string name)
    {
        Assert.Equal(name, TableFormats.VolumeName(volid));
    }

    [Theory]
    [InlineData("4F8CFF")]
    [InlineData("C99E3F")]
    [InlineData("6E8B45")]
    [InlineData("202020")]
    [InlineData("8B0000")]
    [InlineData("FFFFFF")]
    public void Tag_text_is_readable(string back)
    {
        Assert.True(Contrast(back, GuestTags.TextOn(back)) >= 4.5);
    }

    private static double Contrast(string a, string b)
    {
        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    private static double Luminance(string color)
    {
        var parts = Convert.FromHexString(color).Select(c => c / 255.0)
            .Select(c => c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4)).ToArray();
        return 0.2126 * parts[0] + 0.7152 * parts[1] + 0.0722 * parts[2];
    }
}

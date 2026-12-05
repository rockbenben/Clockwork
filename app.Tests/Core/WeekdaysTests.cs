using Clockwork.Core;
using Xunit;

public class WeekdaysTests
{
    [Theory]
    [InlineData(2026, 7, 13, 1)]  // 周一
    [InlineData(2026, 7, 19, 7)]  // 周日
    public void IsoDayOfWeek_maps_sunday_to_7(int y, int m, int d, int iso)
        => Assert.Equal(iso, Weekdays.IsoDayOfWeek(new DateTime(y, m, d)));
}

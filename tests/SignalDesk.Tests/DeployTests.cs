using SignalDesk.Api.Content;

namespace SignalDesk.Tests;

/// <summary>Day 10: the deployed API's own 06:30 IST start.</summary>
public class DeployTests
{
    [Fact]
    public void The_shift_timer_starts_at_06_30_India_time()
    {
        // 23 Dec 2026 20:00 UTC is 24 Dec 01:30 in India: today's start is 24 Dec 06:30 IST = 01:00 UTC.
        var due = ShiftTimer.DueUtc(new DateTime(2026, 12, 23, 20, 0, 0, DateTimeKind.Utc), "06:30", "Asia/Kolkata");
        Assert.Equal(new DateTime(2026, 12, 24, 1, 0, 0, DateTimeKind.Utc), due);
        var morning = ShiftTimer.DueUtc(new DateTime(2026, 12, 24, 2, 0, 0, DateTimeKind.Utc), "06:30", "Asia/Kolkata");
        Assert.Equal(new DateTime(2026, 12, 24, 1, 0, 0, DateTimeKind.Utc), morning);
        // Midnight IST, the start of the day a 06:30 n8n run is counted in.
        Assert.Equal(new DateTime(2026, 12, 23, 18, 30, 0, DateTimeKind.Utc),
            ShiftTimer.DueUtc(new DateTime(2026, 12, 24, 1, 15, 0, DateTimeKind.Utc), "00:00", "Asia/Kolkata"));
        Assert.Equal(new DateTime(2026, 12, 24, 4, 15, 0, DateTimeKind.Utc),
            ShiftTimer.DueUtc(new DateTime(2026, 12, 24, 5, 0, 0, DateTimeKind.Utc), "09:45", "Asia/Kolkata"));
    }
}

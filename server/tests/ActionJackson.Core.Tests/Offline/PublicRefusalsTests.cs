using ActionJackson.Core.Booking;
using ActionJackson.Core.Offline;

namespace ActionJackson.Core.Tests.Offline;

public class PublicRefusalsTests
{
    [Fact]
    public void An_open_start_has_no_refusal()
    {
        Assert.Null(PublicRefusals.ForTime(SlotCheck.Open, 90));
    }

    [Theory]
    [InlineData(SlotCheck.Past, "date", "Choose a date and time that are still ahead.")]
    [InlineData(SlotCheck.TooFarAhead, "date", "Appointments can be booked up to 90 days ahead.")]
    [InlineData(SlotCheck.Blackout, "date", "We have no appointments on that date.")]
    [InlineData(SlotCheck.Closed, "time", "We have no appointments at that time.")]
    public void A_start_that_is_not_open_is_a_validation_problem_on_one_field(SlotCheck check, string field, string message)
    {
        Assert.Equal(new BookingRefusal(400, field, message), PublicRefusals.ForTime(check, 90));
    }

    [Fact]
    public void A_clash_is_a_409_with_no_field()
    {
        Assert.Equal(new BookingRefusal(409, null, "That time isn't available."), PublicRefusals.ForTime(SlotCheck.Conflict, 90));
    }

    [Fact]
    public void Every_slot_check_has_an_answer()
    {
        foreach (var check in Enum.GetValues<SlotCheck>())
        {
            var refusal = PublicRefusals.ForTime(check, 30);
            Assert.Equal(check != SlotCheck.Open, refusal is not null);
        }
    }

    [Fact]
    public void The_limits_and_sentences_agree()
    {
        Assert.Equal(TimeSpan.FromMinutes(10), PublicRefusals.ConsultationCooldown);
        Assert.Contains("10 minutes", PublicRefusals.CooldownMessage);
        Assert.Equal(TimeSpan.FromHours(24), PublicRefusals.BookingInterval);
        Assert.Contains("24 hours", PublicRefusals.BookingIntervalMessage);
        Assert.Equal("This quote already has an appointment.", PublicRefusals.QuoteBookedMessage);
    }
}

public class RefusalKeptTests
{
    [Fact]
    public void The_header_is_one_name_and_one_value()
    {
        Assert.Equal("X-Refusal-Kept", RefusalKept.Header);
        Assert.Equal("true", RefusalKept.Value);
    }
}

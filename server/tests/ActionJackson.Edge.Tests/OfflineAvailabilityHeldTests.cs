using System.Net;
using System.Text.Json;
using ActionJackson.Core;
using ActionJackson.Core.Booking;
using ActionJackson.Edge.Offline;
using Microsoft.Extensions.DependencyInjection;

namespace ActionJackson.Edge.Tests;

// The availability list offered while the PC is down leaves out the times the queue holds, so it never offers one the intake refuses.
public class OfflineAvailabilityHeldTests
{
    private static async Task<string[]> StartsAsync(QueueRig rig, Site site, string date = "2026-11-24")
    {
        var host = site == Site.Car ? QueueRig.Car : QueueRig.Lan;
        var kind = site == Site.Car ? "car-consult" : "survey";
        using var response = await rig.Host.Client.SendAsync(
            rig.Host.Request(HttpMethod.Get, $"/api/{site.Schema()}/availability?from={date}&to={date}&kind={kind}", host, rig.NewClient()));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var days = (await QueueRig.JsonOf(response)).GetProperty("days");
        return days.GetArrayLength() == 0 ? [] : [.. days[0].GetProperty("starts").EnumerateArray().Select(e => e.GetString()!)];
    }

    [Fact]
    public async Task A_queued_booking_takes_its_time_off_the_list_for_its_own_site_only()
    {
        await using var rig = await QueueRig.StartAsync();
        Assert.Contains("09:00", await StartsAsync(rig, Site.Lan));
        using var booked = await rig.Book(Site.Lan, "a@example.test", time: "09:00");
        Assert.Equal(HttpStatusCode.Accepted, booked.StatusCode);

        var lan = await StartsAsync(rig, Site.Lan);
        var car = await StartsAsync(rig, Site.Car);

        // Survey is two hours: 08:00 would overlap it, 09:00 and 10:00 are held, 11:00 is free (touching is fine).
        Assert.DoesNotContain("09:00", lan);
        Assert.DoesNotContain("10:00", lan);
        Assert.DoesNotContain("08:00", lan);
        Assert.Contains("11:00", lan);
        Assert.Contains("09:00", car);
    }

    [Fact]
    public async Task What_the_list_offers_the_intake_takes_and_what_it_leaves_out_the_intake_refuses()
    {
        await using var rig = await QueueRig.StartAsync();
        using var first = await rig.Book(Site.Lan, "a@example.test", quote: "11111111", time: "10:00");

        var offered = await StartsAsync(rig, Site.Lan);
        using var left = await rig.Book(Site.Lan, "b@example.test", quote: "22222222", time: "11:00");
        using var open = await rig.Book(Site.Lan, "c@example.test", quote: "33333333", time: "12:00");

        Assert.DoesNotContain("11:00", offered);
        Assert.Contains("12:00", offered);
        Assert.Equal(HttpStatusCode.Conflict, left.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, open.StatusCode);
    }

    [Fact]
    public async Task A_booked_time_stays_held_until_a_snapshot_five_minutes_after_the_answer_has_it()
    {
        await using var rig = await QueueRig.StartAsync();
        using var booked = await rig.Book(Site.Lan, "a@example.test", time: "09:00");
        var id = Convert.ToInt64(rig.Rows()[0]["id"]);
        // The API booked it (a 201 Scheduled) one hour after the sample snapshot was made.
        var answered = rig.Time.GetUtcNow();
        rig.Queue.Answer(id, QueueState.Done, answered, 201, "Scheduled");
        Assert.DoesNotContain("09:00", await StartsAsync(rig, Site.Lan));

        // A snapshot as of five minutes after the answer holds it itself: the queue lets go.
        var snapshot = Snaps.Sample(asOf: answered.AddMinutes(5));
        rig.Api.Text = () => snapshot.ToJson();
        await rig.Host.Refresher.RefreshAsync(CancellationToken.None);

        Assert.Contains("09:00", await StartsAsync(rig, Site.Lan));
    }

    // The API booked it and then went down again, and no snapshot has been fetched since: the booking is in the API's database and not in the
    // snapshot, so the queue's row is the only thing that keeps the time from being offered and taken twice, however long that lasts.
    [Fact]
    public async Task A_booked_time_no_snapshot_knows_is_still_held_after_48_hours_in_the_list_and_in_the_intake_and_a_newer_snapshot_releases_it()
    {
        await using var rig = await QueueRig.StartAsync();
        using var booked = await rig.Book(Site.Lan, "a@example.test", quote: "11111111", date: "2026-12-21", time: "09:00");
        Assert.Equal(HttpStatusCode.Accepted, booked.StatusCode);
        var id = Convert.ToInt64(rig.Rows()[0]["id"]);
        var answered = rig.Time.GetUtcNow();
        rig.Queue.Answer(id, QueueState.Done, answered, 201, "Scheduled");

        rig.Time.Advance(TimeSpan.FromHours(49));
        rig.Replayer.DeleteOld();

        var row = Assert.Single(rig.Rows());
        Assert.Null(row["email"]);
        Assert.Null(row["quote_number"]);
        Assert.DoesNotContain("09:00", await StartsAsync(rig, Site.Lan, "2026-12-21"));
        using var taken = await rig.Book(Site.Lan, "b@example.test", quote: "22222222", date: "2026-12-21", time: "09:00");
        Assert.Equal(HttpStatusCode.Conflict, taken.StatusCode);

        // A snapshot as of five minutes after the answer holds the booking itself: the row has nothing left to keep and goes at the next pass.
        var snapshot = Snaps.Sample(asOf: answered.AddMinutes(5));
        rig.Api.Text = () => snapshot.ToJson();
        await rig.Host.Refresher.RefreshAsync(CancellationToken.None);
        rig.Replayer.DeleteOld();

        Assert.Empty(rig.Rows());
    }

    // A snapshot that only reached memory is gone at a restart, which loads the older one from disk: the hold may be given up only for one on disk.
    [Fact]
    public async Task A_snapshot_that_could_not_be_written_to_disk_does_not_let_a_booked_time_go()
    {
        await using var rig = await QueueRig.StartAsync();
        using var booked = await rig.Book(Site.Lan, "a@example.test", quote: "11111111", date: "2026-12-21", time: "09:00");
        var id = Convert.ToInt64(rig.Rows()[0]["id"]);
        var answered = rig.Time.GetUtcNow();
        rig.Queue.Answer(id, QueueState.Done, answered, 201, "Scheduled");
        rig.Sql("DROP TABLE snapshot");
        var snapshot = Snaps.Sample(asOf: answered.AddMinutes(5));
        rig.Api.Text = () => snapshot.ToJson();
        await rig.Host.Refresher.RefreshAsync(CancellationToken.None);
        Assert.Equal(snapshot.AsOf, rig.Host.Services.GetRequiredService<SnapshotStore>().Current!.AsOf);

        rig.Time.Advance(TimeSpan.FromHours(49));
        rig.Replayer.DeleteOld();

        Assert.Single(rig.Rows());
    }

    [Fact]
    public async Task A_past_appointments_row_is_deleted_at_48_hours_with_no_newer_snapshot()
    {
        await using var rig = await QueueRig.StartAsync();
        using var booked = await rig.Book(Site.Lan, "a@example.test", quote: "11111111", date: "2026-11-24", time: "09:00");
        var id = Convert.ToInt64(rig.Rows()[0]["id"]);
        rig.Queue.Answer(id, QueueState.Done, rig.Time.GetUtcNow(), 201, "Scheduled");

        // Two days later it is Wednesday 25 November evening: the survey of Tuesday 24 November is over.
        rig.Time.Advance(TimeSpan.FromHours(49));
        rig.Replayer.DeleteOld();

        Assert.Empty(rig.Rows());
    }

    [Fact]
    public async Task A_booking_sent_as_a_review_or_refused_holds_no_time()
    {
        await using var rig = await QueueRig.StartAsync();
        using var one = await rig.Book(Site.Lan, "a@example.test", quote: "11111111", time: "09:00");
        using var two = await rig.Book(Site.Lan, "b@example.test", quote: "22222222", time: "13:00");
        var ids = rig.Rows().Select(row => Convert.ToInt64(row["id"])).ToList();
        rig.Queue.Answer(ids[0], QueueState.Done, rig.Time.GetUtcNow(), 201, "NeedsReview");
        rig.Queue.Answer(ids[1], QueueState.Refused, rig.Time.GetUtcNow(), 404, null);

        var starts = await StartsAsync(rig, Site.Lan);

        Assert.Contains("09:00", starts);
        Assert.Contains("13:00", starts);
    }

    [Fact]
    public async Task A_whole_home_install_in_the_queue_takes_the_day_off_the_list()
    {
        await using var rig = await QueueRig.StartAsync();
        using var booked = await rig.Book(Site.Lan, "a@example.test", kind: "whole-home-install", time: "08:00");

        Assert.Empty(await StartsAsync(rig, Site.Lan));
    }

    [Fact]
    public async Task With_no_database_the_list_is_the_snapshots_alone()
    {
        using var data = new DataDir();
        File.WriteAllText(Path.Combine(data.Path, EdgeDatabase.FileName), new string('x', 4096));
        await using var rig = await QueueRig.StartAsync(data: data);

        Assert.Contains("09:00", await StartsAsync(rig, Site.Lan));
    }

    [Fact]
    public async Task A_queue_that_cannot_be_read_leaves_the_list_the_snapshots_and_is_logged_not_a_500()
    {
        await using var rig = await QueueRig.StartAsync();
        rig.Sql("DROP TABLE queue");

        var starts = await StartsAsync(rig, Site.Lan);

        Assert.Contains("09:00", starts);
        var line = Assert.Single(rig.Host.Logs.Lines, l => l.Level == Microsoft.Extensions.Logging.LogLevel.Error);
        Assert.Contains("SqliteException", line.Message);
        Assert.DoesNotContain("no such table", line.Message);
    }
}
